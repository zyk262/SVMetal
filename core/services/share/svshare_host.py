#!/usr/bin/env python3
"""
SVMetal v0.7.9 — Local-Only Sandboxed WebDAV File Sharing Server (RFC 4918)

Binds strictly to 127.0.0.1:<port> (default 18080).
macOS Finder natively mounts http://10.0.2.2:<port> (via QEMU user NAT) as a read-write volume
for Logic Pro projects (.logicx), MIDI, WAV/AIFF/MP3, installers, scripts, and logs.
Zero Windows SMB changes, zero Windows Firewall changes, zero LAN/WAN exposure.
"""

from __future__ import annotations

import argparse
import email.utils
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import mimetypes
import os
import shutil
import signal
import threading
import time
import urllib.parse
import uuid
from datetime import datetime
from pathlib import Path
from xml.sax.saxutils import escape

CHUNK_SIZE = 65536


class ShareLogger:
    def __init__(self, path: Path | None):
        self._path = path
        self._lock = threading.Lock()
        if path is not None:
            path.parent.mkdir(parents=True, exist_ok=True)

    def info(self, msg: str) -> None:
        line = f"{datetime.now().isoformat(timespec='milliseconds')} [svshare-host] {msg}"
        with self._lock:
            if self._path is not None:
                with self._path.open("a", encoding="utf-8") as fh:
                    fh.write(line + "\n")
            else:
                print(line, flush=True)


def safe_resolve(root: Path, url_path: str) -> Path | None:
    """Resolve URL path strictly inside sandbox root; reject any traversal or symlink escape."""
    parsed = urllib.parse.urlsplit(url_path).path
    decoded = urllib.parse.unquote(parsed)
    # Reject raw traversal segments and backslashes
    if "\\" in decoded or "\x00" in decoded:
        return None
    parts = [p for p in decoded.split("/") if p not in ("", ".")]
    if any(p == ".." for p in parts):
        return None
    root_real = root.resolve()
    candidate = (root_real.joinpath(*parts)).resolve()
    try:
        if not candidate.is_relative_to(root_real):
            return None
    except AttributeError:
        if root_real != candidate and root_real not in candidate.parents:
            return None
    return candidate


def http_date(ts: float) -> str:
    return email.utils.formatdate(ts, usegmt=True)


def iso_date(ts: float) -> str:
    return time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(ts))


def make_etag(st: os.stat_result) -> str:
    return f'"{st.st_mtime_ns:x}-{st.st_size:x}"'


def build_propfind_xml(root: Path, target: Path, depth: int) -> bytes:
    root_real = root.resolve()

    def entry_xml(p: Path) -> str:
        rel = p.resolve().relative_to(root_real).as_posix()
        href = "/" if rel == "." else "/" + urllib.parse.quote(rel)
        is_dir = p.is_dir()
        if is_dir and not href.endswith("/"):
            href += "/"
        st = p.stat()
        dname = escape(p.name if rel != "." else "SVMetal-Share")
        rtype = "<D:collection/>" if is_dir else ""
        clen = "" if is_dir else f"<D:getcontentlength>{st.st_size}</D:getcontentlength>"
        ctype = "" if is_dir else f"<D:getcontenttype>{escape(mimetypes.guess_type(p.name)[0] or 'application/octet-stream')}</D:getcontenttype>"
        return (
            "<D:response>"
            f"<D:href>{escape(href)}</D:href>"
            "<D:propstat><D:prop>"
            f"<D:displayname>{dname}</D:displayname>"
            f"<D:resourcetype>{rtype}</D:resourcetype>"
            f"{clen}{ctype}"
            f"<D:getlastmodified>{http_date(st.st_mtime)}</D:getlastmodified>"
            f"<D:creationdate>{iso_date(st.st_ctime)}</D:creationdate>"
            f"<D:getetag>{escape(make_etag(st))}</D:getetag>"
            "</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat>"
            "</D:response>"
        )

    items = [entry_xml(target)]
    if depth >= 1 and target.is_dir():
        for child in sorted(target.iterdir(), key=lambda x: x.name.lower()):
            try:
                if child.resolve().is_relative_to(root_real):
                    items.append(entry_xml(child))
            except OSError:
                continue
    body = (
        '<?xml version="1.0" encoding="utf-8"?>'
        '<D:multistatus xmlns:D="DAV:">'
        + "".join(items)
        + "</D:multistatus>"
    )
    return body.encode("utf-8")


class SVWebDavHandler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "SVMetal-WebDAV/0.7.9"

    def log_message(self, fmt: str, *args) -> None:
        logger: ShareLogger = self.server.sv_logger  # type: ignore[attr-defined]
        logger.info(f"{self.command} {self.path} -> {fmt % args}")

    def _root(self) -> Path:
        return self.server.sv_root  # type: ignore[attr-defined]

    def _send_empty(self, code: int, headers: dict[str, str] | None = None) -> None:
        self.send_response(code)
        self.send_header("Content-Length", "0")
        if headers:
            for k, v in headers.items():
                self.send_header(k, v)
        self.end_headers()

    def _send_bytes(self, code: int, data: bytes, ctype: str, headers: dict[str, str] | None = None) -> None:
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(data)))
        if headers:
            for k, v in headers.items():
                self.send_header(k, v)
        self.end_headers()
        self.wfile.write(data)

    def _consume_body(self) -> bytes:
        cl = int(self.headers.get("Content-Length", "0") or "0")
        return self.rfile.read(cl) if cl > 0 else b""

    def do_OPTIONS(self) -> None:
        self._send_empty(
            200,
            {
                "DAV": "1, 2",
                "Allow": "OPTIONS, GET, HEAD, PUT, DELETE, MKCOL, MOVE, COPY, PROPFIND, LOCK, UNLOCK",
                "MS-Author-Via": "DAV",
            },
        )

    def do_PROPFIND(self) -> None:
        self._consume_body()
        target = safe_resolve(self._root(), self.path)
        if target is None:
            self._send_empty(403)
            return
        if not target.exists():
            self._send_empty(404)
            return
        depth_hdr = (self.headers.get("Depth") or "1").strip().lower()
        depth = 0 if depth_hdr == "0" else 1
        xml = build_propfind_xml(self._root(), target, depth)
        self._send_bytes(207, xml, "application/xml; charset=utf-8")

    def do_HEAD(self) -> None:
        self._serve_file(send_body=False)

    def do_GET(self) -> None:
        self._serve_file(send_body=True)

    def _serve_file(self, send_body: bool) -> None:
        target = safe_resolve(self._root(), self.path)
        if target is None:
            self._send_empty(403)
            return
        if not target.exists():
            self._send_empty(404)
            return
        if target.is_dir():
            # Simple HTML directory listing for browser inspection
            entries = sorted(target.iterdir(), key=lambda x: x.name.lower())
            rows = "".join(
                f'<li><a href="{urllib.parse.quote(e.name)}{"/" if e.is_dir() else ""}">{escape(e.name)}{"/" if e.is_dir() else ""}</a></li>'
                for e in entries
            )
            html = f"<!doctype html><html><body><h3>SVMetal Share</h3><ul>{rows}</ul></body></html>".encode("utf-8")
            if send_body:
                self._send_bytes(200, html, "text/html; charset=utf-8")
            else:
                self._send_empty(200, {"Content-Type": "text/html; charset=utf-8"})
            return

        st = target.stat()
        size = st.st_size
        ctype = mimetypes.guess_type(target.name)[0] or "application/octet-stream"
        rng = self.headers.get("Range")
        start, end = 0, size - 1
        status = 200
        if rng and rng.startswith("bytes=") and size > 0:
            spec = rng[6:].split(",", 1)[0].strip()
            a, b = spec.split("-", 1)
            if a == "":
                n = int(b)
                start = max(0, size - n)
            else:
                start = int(a)
                end = int(b) if b else size - 1
            if start > end or start >= size:
                self._send_empty(416, {"Content-Range": f"bytes */{size}"})
                return
            end = min(end, size - 1)
            status = 206

        length = 0 if size == 0 else (end - start + 1)
        self.send_response(status)
        self.send_header("Content-Type", ctype)
        self.send_header("Accept-Ranges", "bytes")
        self.send_header("Last-Modified", http_date(st.st_mtime))
        self.send_header("ETag", make_etag(st))
        if status == 206:
            self.send_header("Content-Range", f"bytes {start}-{end}/{size}")
        self.send_header("Content-Length", str(length))
        self.end_headers()
        if not send_body or length == 0:
            return
        with target.open("rb") as fh:
            fh.seek(start)
            left = length
            while left > 0:
                chunk = fh.read(min(CHUNK_SIZE, left))
                if not chunk:
                    break
                self.wfile.write(chunk)
                left -= len(chunk)

    def do_PUT(self) -> None:
        target = safe_resolve(self._root(), self.path)
        if target is None or target == self._root().resolve():
            self._consume_body()
            self._send_empty(403)
            return
        if not target.parent.exists():
            self._consume_body()
            self._send_empty(409)
            return
        existed = target.exists()
        if self.headers.get("Expect", "").lower() == "100-continue":
            self.send_response_only(100)
            self.end_headers()
        te = (self.headers.get("Transfer-Encoding") or "").lower()
        tmp = target.with_name(f".svtmp-{uuid.uuid4().hex}")
        try:
            with tmp.open("wb") as out:
                if "chunked" in te:
                    while True:
                        line = self.rfile.readline().strip()
                        sz = int(line.split(b";", 1)[0], 16)
                        if sz == 0:
                            self.rfile.readline()
                            break
                        left = sz
                        while left > 0:
                            data = self.rfile.read(min(CHUNK_SIZE, left))
                            if not data:
                                break
                            out.write(data)
                            left -= len(data)
                        self.rfile.readline()
                else:
                    left = int(self.headers.get("Content-Length", "0") or "0")
                    while left > 0:
                        data = self.rfile.read(min(CHUNK_SIZE, left))
                        if not data:
                            break
                        out.write(data)
                        left -= len(data)
            os.replace(tmp, target)
        except Exception:
            if tmp.exists():
                tmp.unlink(missing_ok=True)
            self._send_empty(500)
            return
        self._send_empty(204 if existed else 201)

    def do_MKCOL(self) -> None:
        self._consume_body()
        target = safe_resolve(self._root(), self.path)
        if target is None:
            self._send_empty(403)
            return
        if target.exists():
            self._send_empty(405)
            return
        if not target.parent.exists():
            self._send_empty(409)
            return
        target.mkdir()
        self._send_empty(201)

    def do_DELETE(self) -> None:
        self._consume_body()
        target = safe_resolve(self._root(), self.path)
        if target is None or target == self._root().resolve():
            self._send_empty(403)
            return
        if not target.exists():
            self._send_empty(404)
            return
        if target.is_dir():
            shutil.rmtree(target)
        else:
            target.unlink()
        self._send_empty(204)

    def _move_or_copy(self, is_move: bool) -> None:
        self._consume_body()
        src = safe_resolve(self._root(), self.path)
        dest_hdr = self.headers.get("Destination")
        if src is None or not dest_hdr:
            self._send_empty(400)
            return
        if not src.exists():
            self._send_empty(404)
            return
        dst = safe_resolve(self._root(), dest_hdr)
        if dst is None or dst == self._root().resolve():
            self._send_empty(403)
            return
        if not dst.parent.exists():
            self._send_empty(409)
            return
        existed = dst.exists()
        overwrite = (self.headers.get("Overwrite") or "T").upper() != "F"
        if existed and not overwrite:
            self._send_empty(412)
            return
        if existed:
            if dst.is_dir():
                shutil.rmtree(dst)
            else:
                dst.unlink()
        if is_move:
            shutil.move(str(src), str(dst))
        else:
            if src.is_dir():
                shutil.copytree(src, dst)
            else:
                shutil.copy2(src, dst)
        self._send_empty(204 if existed else 201)

    def do_MOVE(self) -> None:
        self._move_or_copy(is_move=True)

    def do_COPY(self) -> None:
        self._move_or_copy(is_move=False)

    def do_LOCK(self) -> None:
        self._consume_body()
        target = safe_resolve(self._root(), self.path)
        if target is None:
            self._send_empty(403)
            return
        token = f"opaquelocktoken:{uuid.uuid4()}"
        xml = (
            '<?xml version="1.0" encoding="utf-8"?>'
            '<D:prop xmlns:D="DAV:"><D:lockdiscovery><D:activelock>'
            "<D:locktype><D:write/></D:locktype><D:lockscope><D:exclusive/></D:lockscope>"
            "<D:depth>0</D:depth><D:timeout>Second-600</D:timeout>"
            f"<D:locktoken><D:href>{token}</D:href></D:locktoken>"
            "</D:activelock></D:lockdiscovery></D:prop>"
        ).encode("utf-8")
        self._send_bytes(200, xml, "application/xml; charset=utf-8", {"Lock-Token": f"<{token}>"})

    def do_UNLOCK(self) -> None:
        self._consume_body()
        self._send_empty(204)


def run_self_test() -> int:
    import http.client
    import tempfile

    with tempfile.TemporaryDirectory() as td:
        root = Path(td) / "shared"
        root.mkdir()
        log_file = Path(td) / "svshare-test.log"
        httpd = ThreadingHTTPServer(("127.0.0.1", 0), SVWebDavHandler)
        httpd.sv_root = root  # type: ignore[attr-defined]
        httpd.sv_logger = ShareLogger(log_file)  # type: ignore[attr-defined]
        port = httpd.server_address[1]
        t = threading.Thread(target=httpd.serve_forever, kwargs={"poll_interval": 0.1}, daemon=True)
        t.start()
        try:
            conn = http.client.HTTPConnection("127.0.0.1", port, timeout=5)
            # 1. OPTIONS
            conn.request("OPTIONS", "/")
            r = conn.getresponse(); r.read()
            assert r.status == 200 and "1, 2" in (r.getheader("DAV") or "")

            # 2. Path traversal blocked -> 403
            conn.request("GET", "/../outside.txt")
            r = conn.getresponse(); r.read()
            assert r.status == 403, f"Traversal not blocked: {r.status}"

            # 3. MKCOL Unicode Logic project bundle directory
            proj_dir = urllib.parse.quote("/Logic 工程.logicx")
            conn.request("MKCOL", proj_dir)
            r = conn.getresponse(); r.read()
            assert r.status == 201

            # 4. PUT 2 MiB binary audio blob
            payload = os.urandom(2 * 1024 * 1024)
            wav_url = proj_dir + "/Track01.wav"
            conn.request("PUT", wav_url, body=payload)
            r = conn.getresponse(); r.read()
            assert r.status == 201

            # 5. PROPFIND depth 1
            conn.request("PROPFIND", proj_dir, headers={"Depth": "1"})
            r = conn.getresponse(); xml = r.read().decode("utf-8")
            assert r.status == 207 and "Track01.wav" in xml

            # 6. GET full + SHA256 verify
            conn.request("GET", wav_url)
            r = conn.getresponse(); got = r.read()
            assert r.status == 200 and hashlib.sha256(got).hexdigest() == hashlib.sha256(payload).hexdigest()

            # 7. GET Range partial read
            conn.request("GET", wav_url, headers={"Range": "bytes=1024-2047"})
            r = conn.getresponse(); part = r.read()
            assert r.status == 206 and part == payload[1024:2048]

            # 8. LOCK / UNLOCK (macOS Finder write compatibility)
            conn.request("LOCK", wav_url)
            r = conn.getresponse(); r.read()
            tok = r.getheader("Lock-Token") or ""
            assert r.status == 200 and "opaquelocktoken:" in tok
            conn.request("UNLOCK", wav_url, headers={"Lock-Token": tok})
            r = conn.getresponse(); r.read()
            assert r.status == 204

            # 9. COPY & MOVE & DELETE
            copy_url = proj_dir + "/Track01_copy.wav"
            conn.request("COPY", wav_url, headers={"Destination": f"http://127.0.0.1:{port}{copy_url}"})
            r = conn.getresponse(); r.read()
            assert r.status == 201
            move_url = proj_dir + "/Track01_renamed.wav"
            conn.request("MOVE", copy_url, headers={"Destination": f"http://127.0.0.1:{port}{move_url}"})
            r = conn.getresponse(); r.read()
            assert r.status == 201
            conn.request("DELETE", proj_dir)
            r = conn.getresponse(); r.read()
            assert r.status == 204 and not (root / "Logic 工程.logicx").exists()
            conn.close()
        finally:
            httpd.shutdown()
            httpd.server_close()
            t.join(timeout=2.0)
    print("SVSHARE_HOST_SELF_TEST PASS (RFC4918 OPTIONS/PROPFIND/MKCOL/PUT-2MiB/GET/Range/LOCK/COPY/MOVE/DELETE/anti-traversal)")
    return 0


import ctypes
import socket


class ExclusiveThreadingHTTPServer(ThreadingHTTPServer):
    allow_reuse_address = False

    def server_bind(self) -> None:
        if os.name == "nt" and hasattr(socket, "SO_EXCLUSIVEADDRUSE"):
            self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        super().server_bind()


def _is_pid_alive(pid: int) -> bool:
    if pid <= 0:
        return True
    if os.name == "nt":
        k32 = ctypes.WinDLL("kernel32", use_last_error=True)
        k32.OpenProcess.argtypes = [ctypes.c_uint32, ctypes.c_int, ctypes.c_uint32]
        k32.OpenProcess.restype = ctypes.c_void_p
        k32.GetExitCodeProcess.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_uint32)]
        k32.GetExitCodeProcess.restype = ctypes.c_int
        k32.CloseHandle.argtypes = [ctypes.c_void_p]
        k32.CloseHandle.restype = ctypes.c_int
        h = k32.OpenProcess(0x00101000, False, int(pid))
        if not h:
            return ctypes.get_last_error() == 5
        try:
            code = ctypes.c_uint32(0)
            return bool(k32.GetExitCodeProcess(h, ctypes.byref(code))) and code.value == 259
        finally:
            k32.CloseHandle(h)
    try:
        os.kill(pid, 0)
        return True
    except OSError:
        return False


def main() -> int:
    ap = argparse.ArgumentParser(description="SVMetal v0.8.1 Local-Only Sandboxed WebDAV Server")
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=18080)
    ap.add_argument("--root", type=Path, default=None)
    ap.add_argument("--log", type=Path, default=None)
    ap.add_argument("--stop-file", type=Path, default=None)
    ap.add_argument("--parent-pid", type=int, default=0)
    ap.add_argument("--self-test", action="store_true")
    args = ap.parse_args()

    if args.self_test:
        return run_self_test()
    if args.host != "127.0.0.1":
        raise SystemExit("Refusing non-loopback host for file-sharing security.")
    if args.root is None:
        args.root = Path(__file__).resolve().parents[1] / "shared"
    args.root.mkdir(parents=True, exist_ok=True)

    logger = ShareLogger(args.log)
    httpd = ExclusiveThreadingHTTPServer((args.host, args.port), SVWebDavHandler)
    httpd.sv_root = args.root.resolve()  # type: ignore[attr-defined]
    httpd.sv_logger = logger  # type: ignore[attr-defined]

    stop_ev = threading.Event()
    def _on_sig(_s, _f):
        stop_ev.set()
        threading.Thread(target=httpd.shutdown, daemon=True).start()

    signal.signal(signal.SIGINT, _on_sig)
    signal.signal(signal.SIGTERM, _on_sig)

    def _watch_stop():
        while not stop_ev.is_set():
            if args.stop_file is not None and args.stop_file.exists():
                stop_ev.set()
                httpd.shutdown()
                break
            if args.parent_pid > 0 and not _is_pid_alive(args.parent_pid):
                logger.info(f"parent watcher PID {args.parent_pid} exited; auto-stopping WebDAV server")
                stop_ev.set()
                httpd.shutdown()
                break
            stop_ev.wait(0.2)

    logger.info(f"starting sandboxed WebDAV endpoint=http://{args.host}:{args.port} root={args.root.resolve()}")
    wt = threading.Thread(target=_watch_stop, daemon=True)
    wt.start()
    try:
        httpd.serve_forever(poll_interval=0.2)
    finally:
        stop_ev.set()
        httpd.server_close()
        wt.join(timeout=1.5)
        logger.info("WebDAV server stopped cleanly")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
