"""Offline tests. Set LANRELAY_TEST_GOST=1 to include the bundled GOST hop."""

import base64
import collections
import concurrent.futures
from contextlib import contextmanager
import os
from pathlib import Path
import queue
import socket
import socketserver
import subprocess
import sys
import threading
import time


SITES = (
    "www.google.com", "api.github.com", "example.test",
    "cdn-apple.com", "other.test",
)
TIMEOUT = 10
LOOPBACK = "127.0.0.1"
PRIMARY = "127.0.0.2"
SECONDARY = "127.0.0.3"
CREDENTIALS = ("test-client", "fixture-only")
DOWNLOAD = bytes(range(256)) * 512


def check(ok, message):
    if not ok:
        raise AssertionError(message)


def read_header(sock, initial=b""):
    data = bytearray(initial)
    while b"\r\n\r\n" not in data:
        chunk = sock.recv(4096)
        check(chunk, "Connection ended before the HTTP header was complete")
        data.extend(chunk)
        check(len(data) <= 65536, "Oversized HTTP header")
    header, _, tail = bytes(data).partition(b"\r\n\r\n")
    first, *lines = header.split(b"\r\n")
    fields = {}
    for line in lines:
        key, value = line.split(b":", 1)
        fields[key.lower()] = value.strip()
    return first.split(), fields, tail


def read_exact(sock, length, tail=b""):
    data = bytearray(tail)
    while len(data) < length:
        chunk = sock.recv(length - len(data))
        check(chunk, "Early EOF while reading a payload")
        data.extend(chunk)
    check(len(data) == length, "Unexpected extra data")
    return bytes(data)


class LocalEcho(socketserver.BaseRequestHandler):
    """Fake HTTP proxy. No DNS or outbound connections, even in All mode."""

    def handle(self):
        sock = self.request
        sock.settimeout(TIMEOUT)
        try:
            line, fields, tail = read_header(sock)
            method, target, _ = line
            if b"proxy-authorization" in fields:
                self.server.requests.put((b"ERROR", b"credential leak"))
            # GOST can send the origin-form HTTP request through a CONNECT
            # tunnel or forward an absolute-form request directly.
            if method == b"CONNECT" and target == b"plain.test:80":
                sock.sendall(b"HTTP/1.1 200 Connection Established\r\n\r\n")
                line, fields, tail = read_header(sock, tail)
                method, target, _ = line
                if b"proxy-authorization" in fields:
                    self.server.requests.put((b"ERROR", b"credential leak"))
                if target.startswith(b"/"):
                    target = b"http://plain.test" + target
            self.server.requests.put((method, target))
            if method == b"CONNECT":
                if target == b"blocked.test:443":
                    sock.sendall(b"HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n")
                    return
                sock.sendall(b"HTTP/1.1 200 Connection Established\r\n\r\n" + tail)
                if target == b"download.example.test:443":
                    # An asymmetric transfer catches reversed up/down counters.
                    check(read_exact(sock, 1) == b"?", "Missing download request")
                    sock.sendall(DOWNLOAD)
                while True:
                    block = sock.recv(65536)
                    if not block:
                        return
                    sock.sendall(block)
            else:
                body = read_exact(sock, int(fields.get(b"content-length", b"0")), tail)
                result = method + b" " + target + b"\n" + body
                sock.sendall(b"HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: "
                             + str(len(result)).encode() + b"\r\n\r\n" + result)
        except (ConnectionError, socket.timeout, AssertionError):
            # Some builds check if a proxy is listening with an empty TCP probe.
            return


def line_from(proc):
    result = queue.Queue()
    threading.Thread(target=lambda: result.put(proc.stdout.readline()), daemon=True).start()
    try:
        return result.get(timeout=TIMEOUT).strip().lstrip("\ufeff")
    except queue.Empty:
        raise AssertionError("Timed out waiting for the test server") from None


def query(proc, action):
    proc.stdin.write(action + "\n")
    proc.stdin.flush()
    return line_from(proc)


def command(proc, action, expected=None):
    line = query(proc, action)
    check(line == (expected or "OK " + action), "Unexpected reply for " + action + ": " + line)


def rows(proc, action):
    prefix, _, data = query(proc, action).partition(" ")
    check(prefix == action.upper(), "Missing " + action + " snapshot")
    return [row.split(",") for row in data.split(";") if row]


def stats(proc):
    prefix, *values = query(proc, "stats").split()
    check(prefix == "STATS" and len(values) == 3, "Invalid relay totals")
    return tuple(map(int, values))


def wait_for(condition, message):
    deadline = time.monotonic() + TIMEOUT
    while not condition():
        check(time.monotonic() < deadline, message)
        time.sleep(0.02)


@contextmanager
def server(exe, proxy, pin="", multi=False, auth=False, preload=False):
    cmd = [str(exe), "--test-server", str(proxy.server_address[1]), "0", pin,
           "multi" if multi else "single", "auth" if auth else "none"]
    if preload:
        cmd.append("preload")
    proc = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                            text=True, encoding="utf-8", errors="replace")
    try:
        line = line_from(proc)
        check(line.startswith("READY "), "Unexpected server greeting: " + repr(line))
        ip, port = line[6:].rsplit(":", 1)
        check(ip == LOOPBACK, "Expected a loopback-only listener")
        yield proc, (ip, int(port))
    finally:
        if proc.poll() is None:
            try:
                proc.communicate(input="\n", timeout=TIMEOUT)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait(timeout=TIMEOUT)
                raise


def stop(proc, address):
    proc.communicate(input="\n", timeout=TIMEOUT)
    check(proc.returncode == 0, "Server returned " + str(proc.returncode))
    with socket.socket() as probe:
        probe.settimeout(3)
        check(probe.connect_ex(address) != 0, "Listener still accepts connections")


def auth_header(auth):
    if auth is None:
        return ""
    token = base64.b64encode(":".join(auth).encode()).decode("ascii")
    return f"Proxy-Authorization: Basic {token}\r\n"


def open_tunnel(address, site, port=443, source=LOOPBACK, auth=None):
    sock = socket.create_connection(address, TIMEOUT, (source, 0))
    try:
        target = f"{site}:{port}"
        sock.sendall(f"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\n{auth_header(auth)}\r\n".encode())
        status, _, tail = read_header(sock)
        check(status[1:2] == [b"200"] and not tail, "CONNECT failed for " + site + ": " + repr(status))
        return sock
    except BaseException:
        sock.close()
        raise


def roundtrip(sock, size=131073):
    payload = os.urandom(size)
    sock.sendall(payload)
    check(read_exact(sock, len(payload)) == payload, "Tunnel corrupted data")


def exchange(address, site, barrier=None, port=443, source=LOOPBACK, auth=None):
    with open_tunnel(address, site, port, source, auth) as sock:
        if barrier:
            barrier.wait(timeout=TIMEOUT)
        roundtrip(sock)


def closed(sock):
    try:
        check(not sock.recv(1), "A tunnel that should have closed stayed open")
    except ConnectionResetError:
        pass


def rejected(address, request, host="github.com", source=LOOPBACK):
    with socket.create_connection(address, TIMEOUT, (source, 0)) as sock:
        try:
            sock.sendall(f"{request} HTTP/1.1\r\nHost: {host}\r\n\r\n".encode())
            with sock.makefile("rb") as reader:
                status = reader.readline(4096).split()
            check(not status or (len(status) >= 2 and status[1].startswith(b"4")),
                  "Unexpected reply for " + request + ": " + repr(status))
        except ConnectionResetError:
            pass


def plain_http(address, method, site, source=LOOPBACK, auth=None):
    target = f"http://{site}/update?source=wifi"
    body = os.urandom(131073) if method == "POST" else b""
    header = (f"{method} {target} HTTP/1.1\r\nHost: {site}\r\n"
              f"{auth_header(auth)}Content-Length: {len(body)}\r\nConnection: close\r\n\r\n")
    with socket.create_connection(address, TIMEOUT, (source, 0)) as sock:
        sock.sendall(header.encode() + body)
        status, fields, tail = read_header(sock)
        check(status[1:2] == [b"200"], "HTTP proxy failed: " + repr(status))
        received = read_exact(sock, int(fields[b"content-length"]), tail)
        check(received == f"{method} {target}\n".encode() + body, "Changed HTTP request or body")
        closed(sock)
    return method.encode(), target.encode()


def verify_requests(proxy, expected):
    actual = collections.Counter()
    while not proxy.requests.empty():
        actual[proxy.requests.get_nowait()] += 1
    check(actual == collections.Counter(expected), "Unexpected upstream requests: " + repr(actual))


def connect(site, port=443):
    return b"CONNECT", f"{site}:{port}".encode()


def socks_handshake(sock, auth, deny=False):
    method = 0 if auth is None else 2
    sock.sendall(bytes((5, 1, method)))
    selected = read_exact(sock, 2)
    if deny and auth is None:
        check(selected == b"\x05\xff", "SOCKS5 allowed anonymous authentication")
        return
    check(selected == bytes((5, method)), "Wrong SOCKS5 authentication method")
    if auth is not None:
        user, password = (part.encode() for part in auth)
        sock.sendall(b"\x01" + bytes([len(user)]) + user + bytes([len(password)]) + password)
        version, status = read_exact(sock, 2)
        check(version == 1 and (status != 0) == deny, "Wrong SOCKS5 authentication result")


@contextmanager
def socks_tunnel(address, site, source, auth=None, deny=False):
    with socket.create_connection(address, TIMEOUT, (source, 0)) as sock:
        socks_handshake(sock, auth)
        host = site.encode("ascii")
        sock.sendall(b"\x05\x01\x00\x03" + bytes([len(host)]) + host + (443).to_bytes(2, "big"))
        version, result, reserved, kind = read_exact(sock, 4)
        check(version == 5 and reserved == 0 and (result != 0) == deny,
              f"Unexpected SOCKS5 CONNECT result {result} for {site}")
        size = read_exact(sock, 1)[0] if kind == 3 else {1: 4, 4: 16}[kind]
        read_exact(sock, size + 2)
        yield sock


def events(proc):
    entries = rows(proc, "events")
    times = [int(row[0]) for row in entries]
    check(times == sorted(times) and all(times), "Events must be timestamped in chronological order")
    for row in entries:
        check(len(row) == 6 and not any(token in ",".join(row) for token in
              (*CREDENTIALS, "source=wifi", "/update")), "Unexpected private data in proxy log")
    return [tuple(row[1:]) for row in entries]


def run_multi(exe, proxy):
    with server(exe, proxy, multi=True, preload=True) as (proc, address):
        rejected(address, "CONNECT other.test:443", "other.test", PRIMARY)
        rejected(address, "CONNECT example.test:443", "example.test", SECONDARY)
        verify_requests(proxy, [])
        print("PASS: device allowlist and block take effect from the first request")
        command(proc, f"device {PRIMARY} allow inherit")
        command(proc, f"device {SECONDARY} allow inherit")
        command(proc, "limited")
        expected = [connect("example.test"), connect("download.example.test")]
        with open_tunnel(address, "example.test", source=PRIMARY) as first, \
                socks_tunnel(address, "download.example.test", SECONDARY) as second:
            first_size = 65539
            roundtrip(first, first_size)
            second.sendall(b"?")
            check(read_exact(second, len(DOWNLOAD)) == DOWNLOAD, "SOCKS5 download corrupted")
            command(proc, "peer", "PEER")
            wait_for(lambda: stats(proc) == (2, first_size + len(DOWNLOAD), first_size + 1),
                     "Wrong aggregate tunnel counters")
            clients = {ip: tuple(map(int, values)) for ip, *values in rows(proc, "devices")}
            check(set(clients) == {PRIMARY, SECONDARY}, "Missing device in multi-client mode")
            for ip, received, sent in ((PRIMARY, first_size, first_size), (SECONDARY, len(DOWNLOAD), 1)):
                active, down, up, last_seen = clients[ip]
                check((active, down, up) == (1, received, sent) and last_seen > 0,
                      f"Wrong counters for {ip}")
            print("PASS: simultaneous HTTP CONNECT and SOCKS5, per-device traffic and totals")

            command(proc, f"device {PRIMARY} allow other")
            closed(first)
            rejected(address, "CONNECT example.test:443", "example.test", PRIMARY)
            with socks_tunnel(address, "other.test", SECONDARY, deny=True) as denied:
                closed(denied)
            with open_tunnel(address, "other.test", source=PRIMARY) as override:
                expected.append(connect("other.test"))
                command(proc, f"device {PRIMARY} block all")
                closed(override)
                rejected(address, "CONNECT other.test:443", "other.test", PRIMARY)
                roundtrip(second)
            command(proc, f"device {PRIMARY} allow inherit")
            exchange(address, "example.test", source=PRIMARY)
            expected.append(connect("example.test"))
            rejected(address, "CONNECT other.test:443", "other.test", PRIMARY)
            print("PASS: device-specific allowlist, live block, unblock and inheritance")

            command(proc, f"device {PRIMARY} allow all")
            with open_tunnel(address, "free.test", source=PRIMARY) as independent:
                expected.append(connect("free.test"))
                command(proc, "other")
                closed(second)
                roundtrip(independent)
                command(proc, f"device {PRIMARY} allow inherit")
                closed(independent)
            rejected(address, "CONNECT free.test:443", "free.test", PRIMARY)
            expected.append(plain_http(address, "GET", "other.test", SECONDARY))
        verify_requests(proxy, expected)
        wait_for(lambda: stats(proc)[0] == 0, "Revoked connections still active")
        check(all(row[1] == "0" for row in rows(proc, "devices")), "Stale per-device active count")
        log = events(proc)
        for item in ((PRIMARY, "HTTPS", "allowed", "example.test", "443"),
                     (SECONDARY, "SOCKS5", "allowed", "download.example.test", "443"),
                     (PRIMARY, "HTTPS", "blocked", "free.test", "443"),
                     (SECONDARY, "SOCKS5", "blocked", "other.test", "443"),
                     (SECONDARY, "HTTP", "allowed", "other.test", "80")):
            check(item in log, f"Missing proxy event {item}")
        totals = stats(proc)
        command(proc, "clear")
        check(not events(proc) and stats(proc) == totals, "Clear must affect only the event log")
        stop(proc, address)
        print("PASS: global changes respect overrides, selective disconnects and event snapshots")


def run_auth(exe, proxy):
    with server(exe, proxy, auth=True) as (proc, address):
        for auth in (None, ("test-client", "invalid")):
            with socket.create_connection(address, TIMEOUT, (SECONDARY, 0)) as sock:
                request = "CONNECT example.test:443" if auth else "GET http://example.test/"
                sock.sendall(f"{request} HTTP/1.1\r\nHost: example.test\r\n{auth_header(auth)}\r\n".encode())
                response, fields, _ = read_header(sock)
                check(response[1] == b"407" and fields.get(b"proxy-authenticate", b"").lower().startswith(b"basic"),
                      "HTTP proxy did not challenge missing or wrong credentials")
            with socket.create_connection(address, TIMEOUT, (SECONDARY, 0)) as sock:
                socks_handshake(sock, auth, deny=True)
        command(proc, "peer", "PEER")
        verify_requests(proxy, [])
        exchange(address, "example.test", source=PRIMARY, auth=CREDENTIALS)
        post = plain_http(address, "POST", "plain.test", PRIMARY, CREDENTIALS)
        with socks_tunnel(address, "other.test", PRIMARY, auth=CREDENTIALS) as sock:
            roundtrip(sock)
        command(proc, "peer", "PEER " + PRIMARY)
        with socket.create_connection(address, TIMEOUT, (PRIMARY, 0)) as sock:
            sock.sendall(("CONNECT blocked.test:443 HTTP/1.1\r\nHost: blocked.test:443\r\n"
                          + auth_header(CREDENTIALS) + "\r\n").encode())
            status, _, _ = read_header(sock)
            check(status[1] in (b"403", b"502"), "Upstream refusal ignored")
        verify_requests(proxy, [connect("example.test"), post, connect("other.test"), connect("blocked.test")])
        log = events(proc)
        check(any(ip == SECONDARY and proto in ("HTTP", "HTTPS") and result == "auth"
                  for ip, proto, result, _, _ in log), "Missing HTTP auth event")
        check(any(ip == SECONDARY and proto == "SOCKS5" and result == "auth"
                  for ip, proto, result, _, _ in log), "Missing SOCKS5 auth event")
        check((PRIMARY, "HTTPS", "failed", "blocked.test", "443") in log, "Missing upstream failure event")
        check(stats(proc)[2] >= 3 * 131073, "HTTP POST body was not counted in uploads")
        stop(proc, address)
        print("PASS: HTTP Basic and SOCKS5 authentication, peer binding, secret filtering and failure logs")


def run_gost(exe, proxy):
    with server(exe, proxy, multi=True, auth=True) as (proc, address):
        exchange(address, "example.test", source=PRIMARY, auth=CREDENTIALS)
        with socks_tunnel(address, "other.test", SECONDARY, auth=CREDENTIALS) as sock:
            roundtrip(sock)
        get = plain_http(address, "GET", "plain.test", PRIMARY, CREDENTIALS)
        post = plain_http(address, "POST", "plain.test", SECONDARY, CREDENTIALS)
        verify_requests(proxy, [connect("example.test"), connect("other.test"), get, post])
        stop(proc, address)
        print("PASS: bundled GOST forwards CONNECT, SOCKS5 tunnels, GET and binary POST to mock upstream")


def run(exe, proxy):
    with server(exe, proxy) as (proc, address):
        with socket.create_connection(address, TIMEOUT):
            pass  # An empty TCP probe must not claim the single client slot.
        for request in ("GET /", "CONNECT example.test:0", "CONNECT other.test:65536"):
            rejected(address, request)
        command(proc, "peer", "PEER")
        exchange(address, SITES[0])
        command(proc, "peer", "PEER " + LOOPBACK)
        print("PASS: empty probe, default All mode permits Google and binds a single peer")

        barrier = threading.Barrier(4)
        with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
            jobs = [pool.submit(exchange, address, site, barrier) for site in SITES[1:]]
            for job in jobs:
                job.result()
        verify_requests(proxy, [connect(site) for site in SITES])
        print("PASS: four simultaneous binary echo tunnels")

        command(proc, "limited")
        for site in ("github.com", "api.github.com", "release-assets.githubusercontent.com",
                     "apple.com", "updates.cdn-apple.com"):
            rejected(address, f"CONNECT {site}:443", site)
        verify_requests(proxy, [])
        print("PASS: no special exceptions for GitHub or Apple in custom rules")

        command(proc, "custom")
        for site in ("other.test", "notexample.test", "example.test.invalid", "192.0.2.13",
                     "github.com.invalid", "apple.com", "www.google.com"):
            rejected(address, f"CONNECT {site}:443", site)
        rejected(address, "GET http://other.test/", "other.test")
        exchange(address, "github.com")
        exchange(address, "example.test")
        exchange(address, "cdn.example.test", port=8443)
        exchange(address, "192.0.2.12")
        expected = [connect("github.com"), connect("example.test"),
                    connect("cdn.example.test", 8443), connect("192.0.2.12")]
        expected.append(plain_http(address, "GET", "example.test"))
        expected.append(plain_http(address, "POST", "api.example.test"))
        verify_requests(proxy, expected)
        print("PASS: custom allowlist, label boundaries, IP literals, HTTP GET and binary POST")

        command(proc, "all")
        exchange(address, "www.google.com")
        expected = [connect("www.google.com"), plain_http(address, "GET", "other.test")]
        with socket.create_connection(address, TIMEOUT) as sock:
            sock.sendall(b"CONNECT blocked.test:443 HTTP/1.1\r\nHost: blocked.test:443\r\n\r\n")
            status, _, _ = read_header(sock)
            check(status[1] in (b"403", b"502"), "The relay ignored an upstream refusal")
        expected.append(connect("blocked.test"))
        with open_tunnel(address, "github.com") as keep, open_tunnel(address, "other.test") as drop:
            expected.extend([connect("github.com"), connect("other.test")])
            command(proc, "custom")
            closed(drop)
            roundtrip(keep)
            rejected(address, "CONNECT other.test:443", "other.test")
            exchange(address, "api.github.com")
            expected.append(connect("api.github.com"))
            command(proc, "peer", "PEER " + LOOPBACK)
            stop(proc, address)
            closed(keep)
        verify_requests(proxy, expected)
        print("PASS: all mode honors upstream, live changes close disallowed tunnels, stop releases listener")

    with server(exe, proxy, pin="192.168.1.40") as (proc, address):
        for mode in ("custom", "all"):
            command(proc, mode)
            rejected(address, "CONNECT github.com:443")
            rejected(address, "GET http://example.test/", "example.test")
            command(proc, "peer", "PEER 192.168.1.40")
        stop(proc, address)
        verify_requests(proxy, [])
        print("PASS: pinned IP is enforced in both modes")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python integration.py <test-executable>")
    with socketserver.ThreadingTCPServer((LOOPBACK, 0), LocalEcho) as mock:
        mock.daemon_threads = True
        mock.requests = queue.Queue()
        threading.Thread(target=mock.serve_forever, daemon=True).start()
        try:
            executable = Path(sys.argv[1]).resolve(strict=True)
            if os.environ.get("LANRELAY_TEST_GOST") == "1":
                run_gost(executable, mock)
            else:
                run(executable, mock)
                run_multi(executable, mock)
                run_auth(executable, mock)
        finally:
            mock.shutdown()
