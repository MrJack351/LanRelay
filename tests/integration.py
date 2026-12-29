"""Offline tests. Run python integration.py <path to ServerTest.exe>."""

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


SITES = (
    "www.google.com", "api.github.com", "example.test",
    "cdn-apple.com", "other.test",
)
TIMEOUT = 10
LOOPBACK = "127.0.0.1"


def check(ok, message):
    if not ok:
        raise AssertionError(message)


def read_header(sock):
    data = bytearray()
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
            self.server.requests.put((method, target))
            if method == b"CONNECT":
                if target == b"blocked.test:443":
                    sock.sendall(b"HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n")
                    return
                sock.sendall(b"HTTP/1.1 200 Connection Established\r\n\r\n" + tail)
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


def command(proc, action, expected=None):
    proc.stdin.write(action + "\n")
    proc.stdin.flush()
    line = line_from(proc)
    check(line == (expected or "OK " + action), "Unexpected reply for " + action + ": " + line)


@contextmanager
def server(exe, proxy, pin=None):
    cmd = [str(exe), "--test-server", str(proxy.server_address[1]), "0"]
    if pin:
        cmd.append(pin)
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
            proc.kill()
            proc.wait(timeout=TIMEOUT)


def stop(proc, address):
    proc.communicate(input="\n", timeout=TIMEOUT)
    check(proc.returncode == 0, "Server returned " + str(proc.returncode))
    with socket.socket() as probe:
        probe.settimeout(3)
        check(probe.connect_ex(address) != 0, "Listener still accepts connections")


def open_tunnel(address, site, port=443):
    sock = socket.create_connection(address, TIMEOUT)
    try:
        target = f"{site}:{port}"
        sock.sendall(f"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\n\r\n".encode())
        status, _, tail = read_header(sock)
        check(status[1:2] == [b"200"] and not tail, "CONNECT failed for " + site + ": " + repr(status))
        return sock
    except BaseException:
        sock.close()
        raise


def roundtrip(sock):
    payload = os.urandom(131073)
    sock.sendall(payload)
    check(read_exact(sock, len(payload)) == payload, "Tunnel corrupted data")


def exchange(address, site, barrier=None, port=443):
    with open_tunnel(address, site, port) as sock:
        if barrier:
            barrier.wait(timeout=TIMEOUT)
        roundtrip(sock)


def closed(sock):
    try:
        check(not sock.recv(1), "A tunnel that should have closed stayed open")
    except ConnectionResetError:
        pass


def rejected(address, request, host="github.com"):
    with socket.create_connection(address, TIMEOUT) as sock:
        try:
            sock.sendall(f"{request} HTTP/1.1\r\nHost: {host}\r\n\r\n".encode())
            with sock.makefile("rb") as reader:
                status = reader.readline(4096).split()
            check(not status or (len(status) >= 2 and status[1].startswith(b"4")),
                  "Unexpected reply for " + request + ": " + repr(status))
        except ConnectionResetError:
            pass


def plain_http(address, method, site):
    target = f"http://{site}/update?source=wifi"
    body = os.urandom(131073) if method == "POST" else b""
    header = (f"{method} {target} HTTP/1.1\r\nHost: {site}\r\n"
              f"Content-Length: {len(body)}\r\nConnection: close\r\n\r\n")
    with socket.create_connection(address, TIMEOUT) as sock:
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
            run(Path(sys.argv[1]).resolve(strict=True), mock)
        finally:
            mock.shutdown()
