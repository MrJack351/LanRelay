"""Offline relay check. Run python integration.py <path to the test executable>."""

import collections
import concurrent.futures
import os
from pathlib import Path
import queue
import socket
import socketserver
import subprocess
import sys
import threading


SITES = (
    "github.com", "api.github.com", "release-assets.githubusercontent.com",
    "updates.cdn-apple.com", "fcs-keys-pub-prod.cdn-apple.com",
)
TIMEOUT = 10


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
    return header.split(b"\r\n", 1)[0].split(), tail


class LocalEcho(socketserver.BaseRequestHandler):
    """Terminate CONNECT on loopback and echo directly. Never resolve a target."""

    def handle(self):
        sock = self.request
        sock.settimeout(TIMEOUT)
        try:
            line, tail = read_header(sock)
            self.server.requests.put(line[:2])
            sock.sendall(b"HTTP/1.1 200 Connection Established\r\n\r\n" + tail)
            while True:
                block = sock.recv(65536)
                if not block:
                    return
                sock.sendall(block)
        except (ConnectionError, socket.timeout, AssertionError):
            # Some builds check if a proxy is listening with an empty TCP probe.
            return


def start_address(proc, port):
    result = queue.Queue()
    threading.Thread(target=lambda: result.put(proc.stdout.readline()), daemon=True).start()
    try:
        line = result.get(timeout=TIMEOUT).strip().lstrip("\ufeff")
    except queue.Empty:
        raise AssertionError("Timed out waiting for the test server's READY message") from None
    check(line.startswith("READY "), "Unexpected server greeting: " + repr(line))
    ip, actual_port = line[6:].rsplit(":", 1)
    check(int(actual_port) == port, "The test server ignored the requested port")
    check(ip == "127.0.0.1", "Expected a loopback-only listener")
    # Verify that the advertised IP belongs to this computer before dialing it.
    with socket.socket() as local:
        local.bind((ip, 0))
    return ip, port


def open_tunnel(address, site):
    sock = socket.create_connection(address, TIMEOUT)
    try:
        target = site + ":443"
        sock.sendall(("CONNECT " + target + " HTTP/1.1\r\nHost: " + target + "\r\n\r\n").encode())
        status, tail = read_header(sock)
        check(status[1:2] == [b"200"] and not tail, "CONNECT failed for " + site + ": " + repr(status))
        return sock
    except BaseException:
        sock.close()
        raise


def exchange(address, site, barrier=None):
    with open_tunnel(address, site) as sock:
        if barrier:
            barrier.wait(timeout=TIMEOUT)
        payload = os.urandom(131073)
        sock.sendall(payload)
        received = bytearray()
        while len(received) < len(payload):
            part = sock.recv(len(payload) - len(received))
            check(part, "Early EOF while receiving the response for " + site)
            received.extend(part)
        check(received == payload, "Tunnel corrupted data for " + site)


def rejected(address, request):
    with socket.create_connection(address, TIMEOUT) as sock:
        try:
            sock.sendall((request + " HTTP/1.1\r\nHost: github.com\r\n\r\n").encode())
            with sock.makefile("rb") as reader:
                status = reader.readline(4096).split()
            check(not status or (len(status) >= 2 and status[1].startswith(b"4")),
                  "Unexpected reply for " + request + ": " + repr(status))
        except ConnectionResetError:
            pass


def run(exe, proxy):
    with socket.socket() as unused:
        unused.bind(("127.0.0.1", 0))
        port = unused.getsockname()[1]
    cmd = [str(exe), "--test-server", str(proxy.server_address[1]), str(port)]
    proc = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                            text=True, encoding="utf-8", errors="replace")
    try:
        address = start_address(proc, port)
        with socket.create_connection(address, TIMEOUT):
            pass  # The tablet first opens and closes TCP without an HTTP request.
        for request in ("GET /", "CONNECT example.invalid:443", "CONNECT github.com.invalid:443",
                        "CONNECT github.com:80", "CONNECT 127.0.0.1:443"):
            rejected(address, request)
        exchange(address, SITES[0])
        print("PASS: empty TCP probe, target restrictions and HTTPS CONNECT")

        barrier = threading.Barrier(4)
        with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
            jobs = [pool.submit(exchange, address, site, barrier) for site in SITES[1:]]
            for job in jobs:
                job.result()
        print("PASS: four simultaneous binary echo tunnels")

        with open_tunnel(address, SITES[0]) as active:
            proc.communicate(input="\n", timeout=TIMEOUT)
            check(proc.returncode == 0, "Server returned " + str(proc.returncode))
            try:
                check(not active.recv(1), "A tunnel stayed open after stop")
            except ConnectionResetError:
                pass
        actual = collections.Counter()
        while not proxy.requests.empty():
            actual[tuple(proxy.requests.get_nowait())] += 1
        expected = collections.Counter((b"CONNECT", (site + ":443").encode()) for site in SITES + SITES[:1])
        check(actual == expected, "Unexpected upstream requests: " + repr(actual))
        with socket.socket() as probe:
            probe.settimeout(3)
            check(probe.connect_ex(address) != 0, "Listener still accepts connections")
        print("PASS: only approved requests reached loopback, active tunnel and listener closed")
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait(timeout=TIMEOUT)


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python integration.py <test-executable>")
    with socketserver.ThreadingTCPServer(("127.0.0.1", 0), LocalEcho) as mock:
        mock.daemon_threads = True
        mock.requests = queue.Queue()
        threading.Thread(target=mock.serve_forever, daemon=True).start()
        try:
            run(Path(sys.argv[1]).resolve(strict=True), mock)
        finally:
            mock.shutdown()
