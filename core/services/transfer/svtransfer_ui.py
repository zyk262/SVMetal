#!/usr/bin/env python3
"""
SVMetal v0.7.9.1 — Independent Host Drag-and-Drop Transfer Progress Window

Runs as a separate lightweight Python/Tkinter Win32 process polling http://127.0.0.1:<port>/api/tasks.
Never blocks Reims GPU rendering, SDL3 event loop, or QEMU audio threads.

Displays:
  - Receiving notification & target folder (macOS Desktop / Downloads / Dedicated)
  - File name, file count, total size, transferred size, percentage bar
  - Live transfer speed (MB/s) & ETA
  - Cancel button (during transfer) & Retry button (on failure / cancel)
  - Completion banner with actual saved macOS path(s)
"""

from __future__ import annotations

import argparse
import ctypes
import json
import os
import sys
import threading
import time
import tkinter as tk
from tkinter import ttk
import urllib.request
from pathlib import Path

TARGET_LABELS = {
    "desktop": "macOS 桌面 (~/Desktop)",
    "downloads": "macOS 下载目录 (~/Downloads)",
    "dedicated": "macOS 专用目录 (~/SVMetal-Drops)",
}


def fmt_bytes(n: float) -> str:
    units = ["B", "KB", "MB", "GB", "TB"]
    v = float(max(0.0, n))
    for u in units:
        if v < 1024.0 or u == units[-1]:
            return f"{v:.1f} {u}" if u != "B" else f"{int(v)} B"
        v /= 1024.0
    return f"{v:.1f} TB"


def fmt_eta(secs: float | None) -> str:
    if secs is None or secs < 0:
        return "--:--"
    s = int(round(secs))
    m, s = divmod(s, 60)
    h, m = divmod(m, 60)
    return f"{h:02d}:{m:02d}:{s:02d}" if h else f"{m:02d}:{s:02d}"


def api_request(url: str, method: str = "GET", body: dict | None = None, timeout: float = 2.0) -> dict | None:
    try:
        data = json.dumps(body).encode("utf-8") if body is not None else None
        headers = {"Content-Type": "application/json"} if data is not None else {}
        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            return json.loads(resp.read().decode("utf-8"))
    except Exception:
        return None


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


class SVTransferWindow:
    def __init__(self, base_url: str, stop_file: Path | None, start_hidden: bool = True, auto_close_secs: float | None = None, parent_pid: int = 0) -> None:
        self.base_url = base_url.rstrip("/")
        self.stop_file = stop_file
        self.auto_close_secs = auto_close_secs
        self.parent_pid = parent_pid
        self._seen_task_ids: set[str] = set()
        self._current_task_id: str | None = None
        self._started_at = time.monotonic()

        if sys.platform == "win32":
            try:
                ctypes.windll.shcore.SetProcessDpiAwareness(1)
            except Exception:
                pass

        self.root = tk.Tk()
        self.root.title("SVMetal 文件传输 — Windows → macOS")
        self.root.geometry("500x285")
        self.root.resizable(False, False)
        self.root.protocol("WM_DELETE_WINDOW", self._hide_window)

        style = ttk.Style(self.root)
        try:
            style.theme_use("vista")
        except Exception:
            pass

        pad = ttk.Frame(self.root, padding=14)
        pad.pack(fill="both", expand=True)

        self.lbl_header = ttk.Label(pad, text="等待从 Windows 拖放文件到 macOS 窗口...", font=("Microsoft YaHei UI", 10, "bold"))
        self.lbl_header.pack(anchor="w")

        self.lbl_target = ttk.Label(pad, text="目标位置：macOS 桌面 (~/Desktop)", foreground="#555555")
        self.lbl_target.pack(anchor="w", pady=(2, 8))

        self.lbl_file = ttk.Label(pad, text="当前文件：-", wraplength=468)
        self.lbl_file.pack(anchor="w")

        self.lbl_counts = ttk.Label(pad, text="文件数：0 / 0    大小：0 B / 0 B")
        self.lbl_counts.pack(anchor="w", pady=(2, 6))

        self.progress = ttk.Progressbar(pad, orient="horizontal", length=468, mode="determinate", maximum=100.0)
        self.progress.pack(fill="x")

        self.lbl_stats = ttk.Label(pad, text="进度：0.0%    速度：0.0 MB/s    预计剩余：--:--")
        self.lbl_stats.pack(anchor="w", pady=(6, 4))

        self.lbl_result = ttk.Label(pad, text="", wraplength=468, foreground="#0b6623")
        self.lbl_result.pack(anchor="w", pady=(2, 10))

        btns = ttk.Frame(pad)
        btns.pack(fill="x", side="bottom")
        self.btn_cancel = ttk.Button(btns, text="取消传输", command=self._on_cancel, state="disabled")
        self.btn_cancel.pack(side="left")
        self.btn_retry = ttk.Button(btns, text="重试", command=self._on_retry, state="disabled")
        self.btn_retry.pack(side="left", padx=(8, 0))
        self.btn_hide = ttk.Button(btns, text="隐藏窗口", command=self._hide_window)
        self.btn_hide.pack(side="right")

        if start_hidden:
            self.root.withdraw()

    def _hide_window(self) -> None:
        self.root.withdraw()

    def _show_window(self) -> None:
        self.root.deiconify()
        self.root.lift()

    def _on_cancel(self) -> None:
        tid = self._current_task_id
        if tid:
            threading.Thread(
                target=api_request,
                args=(f"{self.base_url}/api/tasks/{tid}/cancel", "POST", {}),
                daemon=True,
            ).start()

    def _on_retry(self) -> None:
        tid = self._current_task_id
        if tid:
            threading.Thread(
                target=api_request,
                args=(f"{self.base_url}/api/tasks/{tid}/retry", "POST", {}),
                daemon=True,
            ).start()

    def _render_task(self, task: dict, target_dir: str) -> None:
        tid = task["task_id"]
        self._current_task_id = tid
        if tid not in self._seen_task_ids:
            self._seen_task_ids.add(tid)
            self._show_window()

        st = task["state"]
        banner = {
            "scanning": "正在准备接收拖放文件（校验源文件 SHA-256）...",
            "queued": "已接收拖放请求，等待 macOS 代理开始拉取...",
            "transferring": "正在流式传输文件至 macOS...",
            "completed": "传输完成（SHA-256 校验通过）",
            "failed": f"传输失败（{task.get('error_code', 'ERROR')}）",
            "cancelled": "传输已取消",
        }.get(st, st)
        self.lbl_header.config(text=banner)
        self.lbl_target.config(text="目标位置：" + TARGET_LABELS.get(task.get("target_dir", target_dir), target_dir))

        cur = task.get("current_file") or (", ".join(task.get("root_names") or []) or "-")
        if len(cur) > 64:
            cur = "..." + cur[-61:]
        self.lbl_file.config(text=f"当前文件：{cur}")

        self.lbl_counts.config(
            text=f"文件数：{task.get('files_completed', 0)} / {task.get('total_files', 0)}    "
                 f"大小：{fmt_bytes(task.get('bytes_transferred', 0))} / {fmt_bytes(task.get('total_bytes', 0))}"
        )
        pct = float(task.get("percent", 0.0))
        self.progress["value"] = pct
        speed_mb = float(task.get("speed_bps", 0.0)) / (1024.0 * 1024.0)
        self.lbl_stats.config(text=f"进度：{pct:.1f}%    速度：{speed_mb:.2f} MB/s    预计剩余：{fmt_eta(task.get('eta_seconds'))}")

        if st == "completed":
            saved = task.get("saved_paths") or []
            dest = task.get("destination_dir") or TARGET_LABELS.get(target_dir, target_dir)
            sample = saved[0] if saved else dest
            extra = f" 等 {len(saved)} 项" if len(saved) > 1 else ""
            self.lbl_result.config(text=f"已保存至：{sample}{extra}", foreground="#0b6623")
            self.btn_cancel.config(state="disabled")
            self.btn_retry.config(state="disabled")
        elif st == "failed":
            self.lbl_result.config(text=f"原因：{task.get('error_message', '未知错误')}", foreground="#b00020")
            self.btn_cancel.config(state="disabled")
            self.btn_retry.config(state="normal")
        elif st == "cancelled":
            self.lbl_result.config(text="已清理未完成临时文件，可点击「重试」重新传输。", foreground="#8a5a00")
            self.btn_cancel.config(state="disabled")
            self.btn_retry.config(state="normal")
        else:
            self.lbl_result.config(text="", foreground="#0b6623")
            self.btn_cancel.config(state="normal")
            self.btn_retry.config(state="disabled")

    def _tick(self) -> None:
        if self.stop_file is not None and self.stop_file.exists():
            self.root.quit()
            return
        if self.parent_pid > 0 and not _is_pid_alive(self.parent_pid):
            self.root.quit()
            return
        if self.auto_close_secs is not None and (time.monotonic() - self._started_at) >= self.auto_close_secs:
            self.root.quit()
            return

        snap = api_request(f"{self.base_url}/api/tasks", timeout=0.6)
        if snap and isinstance(snap.get("tasks"), list) and snap["tasks"]:
            self._render_task(snap["tasks"][0], snap.get("target_dir", "desktop"))
        self.root.after(200, self._tick)

    def run(self) -> int:
        self.root.after(150, self._tick)
        self.root.mainloop()
        try:
            self.root.destroy()
        except Exception:
            pass
        return 0


def main() -> int:
    ap = argparse.ArgumentParser(description="SVMetal v0.7.9.1 Transfer Progress UI")
    ap.add_argument("--url", default="http://127.0.0.1:18090")
    ap.add_argument("--stop-file", type=Path, default=None)
    ap.add_argument("--parent-pid", type=int, default=0)
    ap.add_argument("--show", action="store_true", help="Show window immediately on launch")
    ap.add_argument("--auto-close", type=float, default=None, help="Auto close after N seconds (for self-test)")
    args = ap.parse_args()
    win = SVTransferWindow(args.url, args.stop_file, start_hidden=not args.show, auto_close_secs=args.auto_close, parent_pid=args.parent_pid)
    return win.run()


if __name__ == "__main__":
    raise SystemExit(main())
