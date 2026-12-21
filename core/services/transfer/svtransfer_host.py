#!/usr/bin/env python3
"""
SVMetal v0.7.9.1 — SVTransfer Host File Drag-and-Drop Engine (Windows -> macOS)

Architecture:
  - Receives completed SDL3/Reims window drop batches via POST http://127.0.0.1:<port>/host-drop
    authenticated with per-session Bearer token (REIMS_VGPU_WINDOW_HOST_DROP_URL/TOKEN).
  - Strictly loopback-only (127.0.0.1); macOS guest connects via QEMU user-mode NAT 10.0.2.2:<port>.
  - Zero-copy streaming (1 MiB chunks, O(1) RAM even for multi-GB Logic Pro projects & sample libraries).
  - Strict security: rejects Windows symlinks / junctions / reparse points, allows guest to fetch ONLY
    explicitly dropped task items by opaque (task_id, index), never deletes source files, enforces task TTL.
  - Supports single file, multi-file, recursive folders (preserving structure & empty dirs), Chinese/Emoji
    Unicode names, streaming SHA-256 verification, cancel, retry, and mid-transfer source-change detection.
"""

from __future__ import annotations

import argparse
import ctypes
from ctypes import wintypes
import hashlib
import hmac
import json
import os
import posixpath
import re
import secrets
import signal
import socket
import stat
import sys
import threading
import time
import urllib.parse
import uuid
from dataclasses import dataclass, field
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

CHUNK_SIZE = 1024 * 1024  # 1 MiB streaming buffer (never loads large files into RAM)
DEFAULT_TASK_TTL_SECS = 1800  # 30 minutes
ALLOWED_TARGETS = ("desktop", "downloads", "dedicated")
FILE_ATTRIBUTE_REPARSE_POINT = 0x0400
INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF


class TransferLogger:
    def __init__(self, path: Path | None) -> None:
        self.path = path
        self._lock = threading.Lock()

    def info(self, msg: str) -> None:
        line = f"{datetime.now().isoformat(timespec='milliseconds')} [svtransfer-host] {msg}"
        with self._lock:
            if self.path is not None:
                self.path.parent.mkdir(parents=True, exist_ok=True)
                with self.path.open("a", encoding="utf-8") as fh:
                    fh.write(line + "\n")
            else:
                print(line, flush=True)


def is_windows_reparse_or_symlink(path: Path) -> bool:
    """Detect symlinks, NTFS directory junctions, and Windows reparse points without following them."""
    try:
        if path.is_symlink():
            return True
    except OSError:
        return True
    if os.name == "nt":
        try:
            k32 = ctypes.WinDLL("kernel32", use_last_error=True)
            k32.GetFileAttributesW.argtypes = [wintypes.LPCWSTR]
            k32.GetFileAttributesW.restype = wintypes.DWORD
            attrs = k32.GetFileAttributesW(str(path))
            if attrs != INVALID_FILE_ATTRIBUTES and (attrs & FILE_ATTRIBUTE_REPARSE_POINT):
                return True
        except Exception:
            pass
    try:
        st = os.lstat(path)
        if stat.S_ISLNK(st.st_mode):
            return True
    except OSError:
        return True
    return False


def sanitize_rel_path(rel_posix: str) -> str | None:
    """Ensure every relative path sent to guest is strictly relative, clean, and cannot traverse."""
    if not rel_posix or "\x00" in rel_posix or "\\" in rel_posix:
        return None
    if rel_posix.startswith("/") or re.match(r"^[A-Za-z]:", rel_posix):
        return None
    parts = [p for p in rel_posix.split("/") if p != ""]
    if not parts:
        return None
    for p in parts:
        if p in (".", "..") or any(ord(ch) < 32 for ch in p):
            return None
    return "/".join(parts)


@dataclass
class TaskFile:
    index: int
    rel_path: str
    source_path: Path
    size: int
    mtime_ns: int
    sha256: str = ""
    bytes_sent: int = 0
    done: bool = False


@dataclass
class TransferTask:
    task_id: str
    raw_paths: list[str]
    target_dir: str
    created_at: float
    expires_at: float
    state: str = "scanning"  # scanning | queued | transferring | completed | failed | cancelled
    error_code: str = ""
    error_message: str = ""
    root_names: list[str] = field(default_factory=list)
    dirs: list[str] = field(default_factory=list)
    files: list[TaskFile] = field(default_factory=list)
    total_files: int = 0
    total_bytes: int = 0
    bytes_transferred: int = 0
    files_completed: int = 0
    current_file: str = ""
    speed_bps: float = 0.0
    eta_seconds: float | None = None
    saved_paths: list[str] = field(default_factory=list)
    destination_dir: str = ""
    started_transfer_at: float | None = None
    finished_at: float | None = None
    cancel_event: threading.Event = field(default_factory=threading.Event)

    def to_ui_dict(self) -> dict:
        pct = 0.0
        if self.state == "completed":
            pct = 100.0
        elif self.total_bytes > 0:
            pct = min(99.9, round(self.bytes_transferred * 100.0 / self.total_bytes, 1))
        elif self.total_files == 0 and self.state == "completed":
            pct = 100.0
        return {
            "task_id": self.task_id,
            "state": self.state,
            "target_dir": self.target_dir,
            "root_names": self.root_names,
            "total_files": self.total_files,
            "files_completed": self.files_completed,
            "total_bytes": self.total_bytes,
            "bytes_transferred": self.bytes_transferred,
            "percent": pct,
            "current_file": self.current_file,
            "speed_bps": round(self.speed_bps, 1),
            "eta_seconds": None if self.eta_seconds is None else round(self.eta_seconds, 1),
            "saved_paths": self.saved_paths,
            "destination_dir": self.destination_dir,
            "error_code": self.error_code,
            "error_message": self.error_message,
            "created_at": self.created_at,
            "expires_at": self.expires_at,
        }

    def to_guest_manifest(self) -> dict:
        return {
            "task_id": self.task_id,
            "target_dir": self.target_dir,
            "root_names": self.root_names,
            "total_files": self.total_files,
            "total_bytes": self.total_bytes,
            "dirs": self.dirs,
            "files": [
                {
                    "index": f.index,
                    "rel_path": f.rel_path,
                    "size": f.size,
                    "sha256": f.sha256,
                }
                for f in self.files
            ],
        }


class TransferManager:
    def __init__(self, target_dir: str, logger: TransferLogger, task_ttl: int = DEFAULT_TASK_TTL_SECS) -> None:
        assert target_dir in ALLOWED_TARGETS, f"Unsupported target_dir: {target_dir}"
        self.target_dir = target_dir
        self.logger = logger
        self.task_ttl = task_ttl
        self._lock = threading.RLock()
        self._cond = threading.Condition(self._lock)
        self._tasks: dict[str, TransferTask] = {}
        self._order: list[str] = []
        self._seq: int = 0
        self._speed_samples: dict[str, list[tuple[float, int]]] = {}

    def _bump(self) -> None:
        self._seq += 1
        self._cond.notify_all()

    def purge_expired(self) -> None:
        now = time.time()
        with self._cond:
            expired = [tid for tid, t in self._tasks.items() if t.expires_at <= now and t.state != "transferring"]
            for tid in expired:
                self._tasks.pop(tid, None)
                if tid in self._order:
                    self._order.remove(tid)
                self._speed_samples.pop(tid, None)
            if expired:
                self.logger.info(f"purged expired tasks count={len(expired)}")

    def enqueue_drop(self, paths: list[str]) -> TransferTask:
        self.purge_expired()
        now = time.time()
        tid = uuid.uuid4().hex[:12]
        cleaned = [str(p).strip() for p in paths if str(p).strip()]
        task = TransferTask(
            task_id=tid,
            raw_paths=cleaned,
            target_dir=self.target_dir,
            created_at=now,
            expires_at=now + self.task_ttl,
            root_names=[Path(p).name or p for p in cleaned],
        )
        with self._cond:
            self._tasks[tid] = task
            self._order.append(tid)
            # Keep last 30 task records in memory
            while len(self._order) > 30:
                old = self._order.pop(0)
                if old in self._tasks and self._tasks[old].state in ("completed", "failed", "cancelled"):
                    self._tasks.pop(old, None)
                    self._speed_samples.pop(old, None)
            self._bump()
        self.logger.info(f"drop accepted task={tid} items={len(cleaned)} target={self.target_dir}")
        t = threading.Thread(target=self._scan_task, args=(task,), daemon=True)
        t.start()
        return task

    def _scan_task(self, task: TransferTask) -> None:
        """Scan dropped items recursively (rejecting symlinks/reparse points) and stream-hash in O(1) RAM."""
        files: list[TaskFile] = []
        dirs: list[str] = []
        root_names: list[str] = []
        used_roots: set[str] = set()

        def unique_root(name: str) -> str:
            base = name
            n = 1
            cand = base
            while cand.lower() in used_roots:
                p = Path(base)
                cand = f"{p.stem} ({n}){p.suffix}" if p.suffix else f"{base} ({n})"
                n += 1
            used_roots.add(cand.lower())
            return cand

        try:
            if not task.raw_paths:
                raise ValueError("拖放列表为空")
            # Pass 1: enumerate & validate structure + permissions + reparse points
            pending_entries: list[tuple[str, Path, int, int]] = []
            for raw in task.raw_paths:
                if task.cancel_event.is_set():
                    return
                src = Path(raw)
                if not src.exists() and not src.is_symlink():
                    raise FileNotFoundError(f"源文件不存在: {src.name}")
                if is_windows_reparse_or_symlink(src):
                    raise PermissionError(f"安全策略拒绝符号链接或重解析点: {src.name}")

                root_label = unique_root(src.name or "dropped_item")
                root_names.append(root_label)

                if src.is_dir():
                    rel_root = sanitize_rel_path(root_label)
                    if not rel_root:
                        raise PermissionError(f"非法目录名: {root_label}")
                    dirs.append(rel_root)
                    for dirpath, dirnames, filenames in os.walk(src, topdown=True, followlinks=False):
                        if task.cancel_event.is_set():
                            return
                        dp = Path(dirpath)
                        # Reject any nested symlink/junction directory
                        for dname in list(dirnames):
                            sub = dp / dname
                            if is_windows_reparse_or_symlink(sub):
                                raise PermissionError(f"安全策略拒绝目录内的符号链接或重解析点: {dname}")
                            rel_d = sanitize_rel_path(posixpath.join(rel_root, sub.relative_to(src).as_posix()))
                            if not rel_d:
                                raise PermissionError(f"非法子目录路径: {dname}")
                            dirs.append(rel_d)
                        for fname in filenames:
                            fpath = dp / fname
                            if is_windows_reparse_or_symlink(fpath):
                                raise PermissionError(f"安全策略拒绝文件符号链接或重解析点: {fname}")
                            st = os.lstat(fpath)
                            if not stat.S_ISREG(st.st_mode):
                                raise PermissionError(f"不支持非常规文件: {fname}")
                            # Verify read access upfront
                            with fpath.open("rb"):
                                pass
                            rel_f = sanitize_rel_path(posixpath.join(rel_root, fpath.relative_to(src).as_posix()))
                            if not rel_f:
                                raise PermissionError(f"非法文件路径: {fname}")
                            pending_entries.append((rel_f, fpath, st.st_size, st.st_mtime_ns))
                else:
                    st = os.lstat(src)
                    if not stat.S_ISREG(st.st_mode):
                        raise PermissionError(f"不支持非常规文件: {src.name}")
                    with src.open("rb"):
                        pass
                    rel_f = sanitize_rel_path(root_label)
                    if not rel_f:
                        raise PermissionError(f"非法文件名: {root_label}")
                    pending_entries.append((rel_f, src, st.st_size, st.st_mtime_ns))

            total_bytes = sum(e[2] for e in pending_entries)
            with self._cond:
                task.root_names = root_names
                task.dirs = sorted(set(dirs))
                task.total_files = len(pending_entries)
                task.total_bytes = total_bytes
                task.current_file = "正在校验源文件 SHA-256..."
                self._bump()

            # Pass 2: streaming SHA-256 in 1 MiB chunks (zero full-file RAM buffering)
            for idx, (rel_f, fpath, expected_sz, expected_mtime) in enumerate(pending_entries):
                if task.cancel_event.is_set():
                    return
                h = hashlib.sha256()
                read_total = 0
                with fpath.open("rb") as fh:
                    while True:
                        if task.cancel_event.is_set():
                            return
                        chunk = fh.read(CHUNK_SIZE)
                        if not chunk:
                            break
                        h.update(chunk)
                        read_total += len(chunk)
                st_after = os.lstat(fpath)
                if read_total != expected_sz or st_after.st_mtime_ns != expected_mtime:
                    raise RuntimeError(f"校验期间源文件被修改: {fpath.name}")
                files.append(
                    TaskFile(
                        index=idx,
                        rel_path=rel_f,
                        source_path=fpath,
                        size=expected_sz,
                        mtime_ns=expected_mtime,
                        sha256=h.hexdigest(),
                    )
                )

            with self._cond:
                if task.cancel_event.is_set():
                    return
                task.files = files
                task.state = "queued"
                task.current_file = files[0].rel_path if files else (dirs[0] if dirs else "")
                self._bump()
            self.logger.info(
                f"task ready task={task.task_id} files={task.total_files} dirs={len(task.dirs)} bytes={task.total_bytes}"
            )
        except PermissionError as exc:
            code = "SYMLINK_REJECTED" if "符号链接" in str(exc) else "HOST_PERMISSION_DENIED"
            self.mark_error(task.task_id, code, str(exc))
        except FileNotFoundError as exc:
            self.mark_error(task.task_id, "SOURCE_MISSING", str(exc))
        except Exception as exc:
            self.mark_error(task.task_id, "SCAN_FAILED", str(exc))

    def get_task(self, task_id: str) -> TransferTask | None:
        with self._lock:
            return self._tasks.get(task_id)

    def list_tasks_ui(self) -> list[dict]:
        self.purge_expired()
        with self._lock:
            return [self._tasks[tid].to_ui_dict() for tid in reversed(self._order) if tid in self._tasks]

    def poll_for_guest(self, since_seq: int, timeout: float = 5.0) -> dict:
        self.purge_expired()
        deadline = time.monotonic() + max(0.1, min(timeout, 15.0))
        with self._cond:
            while True:
                queued = [self._tasks[tid].to_guest_manifest() for tid in self._order if tid in self._tasks and self._tasks[tid].state == "queued"]
                cancelled = [tid for tid, t in self._tasks.items() if t.state == "cancelled"]
                if queued or self._seq > since_seq:
                    return {"seq": self._seq, "queued_tasks": queued, "cancelled_ids": cancelled}
                rem = deadline - time.monotonic()
                if rem <= 0:
                    return {"seq": self._seq, "queued_tasks": [], "cancelled_ids": cancelled}
                self._cond.wait(timeout=rem)

    def begin_file_stream(self, task_id: str, file_idx: int) -> tuple[TransferTask, TaskFile]:
        with self._cond:
            task = self._tasks.get(task_id)
            if task is None:
                raise KeyError("task not found")
            if task.state == "cancelled" or task.cancel_event.is_set():
                raise RuntimeError("task cancelled")
            if file_idx < 0 or file_idx >= len(task.files):
                raise IndexError("file index out of range")
            tf = task.files[file_idx]
            if task.state == "queued":
                task.state = "transferring"
                task.started_transfer_at = time.monotonic()
                self._speed_samples[task_id] = [(task.started_transfer_at, task.bytes_transferred)]
            task.current_file = tf.rel_path
            tf.bytes_sent = 0
            self._bump()
            return task, tf

    def add_stream_progress(self, task: TransferTask, tf: TaskFile, delta_bytes: int) -> None:
        now = time.monotonic()
        with self._cond:
            tf.bytes_sent += delta_bytes
            task.bytes_transferred = sum(f.bytes_sent for f in task.files)
            samples = self._speed_samples.setdefault(task.task_id, [])
            samples.append((now, task.bytes_transferred))
            # Keep 2.5s rolling window for responsive, stable speed/ETA
            cutoff = now - 2.5
            while len(samples) > 2 and samples[0][0] < cutoff:
                samples.pop(0)
            if len(samples) >= 2:
                dt = samples[-1][0] - samples[0][0]
                db = samples[-1][1] - samples[0][1]
                if dt > 0.05 and db >= 0:
                    task.speed_bps = db / dt
            elif task.started_transfer_at:
                dt = max(0.05, now - task.started_transfer_at)
                task.speed_bps = task.bytes_transferred / dt
            rem_bytes = max(0, task.total_bytes - task.bytes_transferred)
            if task.speed_bps > 1.0:
                task.eta_seconds = rem_bytes / task.speed_bps
            else:
                task.eta_seconds = None

    def mark_file_stream_done(self, task: TransferTask, tf: TaskFile) -> None:
        with self._cond:
            tf.done = True
            task.files_completed = sum(1 for f in task.files if f.done)
            self._bump()

    def mark_completed(self, task_id: str, saved_paths: list[str], destination_dir: str) -> bool:
        with self._cond:
            task = self._tasks.get(task_id)
            if task is None or task.state == "cancelled":
                return False
            task.state = "completed"
            task.bytes_transferred = task.total_bytes
            task.files_completed = task.total_files
            task.saved_paths = saved_paths
            task.destination_dir = destination_dir
            task.eta_seconds = 0.0
            task.finished_at = time.time()
            self._bump()
        self.logger.info(f"task completed task={task_id} files={task.total_files} bytes={task.total_bytes}")
        return True

    def mark_error(self, task_id: str, code: str, message: str) -> bool:
        with self._cond:
            task = self._tasks.get(task_id)
            if task is None or task.state == "cancelled":
                return False
            task.state = "failed"
            task.error_code = code
            task.error_message = message
            task.eta_seconds = None
            task.finished_at = time.time()
            self._bump()
        self.logger.info(f"task failed task={task_id} code={code} msg={message}")
        return True

    def cancel_task(self, task_id: str) -> bool:
        with self._cond:
            task = self._tasks.get(task_id)
            if task is None:
                return False
            if task.state in ("completed", "cancelled"):
                return True
            task.cancel_event.set()
            task.state = "cancelled"
            task.error_code = "CANCELLED"
            task.error_message = "用户已取消传输"
            task.eta_seconds = None
            task.finished_at = time.time()
            self._bump()
        self.logger.info(f"task cancelled task={task_id}")
        return True

    def retry_task(self, task_id: str) -> bool:
        with self._cond:
            task = self._tasks.get(task_id)
            if task is None or task.state not in ("failed", "cancelled"):
                return False
            task.cancel_event = threading.Event()
            task.state = "scanning"
            task.error_code = ""
            task.error_message = ""
            task.files = []
            task.dirs = []
            task.total_files = 0
            task.total_bytes = 0
            task.bytes_transferred = 0
            task.files_completed = 0
            task.speed_bps = 0.0
            task.eta_seconds = None
            task.saved_paths = []
            task.destination_dir = ""
            task.started_transfer_at = None
            task.finished_at = None
            task.expires_at = time.time() + self.task_ttl
            self._bump()
        self.logger.info(f"task retry requested task={task_id}")
        t = threading.Thread(target=self._scan_task, args=(task,), daemon=True)
        t.start()
        return True


class SVTransferHandler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt: str, *args) -> None:
        return

    @property
    def mgr(self) -> TransferManager:
        return self.server.sv_mgr  # type: ignore[attr-defined]

    @property
    def host_token(self) -> str:
        return self.server.sv_token  # type: ignore[attr-defined]

    def _send_json(self, status: int, obj: dict | list) -> None:
        body = json.dumps(obj, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(body)

    def _read_json(self) -> dict | None:
        try:
            length = int(self.headers.get("Content-Length", "0") or "0")
            if length < 0 or length > 4 * 1024 * 1024:
                return None
            raw = self.rfile.read(length) if length > 0 else b"{}"
            val = json.loads(raw.decode("utf-8"))
            return val if isinstance(val, dict) else None
        except Exception:
            return None

    def _check_host_bearer(self) -> bool:
        auth = self.headers.get("Authorization", "")
        if not auth.startswith("Bearer "):
            return False
        got = auth[7:].strip()
        return hmac.compare_digest(got, self.host_token)

    def do_GET(self) -> None:
        parsed = urllib.parse.urlsplit(self.path)
        path = parsed.path
        qs = urllib.parse.parse_qs(parsed.query)

        if path == "/api/health":
            tasks = self.mgr.list_tasks_ui()
            active = sum(1 for t in tasks if t["state"] in ("scanning", "queued", "transferring"))
            self._send_json(
                200,
                {
                    "ok": True,
                    "version": "v0.8.1",
                    "pid": os.getpid(),
                    "parent_pid": getattr(self.server, "sv_parent_pid", 0),
                    "session_id": getattr(self.server, "sv_session_id", ""),
                    "target_dir": self.mgr.target_dir,
                    "active_tasks": active,
                    "total_tasks": len(tasks),
                },
            )
            return

        if path == "/api/tasks":
            self._send_json(200, {"tasks": self.mgr.list_tasks_ui(), "target_dir": self.mgr.target_dir})
            return

        if path == "/api/poll":
            since = int((qs.get("since") or ["0"])[0])
            timeout = float((qs.get("timeout") or ["5"])[0])
            res = self.mgr.poll_for_guest(since, timeout=timeout)
            self._send_json(200, res)
            return

        m_manifest = re.fullmatch(r"/api/tasks/([0-9a-f]+)/manifest", path)
        if m_manifest:
            task = self.mgr.get_task(m_manifest.group(1))
            if task is None:
                self._send_json(404, {"error": "task_not_found"})
                return
            self._send_json(200, task.to_guest_manifest())
            return

        m_file = re.fullmatch(r"/api/tasks/([0-9a-f]+)/files/(\d+)", path)
        if m_file:
            tid, idx = m_file.group(1), int(m_file.group(2))
            try:
                task, tf = self.mgr.begin_file_stream(tid, idx)
            except KeyError:
                self._send_json(404, {"error": "task_not_found"})
                return
            except IndexError:
                self._send_json(404, {"error": "file_not_found"})
                return
            except RuntimeError:
                self._send_json(409, {"error": "task_cancelled"})
                return

            # Pre-stream re-validation: file must still exist, not be a symlink/reparse point, and match snapshot
            src = tf.source_path
            if is_windows_reparse_or_symlink(src):
                self.mgr.mark_error(tid, "SYMLINK_REJECTED", f"传输前检测到符号链接/重解析点: {src.name}")
                self._send_json(403, {"error": "symlink_rejected"})
                return
            try:
                st = os.lstat(src)
            except FileNotFoundError:
                self.mgr.mark_error(tid, "SOURCE_MISSING", f"传输期间源文件被删除: {src.name}")
                self._send_json(410, {"error": "source_missing"})
                return
            except PermissionError:
                self.mgr.mark_error(tid, "HOST_PERMISSION_DENIED", f"无权读取源文件: {src.name}")
                self._send_json(403, {"error": "permission_denied"})
                return

            if st.st_size != tf.size or st.st_mtime_ns != tf.mtime_ns:
                self.mgr.mark_error(tid, "SOURCE_MODIFIED", f"传输期间源文件已变更: {src.name}")
                self._send_json(409, {"error": "source_modified"})
                return

            self.send_response(200)
            self.send_header("Content-Type", "application/octet-stream")
            self.send_header("Content-Length", str(tf.size))
            self.send_header("X-SV-File-Sha256", tf.sha256)
            self.send_header("Connection", "close")
            self.end_headers()

            hasher = hashlib.sha256()
            sent = 0
            try:
                with src.open("rb") as fh:
                    while True:
                        if task.cancel_event.is_set():
                            return
                        chunk = fh.read(CHUNK_SIZE)
                        if not chunk:
                            break
                        hasher.update(chunk)
                        self.wfile.write(chunk)
                        sent += len(chunk)
                        self.mgr.add_stream_progress(task, tf, len(chunk))
                if sent != tf.size or hasher.hexdigest() != tf.sha256:
                    self.mgr.mark_error(tid, "SOURCE_MODIFIED", f"流式传输过程中源文件被修改: {src.name}")
                    return
                self.mgr.mark_file_stream_done(task, tf)
            except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
                return
            except Exception as exc:
                self.mgr.mark_error(tid, "HOST_STREAM_ERROR", f"读取源文件失败: {exc}")
            return

        self._send_json(404, {"error": "not_found"})

    def do_POST(self) -> None:
        parsed = urllib.parse.urlsplit(self.path)
        path = parsed.path

        if path == "/host-drop":
            if not self._check_host_bearer():
                self.mgr.logger.info("drop rejected 403 invalid bearer token (check for stale listener or token mismatch)")
                self._send_json(403, {"error": "forbidden"})
                return
            data = self._read_json()
            if data is None or not isinstance(data.get("paths"), list):
                self._send_json(400, {"error": "invalid_payload"})
                return
            task = self.mgr.enqueue_drop([str(p) for p in data["paths"]])
            self._send_json(202, {"accepted": True, "task_id": task.task_id})
            return

        m_act = re.fullmatch(r"/api/tasks/([0-9a-f]+)/(complete|error|cancel|retry|progress)", path)
        if m_act:
            tid, act = m_act.group(1), m_act.group(2)
            data = self._read_json() or {}
            if act == "complete":
                ok = self.mgr.mark_completed(
                    tid,
                    [str(x) for x in (data.get("saved_paths") or [])],
                    str(data.get("destination_dir") or ""),
                )
                self._send_json(200 if ok else 404, {"ok": ok})
                return
            if act == "error":
                ok = self.mgr.mark_error(tid, str(data.get("code") or "GUEST_ERROR"), str(data.get("message") or "客体接收失败"))
                self._send_json(200 if ok else 404, {"ok": ok})
                return
            if act == "cancel":
                ok = self.mgr.cancel_task(tid)
                self._send_json(200 if ok else 404, {"ok": ok})
                return
            if act == "retry":
                ok = self.mgr.retry_task(tid)
                self._send_json(200 if ok else 409, {"ok": ok})
                return
            if act == "progress":
                task = self.mgr.get_task(tid)
                if task is None:
                    self._send_json(404, {"ok": False})
                    return
                if data.get("current_file"):
                    task.current_file = str(data["current_file"])
                self._send_json(200, {"ok": True, "cancelled": task.cancel_event.is_set()})
                return

        self._send_json(404, {"error": "not_found"})


class ExclusiveThreadingHTTPServer(ThreadingHTTPServer):
    """Prevents silent Windows SO_REUSEADDR dual-bind port hijacking."""
    allow_reuse_address = False

    def server_bind(self) -> None:
        if os.name == "nt" and hasattr(socket, "SO_EXCLUSIVEADDRUSE"):
            self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        super().server_bind()


def _is_pid_alive(pid: int) -> bool:
    if pid <= 0:
        return True
    if os.name == "nt":
        SYNCHRONIZE = 0x00100000
        PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
        STILL_ACTIVE = 259
        k32 = ctypes.WinDLL("kernel32", use_last_error=True)
        k32.OpenProcess.argtypes = [ctypes.c_uint32, ctypes.c_int, ctypes.c_uint32]
        k32.OpenProcess.restype = ctypes.c_void_p
        k32.GetExitCodeProcess.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_uint32)]
        k32.GetExitCodeProcess.restype = ctypes.c_int
        k32.CloseHandle.argtypes = [ctypes.c_void_p]
        k32.CloseHandle.restype = ctypes.c_int
        h = k32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, False, int(pid))
        if not h:
            return ctypes.get_last_error() == 5
        try:
            code = ctypes.c_uint32(0)
            if k32.GetExitCodeProcess(h, ctypes.byref(code)):
                return code.value == STILL_ACTIVE
            return False
        finally:
            k32.CloseHandle(h)
    try:
        os.kill(pid, 0)
        return True
    except OSError:
        return False


def create_server(
    host: str,
    port: int,
    target_dir: str,
    token: str,
    logger: TransferLogger,
    session_id: str = "",
    parent_pid: int = 0,
) -> ExclusiveThreadingHTTPServer:
    if host != "127.0.0.1":
        raise SystemExit("Refusing non-loopback host for SVTransfer security.")
    httpd = ExclusiveThreadingHTTPServer((host, port), SVTransferHandler)
    httpd.daemon_threads = True
    httpd.sv_mgr = TransferManager(target_dir=target_dir, logger=logger)  # type: ignore[attr-defined]
    httpd.sv_token = token  # type: ignore[attr-defined]
    httpd.sv_session_id = session_id  # type: ignore[attr-defined]
    httpd.sv_parent_pid = parent_pid  # type: ignore[attr-defined]
    return httpd


def main() -> int:
    ap = argparse.ArgumentParser(description="SVMetal v0.8.1 SVTransfer Host Drag-and-Drop Engine")
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=18090)
    ap.add_argument("--target", choices=ALLOWED_TARGETS, default="desktop")
    ap.add_argument("--token-file", type=Path, default=None)
    ap.add_argument("--log", type=Path, default=None)
    ap.add_argument("--stop-file", type=Path, default=None)
    ap.add_argument("--parent-pid", type=int, default=0)
    ap.add_argument("--session-id", default="")
    args = ap.parse_args()

    token = os.environ.get("SV0791_TRANSFER_TOKEN", "").strip()
    if not token and args.token_file and args.token_file.is_file():
        token = args.token_file.read_text(encoding="utf-8").strip()
    if not token:
        token = secrets.token_urlsafe(32)

    logger = TransferLogger(args.log)
    try:
        httpd = create_server(
            args.host,
            args.port,
            args.target,
            token,
            logger,
            session_id=args.session_id,
            parent_pid=args.parent_pid,
        )
    except OSError as exc:
        logger.info(f"FATAL bind failed on {args.host}:{args.port} (exclusive bind): {exc}")
        raise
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
                logger.info(f"parent watcher PID {args.parent_pid} exited; auto-stopping SVTransfer cleanly")
                stop_ev.set()
                httpd.shutdown()
                break
            stop_ev.wait(0.2)

    logger.info(
        f"starting SVTransfer v0.8.1 endpoint=http://{args.host}:{args.port} target={args.target} "
        f"pid={os.getpid()} parent_pid={args.parent_pid} session={args.session_id}"
    )
    wt = threading.Thread(target=_watch_stop, daemon=True)
    wt.start()
    try:
        httpd.serve_forever(poll_interval=0.2)
    finally:
        stop_ev.set()
        # Cancel any in-flight tasks cleanly on shutdown
        for t in list(httpd.sv_mgr._tasks.values()):  # type: ignore[attr-defined]
            t.cancel_event.set()
        httpd.server_close()
        wt.join(timeout=1.5)
        logger.info("SVTransfer host engine stopped cleanly")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
