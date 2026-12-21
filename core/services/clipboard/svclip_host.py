#!/usr/bin/env python3
"""
SVMetal v0.7.8 — Windows <-> macOS Bidirectional Plain-Text Clipboard Bridge (Host Side)

Transport: Local-only TCP loopback (127.0.0.1:<port>) connected to QEMU's
`usb-serial` chardev (`-chardev socket,id=svclip,server=on,wait=off,host=127.0.0.1,port=<port>`).
No network access, no public services, and clipboard plaintext is NEVER written to logs.
"""

from __future__ import annotations

import argparse
import base64
import ctypes
from ctypes import wintypes
import hashlib
import json
import os
import signal
import socket
import threading
import time
from datetime import datetime
from pathlib import Path

CF_UNICODETEXT = 13
GMEM_MOVEABLE = 0x0002
MAX_TEXT_BYTES = 1024 * 1024  # 1 MiB UTF-8 safety cap
MAX_LINE_BYTES = int(MAX_TEXT_BYTES * 1.45) + 4096
PROTOCOL_VERSION = 1


class PrivacyLogger:
    """Logs metadata only (direction, byte length, 8-char sha256 prefix). Never logs text."""

    def __init__(self, log_path: Path | None):
        self._path = log_path
        self._lock = threading.Lock()
        if self._path is not None:
            self._path.parent.mkdir(parents=True, exist_ok=True)

    def info(self, msg: str) -> None:
        line = f"{datetime.now().isoformat(timespec='milliseconds')} [svclip-host] {msg}"
        with self._lock:
            if self._path is not None:
                with self._path.open("a", encoding="utf-8") as fh:
                    fh.write(line + "\n")
            else:
                print(line, flush=True)


class ClipboardBackend:
    """Abstract clipboard backend so unit tests never touch the user's live clipboard."""

    def sequence_number(self) -> int:
        raise NotImplementedError

    def read_text(self) -> str | None:
        raise NotImplementedError

    def write_text(self, text: str) -> bool:
        raise NotImplementedError


class Win32Clipboard(ClipboardBackend):
    """Native Win32 Unicode clipboard access via user32/kernel32."""

    def __init__(self) -> None:
        self.user32 = ctypes.WinDLL("user32", use_last_error=True)
        self.kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

        self.user32.GetClipboardSequenceNumber.restype = wintypes.DWORD
        self.user32.OpenClipboard.argtypes = [wintypes.HWND]
        self.user32.OpenClipboard.restype = wintypes.BOOL
        self.user32.CloseClipboard.restype = wintypes.BOOL
        self.user32.EmptyClipboard.restype = wintypes.BOOL
        self.user32.IsClipboardFormatAvailable.argtypes = [wintypes.UINT]
        self.user32.IsClipboardFormatAvailable.restype = wintypes.BOOL
        self.user32.GetClipboardData.argtypes = [wintypes.UINT]
        self.user32.GetClipboardData.restype = wintypes.HANDLE
        self.user32.SetClipboardData.argtypes = [wintypes.UINT, wintypes.HANDLE]
        self.user32.SetClipboardData.restype = wintypes.HANDLE

        self.kernel32.GlobalAlloc.argtypes = [wintypes.UINT, ctypes.c_size_t]
        self.kernel32.GlobalAlloc.restype = wintypes.HGLOBAL
        self.kernel32.GlobalLock.argtypes = [wintypes.HGLOBAL]
        self.kernel32.GlobalLock.restype = ctypes.c_void_p
        self.kernel32.GlobalUnlock.argtypes = [wintypes.HGLOBAL]
        self.kernel32.GlobalUnlock.restype = wintypes.BOOL
        self.kernel32.GlobalFree.argtypes = [wintypes.HGLOBAL]
        self.kernel32.GlobalFree.restype = wintypes.HGLOBAL

    def sequence_number(self) -> int:
        return int(self.user32.GetClipboardSequenceNumber())

    def _open_retry(self, attempts: int = 8, delay: float = 0.015) -> bool:
        for _ in range(attempts):
            if self.user32.OpenClipboard(None):
                return True
            time.sleep(delay)
        return False

    def read_text(self) -> str | None:
        if not self.user32.IsClipboardFormatAvailable(CF_UNICODETEXT):
            return None
        if not self._open_retry():
            return None
        try:
            handle = self.user32.GetClipboardData(CF_UNICODETEXT)
            if not handle:
                return None
            ptr = self.kernel32.GlobalLock(handle)
            if not ptr:
                return None
            try:
                return ctypes.wstring_at(ptr)
            finally:
                self.kernel32.GlobalUnlock(handle)
        finally:
            self.user32.CloseClipboard()

    def write_text(self, text: str) -> bool:
        raw = (text + "\x00").encode("utf-16-le")
        if not self._open_retry():
            return False
        hmem = None
        try:
            if not self.user32.EmptyClipboard():
                return False
            hmem = self.kernel32.GlobalAlloc(GMEM_MOVEABLE, len(raw))
            if not hmem:
                return False
            ptr = self.kernel32.GlobalLock(hmem)
            if not ptr:
                self.kernel32.GlobalFree(hmem)
                return False
            try:
                ctypes.memmove(ptr, raw, len(raw))
            finally:
                self.kernel32.GlobalUnlock(hmem)
            if not self.user32.SetClipboardData(CF_UNICODETEXT, hmem):
                self.kernel32.GlobalFree(hmem)
                return False
            hmem = None
            return True
        finally:
            if hmem:
                self.kernel32.GlobalFree(hmem)
            self.user32.CloseClipboard()


def normalize_for_mac(text: str) -> str:
    """Convert Windows CRLF/CR to LF for macOS terminal and editor cleanliness."""
    return text.replace("\r\n", "\n").replace("\r", "\n")


def normalize_for_win(text: str) -> str:
    """Normalize macOS LF to CRLF for broad Windows application compatibility."""
    return text.replace("\r\n", "\n").replace("\r", "\n").replace("\n", "\r\n")


def sha256_utf8(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def encode_clip_frame(text: str, origin: str, seq: int) -> bytes | None:
    payload = text.encode("utf-8")
    if len(payload) > MAX_TEXT_BYTES:
        return None
    frame = {
        "v": PROTOCOL_VERSION,
        "t": "clip",
        "origin": origin,
        "seq": seq,
        "len": len(payload),
        "sha": hashlib.sha256(payload).hexdigest(),
        "b64": base64.b64encode(payload).decode("ascii"),
    }
    return (json.dumps(frame, separators=(",", ":")) + "\n").encode("ascii")


def decode_clip_frame(line: bytes) -> dict | None:
    if not line or len(line) > MAX_LINE_BYTES:
        return None
    try:
        obj = json.loads(line.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError):
        return None
    if not isinstance(obj, dict) or obj.get("v") != PROTOCOL_VERSION:
        return None
    return obj


class ClipboardBridge:
    """Bidirectional plain-text bridge with loop prevention, dedup, reconnect, and clean shutdown."""

    def __init__(
        self,
        host: str,
        port: int,
        clipboard: ClipboardBackend,
        logger: PrivacyLogger,
        poll_interval: float = 0.15,
        suppress_window: float = 0.6,
        reconnect_delay: float = 0.3,
        send_initial: bool = False,
        stop_file: Path | None = None,
    ) -> None:
        self.host = host
        self.port = port
        self.clip = clipboard
        self.log = logger
        self.poll_interval = poll_interval
        self.suppress_window = suppress_window
        self.reconnect_delay = reconnect_delay
        self.send_initial = send_initial
        self.stop_file = stop_file

        self.stop_event = threading.Event()
        self._state_lock = threading.Lock()
        self._sock_lock = threading.Lock()
        self._sock: socket.socket | None = None

        self._tx_seq = 0
        self._last_win_seq: int | None = None
        self._last_sent_sha: str | None = None
        self._last_remote_sha: str | None = None
        self._last_remote_at: float = 0.0

    def stop(self) -> None:
        self.stop_event.set()
        with self._sock_lock:
            if self._sock is not None:
                try:
                    self._sock.shutdown(socket.SHUT_RDWR)
                except OSError:
                    pass
                try:
                    self._sock.close()
                except OSError:
                    pass
                self._sock = None

    def _send_raw(self, data: bytes) -> bool:
        with self._sock_lock:
            if self._sock is None:
                return False
            try:
                self._sock.sendall(data)
                return True
            except OSError:
                try:
                    self._sock.close()
                except OSError:
                    pass
                self._sock = None
                return False

    def _handle_remote_line(self, line: bytes) -> None:
        msg = decode_clip_frame(line)
        if msg is None:
            return
        mtype = msg.get("t")
        if mtype == "ping":
            self._send_raw(b'{"v":1,"t":"pong","origin":"win"}\n')
            return
        if mtype == "pong":
            return
        if mtype != "clip" or msg.get("origin") != "mac":
            return
        b64 = msg.get("b64")
        if not isinstance(b64, str):
            return
        try:
            raw = base64.b64decode(b64.encode("ascii"), validate=True)
        except Exception:
            self.log.info("drop mac->win invalid base64")
            return
        if len(raw) > MAX_TEXT_BYTES:
            self.log.info(f"drop mac->win oversized bytes={len(raw)}")
            return
        try:
            text_lf = raw.decode("utf-8")
        except UnicodeDecodeError:
            self.log.info("drop mac->win invalid utf8")
            return
        expected_sha = msg.get("sha")
        if isinstance(expected_sha, str) and expected_sha != hashlib.sha256(raw).hexdigest():
            self.log.info("drop mac->win sha mismatch")
            return
        canonical_sha = sha256_utf8(normalize_for_mac(text_lf))

        with self._state_lock:
            if canonical_sha == self._last_remote_sha or canonical_sha == self._last_sent_sha:
                self.log.info(f"skip dup mac->win bytes={len(raw)} sha={canonical_sha[:8]}")
                return
            win_text = normalize_for_win(text_lf)
            ok = self.clip.write_text(win_text)
            if ok:
                self._last_remote_sha = canonical_sha
                self._last_sent_sha = canonical_sha
                self._last_remote_at = time.monotonic()
                self._last_win_seq = self.clip.sequence_number()
                self.log.info(f"sync mac->win bytes={len(raw)} sha={canonical_sha[:8]}")
            else:
                self.log.info("warn mac->win clipboard write failed")

    def _poll_windows_clipboard(self) -> None:
        if not self.send_initial:
            with self._state_lock:
                self._last_win_seq = self.clip.sequence_number()
                cur = self.clip.read_text()
                if cur is not None:
                    self._last_sent_sha = sha256_utf8(normalize_for_mac(cur))

        while not self.stop_event.is_set():
            if self.stop_file is not None and self.stop_file.exists():
                self.stop()
                break
            seq = self.clip.sequence_number()
            need_read = False
            with self._state_lock:
                if seq != self._last_win_seq:
                    need_read = True
            if need_read:
                text = self.clip.read_text()
                if text is None:
                    with self._state_lock:
                        self._last_win_seq = seq
                else:
                    canonical = normalize_for_mac(text)
                    digest = sha256_utf8(canonical)
                    skip = False
                    tx_seq = 0
                    with self._state_lock:
                        now = time.monotonic()
                        if digest == self._last_sent_sha or digest == self._last_remote_sha:
                            skip = True
                            self._last_win_seq = seq
                        elif (
                            self._last_remote_sha == digest
                            and (now - self._last_remote_at) < self.suppress_window
                        ):
                            skip = True
                            self._last_win_seq = seq
                        else:
                            self._tx_seq += 1
                            tx_seq = self._tx_seq
                    if not skip:
                        frame = encode_clip_frame(canonical, "win", tx_seq)
                        if frame is None:
                            with self._state_lock:
                                self._last_win_seq = seq
                            self.log.info(
                                f"drop win->mac oversized bytes={len(canonical.encode('utf-8'))}"
                            )
                        elif self._send_raw(frame):
                            with self._state_lock:
                                self._last_sent_sha = digest
                                self._last_win_seq = seq
                            self.log.info(
                                f"sync win->mac bytes={len(canonical.encode('utf-8'))} sha={digest[:8]}"
                            )
                        # If socket is temporarily disconnected, keep _last_win_seq unchanged so
                        # the latest clipboard text is automatically flushed once reconnected.
            self.stop_event.wait(self.poll_interval)

    def run(self) -> None:
        self.log.info(f"starting bridge endpoint={self.host}:{self.port} max_bytes={MAX_TEXT_BYTES}")
        poller = threading.Thread(target=self._poll_windows_clipboard, daemon=True)
        poller.start()
        try:
            while not self.stop_event.is_set():
                sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
                sock.settimeout(0.5)
                try:
                    sock.connect((self.host, self.port))
                except OSError:
                    sock.close()
                    self.stop_event.wait(self.reconnect_delay)
                    continue

                sock.settimeout(0.25)
                with self._sock_lock:
                    self._sock = sock
                self.log.info("connected to local qemu chardev")
                buf = bytearray()
                try:
                    while not self.stop_event.is_set():
                        try:
                            chunk = sock.recv(8192)
                        except socket.timeout:
                            continue
                        except OSError:
                            break
                        if not chunk:
                            break
                        buf.extend(chunk)
                        if len(buf) > MAX_LINE_BYTES:
                            buf.clear()
                            self.log.info("warn dropped oversized partial line buffer")
                            continue
                        while True:
                            nl = buf.find(b"\n")
                            if nl < 0:
                                break
                            line = bytes(buf[:nl]).strip()
                            del buf[: nl + 1]
                            if line:
                                self._handle_remote_line(line)
                finally:
                    with self._sock_lock:
                        if self._sock is sock:
                            self._sock = None
                    try:
                        sock.close()
                    except OSError:
                        pass
                    self.log.info("disconnected from local qemu chardev")
                    self.stop_event.wait(self.reconnect_delay)
        finally:
            self.stop()
            poller.join(timeout=1.5)
            self.log.info("bridge stopped cleanly")


class MockClipboard(ClipboardBackend):
    """In-memory clipboard for deterministic unit/integration testing."""

    def __init__(self) -> None:
        self._lock = threading.Lock()
        self._seq = 1
        self._text: str | None = None
        self.write_count = 0

    def sequence_number(self) -> int:
        with self._lock:
            return self._seq

    def read_text(self) -> str | None:
        with self._lock:
            return self._text

    def write_text(self, text: str) -> bool:
        with self._lock:
            self._text = text
            self._seq += 1
            self.write_count += 1
            return True

    def user_copy(self, text: str) -> None:
        with self._lock:
            self._text = text
            self._seq += 1


def run_self_test() -> int:
    import tempfile

    with tempfile.TemporaryDirectory() as td:
        log_file = Path(td) / "svclip-test.log"
        logger = PrivacyLogger(log_file)
        clip = MockClipboard()

        srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        srv.bind(("127.0.0.1", 0))
        port = srv.getsockname()[1]
        srv.listen(2)
        srv.settimeout(5.0)

        bridge = ClipboardBridge(
            "127.0.0.1",
            port,
            clip,
            logger,
            poll_interval=0.02,
            reconnect_delay=0.05,
            send_initial=False,
        )
        t = threading.Thread(target=bridge.run, daemon=True)
        t.start()
        try:
            # --- Connection 1 ---
            peer, _ = srv.accept()
            peer.settimeout(3.0)
            peer_file = peer.makefile("rb")

            # 1. Windows -> macOS (Chinese + Japanese + Emoji + multiline code + quotes + CRLF -> LF)
            secret_win = '你好 SVMetal 🎹 日本語\r\nfor i in range(3):\r\n    print("Logic Pro", i)\t# tab'
            expected_mac = '你好 SVMetal 🎹 日本語\nfor i in range(3):\n    print("Logic Pro", i)\t# tab'
            clip.user_copy(secret_win)
            frame = decode_clip_frame(peer_file.readline())
            assert frame is not None and frame["origin"] == "win", f"bad frame: {frame}"
            got = base64.b64decode(frame["b64"]).decode("utf-8")
            assert got == expected_mac, f"mismatch: {got!r}"

            # 2. Duplicate Windows copy must NOT re-send
            clip.user_copy(secret_win)
            time.sleep(0.08)

            # 3. Malformed frames & bad SHA must be safely ignored without crashing
            peer.sendall(b"{not valid json}\n")
            peer.sendall(b'{"v":1,"t":"clip","origin":"mac","sha":"deadbeef","b64":"YWJj"}\n')
            peer.sendall(b'{"v":1,"t":"clip","origin":"mac","b64":"!!!badbase64!!!"}\n')

            # 4. macOS -> Windows (Unicode + multiline shell commands)
            secret_mac = "macOS 双向剪贴板回传 ✅\nsw_vers && curl -I https://example.com\n"
            mac_frame = encode_clip_frame(secret_mac, "mac", 1)
            assert mac_frame is not None
            peer.sendall(mac_frame)

            deadline = time.monotonic() + 2.0
            while time.monotonic() < deadline:
                if clip.read_text() == normalize_for_win(secret_mac):
                    break
                time.sleep(0.02)
            assert clip.read_text() == normalize_for_win(secret_mac), "mac->win failed"

            # 5. Loop prevention: bridge must NOT echo secret_mac back
            peer.settimeout(0.25)
            try:
                echo = peer.recv(4096)
                assert not echo, f"unexpected echo loop: {echo!r}"
            except socket.timeout:
                pass

            # 6. Ping/pong health check
            peer.settimeout(2.0)
            peer.sendall(b'{"v":1,"t":"ping","origin":"mac"}\n')
            pong = decode_clip_frame(peer_file.readline())
            assert pong is not None and pong.get("t") == "pong", f"bad pong: {pong}"

            # 7. Disconnect & Reconnect resilience test
            peer_file.close()
            peer.close()

            peer2, _ = srv.accept()
            peer2.settimeout(3.0)
            peer2_file = peer2.makefile("rb")
            secret_after_reconnect = "断线重连后恢复同步 🔁\nline2"
            clip.user_copy(secret_after_reconnect)
            frame2 = decode_clip_frame(peer2_file.readline())
            assert frame2 is not None and frame2["origin"] == "win", f"reconnect tx failed: {frame2}"
            assert base64.b64decode(frame2["b64"]).decode("utf-8") == secret_after_reconnect

            mac_after_reconnect = "macOS 重连回传 OK\n"
            peer2.sendall(encode_clip_frame(mac_after_reconnect, "mac", 2))
            deadline = time.monotonic() + 2.0
            while time.monotonic() < deadline:
                if clip.read_text() == normalize_for_win(mac_after_reconnect):
                    break
                time.sleep(0.02)
            assert clip.read_text() == normalize_for_win(mac_after_reconnect), "reconnect rx failed"

            # 8. Oversized text (>1 MiB) safely dropped
            oversized = "A" * (MAX_TEXT_BYTES + 128)
            assert encode_clip_frame(oversized, "win", 99) is None

            # 9. Privacy check: zero plaintext leakage in log file
            log_text = log_file.read_text(encoding="utf-8")
            for forbidden in ("SVMetal", "Logic Pro", "sw_vers", "example.com", "重连", "日本語"):
                assert forbidden not in log_text, f"PRIVACY VIOLATION ({forbidden}) in log:\n{log_text}"
            assert log_text.count("connected to local qemu chardev") >= 2, log_text

            peer2_file.close()
            peer2.close()
        finally:
            bridge.stop()
            t.join(timeout=3.0)
            srv.close()

    print(
        "SVCLIP_HOST_SELF_TEST_V078 PASS "
        "(win->mac, mac->win, CJK/Emoji/multiline/code, malformed-guard, dedup, no-loop, reconnect, oversized-guard, privacy, clean-exit)"
    )
    return 0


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
    ap = argparse.ArgumentParser(description="SVMetal v0.8.1 Host Clipboard Bridge")
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=0)
    ap.add_argument("--log", type=Path, default=None)
    ap.add_argument("--stop-file", type=Path, default=None)
    ap.add_argument("--parent-pid", type=int, default=0)
    ap.add_argument("--poll-ms", type=int, default=150)
    ap.add_argument("--self-test", action="store_true")
    args = ap.parse_args()

    if args.self_test:
        return run_self_test()
    if args.host != "127.0.0.1":
        raise SystemExit("Refusing non-loopback host for clipboard privacy.")
    if not (1 <= args.port <= 65535):
        raise SystemExit("Valid local port required.")

    logger = PrivacyLogger(args.log)
    bridge = ClipboardBridge(
        host=args.host,
        port=args.port,
        clipboard=Win32Clipboard(),
        logger=logger,
        poll_interval=max(0.05, args.poll_ms / 1000.0),
        stop_file=args.stop_file,
    )

    if args.parent_pid > 0:
        def _watch_parent():
            while not bridge.stop_event.is_set():
                if not _is_pid_alive(args.parent_pid):
                    logger.info(f"parent watcher PID {args.parent_pid} exited; auto-stopping clipboard bridge")
                    bridge.stop()
                    break
                bridge.stop_event.wait(0.25)
        threading.Thread(target=_watch_parent, daemon=True).start()

    def _on_sig(_signum, _frame):
        bridge.stop()

    signal.signal(signal.SIGINT, _on_sig)
    signal.signal(signal.SIGTERM, _on_sig)
    bridge.run()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
