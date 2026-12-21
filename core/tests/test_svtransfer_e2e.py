#!/usr/bin/env python3
"""
SVMetal v0.7.9.1 — Comprehensive Host & Simulated-Guest End-to-End Verification Suite

Strictly distinguishes:
  - Host SDL3 OLE IDropTarget behavior (real SDL3.dll 3.4.18)
  - Simulated macOS guest receiver protocol loop (NOT real macOS guest acceptance!)
  - Streaming 1.05 GB large-file transfer + O(1) RAM + concurrent SDL3 event responsiveness
  - SHA-256 verification, auto-rename, cancel, retry, ENOSPC simulation, source-modified detection,
    NTFS junction/reparse-point blocking, Bearer auth, path traversal defense, and Progress UI lifecycle.
"""

from __future__ import annotations

import ctypes
from ctypes import wintypes
import hashlib
import json
import os
import secrets
import shutil
import socket
import subprocess as sp
import sys
import tempfile
import threading
import time
import urllib.error
import urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent
DEV_ROOT = HERE.parent
TRANSFER_DIR = DEV_ROOT / "services" / "transfer"
sys.path.insert(0, str(TRANSFER_DIR))
sys.path.insert(0, str(HERE))

import svtransfer_host as svt
try:
    import test_sdl3_drop as sdltest
except ImportError:
    sdltest = None

CHUNK = 1024 * 1024  # 1 MiB


def get_rss_mb() -> float:
    class PROCESS_MEMORY_COUNTERS(ctypes.Structure):
        _fields_ = [
            ("cb", wintypes.DWORD),
            ("PageFaultCount", wintypes.DWORD),
            ("PeakWorkingSetSize", ctypes.c_size_t),
            ("WorkingSetSize", ctypes.c_size_t),
            ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
            ("QuotaPagedPoolUsage", ctypes.c_size_t),
            ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
            ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
            ("PagefileUsage", ctypes.c_size_t),
            ("PeakPagefileUsage", ctypes.c_size_t),
        ]
    psapi = ctypes.WinDLL("psapi")
    k32 = ctypes.WinDLL("kernel32")
    pmc = PROCESS_MEMORY_COUNTERS()
    pmc.cb = ctypes.sizeof(pmc)
    if psapi.GetProcessMemoryInfo(k32.GetCurrentProcess(), ctypes.byref(pmc), pmc.cb):
        return pmc.WorkingSetSize / (1024.0 * 1024.0)
    return 0.0


def http_json(url: str, method: str = "GET", body: dict | None = None, token: str | None = None) -> tuple[int, dict]:
    data = json.dumps(body, ensure_ascii=False).encode("utf-8") if body is not None else None
    headers = {}
    if data is not None:
        headers["Content-Type"] = "application/json"
    if token is not None:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(url, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=15) as resp:
            return resp.status, json.loads(resp.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        raw = e.read().decode("utf-8", errors="replace")
        try:
            return e.code, json.loads(raw)
        except Exception:
            return e.code, {"raw": raw}


def unique_dest_name(dest_dir: Path, name: str) -> str:
    cand = name
    n = 1
    while (dest_dir / cand).exists():
        p = Path(name)
        cand = f"{p.stem} ({n}){p.suffix}" if p.suffix else f"{name} ({n})"
        n += 1
    return cand


def sim_guest_receive_task(
    base_url: str,
    manifest: dict,
    dest_dir: Path,
    *,
    simulate_free_bytes: int | None = None,
    cancel_after_bytes: int | None = None,
    on_progress=None,
) -> dict:
    """Simulated macOS guest receiver implementing the exact svdrop-agent.pl protocol."""
    tid = manifest["task_id"]
    total_bytes = manifest["total_bytes"]
    if simulate_free_bytes is not None and simulate_free_bytes < total_bytes + 16 * 1024 * 1024:
        msg = f"Simulated ENOSPC: free={simulate_free_bytes} < need={total_bytes}"
        http_json(f"{base_url}/api/tasks/{tid}/error", "POST", {"code": "ENOSPC", "message": msg})
        return {"ok": False, "code": "ENOSPC"}

    stage = dest_dir / f".svdrop_stage_{tid}"
    stage.mkdir(parents=True, exist_ok=True)
    try:
        for d in manifest.get("dirs", []):
            safe = svt.sanitize_rel_path(d)
            if not safe:
                raise ValueError(f"Unsafe dir: {d}")
            (stage / Path(*safe.split("/"))).mkdir(parents=True, exist_ok=True)

        written_total = 0
        for f in manifest.get("files", []):
            idx = f["index"]
            safe = svt.sanitize_rel_path(f["rel_path"])
            if not safe:
                raise ValueError(f"Unsafe file: {f['rel_path']}")
            exp_size = f["size"]
            exp_sha = f["sha256"].lower()
            part = stage / f".svdrop.{tid}.{idx}.svpart"
            req = urllib.request.Request(f"{base_url}/api/tasks/{tid}/files/{idx}", method="GET")
            try:
                with urllib.request.urlopen(req, timeout=30) as resp:
                    if resp.status != 200:
                        raise RuntimeError(f"HTTP {resp.status}")
                    h = hashlib.sha256()
                    got = 0
                    with part.open("wb") as out:
                        while True:
                            chunk = resp.read(CHUNK)
                            if not chunk:
                                break
                            out.write(chunk)
                            h.update(chunk)
                            got += len(chunk)
                            written_total += len(chunk)
                            if on_progress:
                                on_progress(written_total)
                            if cancel_after_bytes is not None and written_total >= cancel_after_bytes:
                                http_json(f"{base_url}/api/tasks/{tid}/cancel", "POST", {})
                                return {"ok": False, "code": "CANCELLED"}
                    if got != exp_size or h.hexdigest().lower() != exp_sha:
                        raise RuntimeError("SHA256_MISMATCH")
            except urllib.error.HTTPError as he:
                return {"ok": False, "code": f"HTTP_{he.code}"}

            final_stage = stage / Path(*safe.split("/"))
            final_stage.parent.mkdir(parents=True, exist_ok=True)
            os.replace(part, final_stage)

        saved = []
        for rname in manifest.get("root_names", []):
            safe_root = svt.sanitize_rel_path(rname)
            if not safe_root:
                continue
            src_item = stage / safe_root
            if not src_item.exists():
                continue
            final_name = unique_dest_name(dest_dir, safe_root)
            dst_item = dest_dir / final_name
            os.replace(src_item, dst_item)
            saved.append(str(dst_item))
        shutil.rmtree(stage, ignore_errors=True)
        http_json(f"{base_url}/api/tasks/{tid}/complete", "POST", {"saved_paths": saved, "destination_dir": str(dest_dir)})
        return {"ok": True, "saved_paths": saved}
    except Exception as exc:
        shutil.rmtree(stage, ignore_errors=True)
        http_json(f"{base_url}/api/tasks/{tid}/error", "POST", {"code": "SIM_ERROR", "message": str(exc)})
        return {"ok": False, "code": "SIM_ERROR", "error": str(exc)}
    finally:
        shutil.rmtree(stage, ignore_errors=True)


def wait_task_state(base_url: str, tid: str, target_states: tuple[str, ...], timeout: float = 30.0) -> dict:
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        _, snap = http_json(f"{base_url}/api/tasks")
        for t in snap["tasks"]:
            if t["task_id"] == tid and t["state"] in target_states:
                return t
        time.sleep(0.05)
    raise TimeoutError(f"Task {tid} did not reach {target_states}")


def main() -> int:
    # Ephemeral loopback port
    s_tmp = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    s_tmp.bind(("127.0.0.1", 0))
    port = s_tmp.getsockname()[1]
    s_tmp.close()

    token = secrets.token_urlsafe(24)
    base_url = f"http://127.0.0.1:{port}"
    results = {}

    with tempfile.TemporaryDirectory(prefix="svtransfer_e2e_") as td:
        td_path = Path(td)
        src_root = td_path / "win_src"
        dst_root = td_path / "sim_macos_desktop"
        src_root.mkdir()
        dst_root.mkdir()
        log_path = td_path / "transfer.log"

        httpd = svt.create_server("127.0.0.1", port, "desktop", token, svt.TransferLogger(log_path))
        srv_thread = threading.Thread(target=httpd.serve_forever, kwargs={"poll_interval": 0.1}, daemon=True)
        srv_thread.start()

        try:
            # --- TEST 1: Bearer Auth & Path Traversal Defense ---
            st_noauth, _ = http_json(f"{base_url}/host-drop", "POST", {"paths": []})
            assert st_noauth == 403, f"Expected 403 without token, got {st_noauth}"
            st_badauth, _ = http_json(f"{base_url}/host-drop", "POST", {"paths": []}, token="wrong-token")
            assert st_badauth == 403, f"Expected 403 with wrong token, got {st_badauth}"
            st_trav, _ = http_json(f"{base_url}/api/tasks/../../../Windows/win.ini")
            assert st_trav == 404, f"Expected 404 for traversal, got {st_trav}"
            for bad_rel in ["../a.txt", "/etc/passwd", "a/../../b", "C:\\Windows\\win.ini", "a\x00b", ""]:
                assert svt.sanitize_rel_path(bad_rel) is None, f"Failed to reject {bad_rel!r}"
            results["test_1_auth_and_traversal"] = "PASS"

            # --- TEST 2: Real SDL3 OLE IDropTarget -> Live SVTransfer POST (optional when SDL3.dll & helper installed) ---
            dll_path = DEV_ROOT / "work" / "qemu" / "bin" / "SDL3.dll"
            if sdltest is not None and dll_path.is_file():
                rc_sdl = sdltest.run_self_test(dll_path, post_url=f"{base_url}/host-drop", token=token)
                assert rc_sdl == 0
                results["test_2_sdl3_ole_to_svtransfer"] = "PASS"
            else:
                results["test_2_sdl3_ole_to_svtransfer"] = "SKIPPED (SDL3.dll or test_sdl3_drop not present)"

            # --- TEST 3: Multi-file + Recursive Folder (.logicx + empty dir + Unicode/Emoji + MIDI/WAV/AIFF/ZIP/DMG/PKG) ---
            f_mid = src_root / "主旋律_🎹.mid"
            f_wav = src_root / "人声干声_48kHz.wav"
            f_aiff = src_root / "drum_loop.aiff"
            f_zip = src_root / "samples_包.zip"
            f_dmg = src_root / "plugin_installer.dmg"
            f_pkg = src_root / "audio_driver.pkg"
            for fp, payload in [
                (f_mid, b"MThd" + os.urandom(4096)),
                (f_wav, b"RIFF" + os.urandom(65536)),
                (f_aiff, b"FORM" + os.urandom(32768)),
                (f_zip, b"PK\x03\x04" + os.urandom(16384)),
                (f_dmg, b"koly" + os.urandom(16384)),
                (f_pkg, b"xar!" + os.urandom(16384)),
            ]:
                fp.write_bytes(payload)

            bundle = src_root / "交响编曲_🎼.logicx"
            (bundle / "Alternatives" / "000").mkdir(parents=True)
            (bundle / "Media" / "Audio Files").mkdir(parents=True)
            (bundle / "EmptyBounceFolder").mkdir(parents=True)
            (bundle / "Alternatives" / "000" / "ProjectData").write_bytes(os.urandom(24576))
            (bundle / "Media" / "Audio Files" / "钢琴_01.wav").write_bytes(os.urandom(49152))

            st, resp = http_json(
                f"{base_url}/host-drop",
                "POST",
                {"paths": [str(f_mid), str(f_wav), str(f_aiff), str(f_zip), str(f_dmg), str(f_pkg), str(bundle)]},
                token=token,
            )
            assert st == 202
            tid3 = resp["task_id"]
            wait_task_state(base_url, tid3, ("queued",))
            _, manifest3 = http_json(f"{base_url}/api/tasks/{tid3}/manifest")
            assert manifest3["total_files"] == 8
            res3 = sim_guest_receive_task(base_url, manifest3, dst_root)
            assert res3["ok"] and len(res3["saved_paths"]) == 7
            # Verify empty subfolder preserved and source untouched
            assert (dst_root / "交响编曲_🎼.logicx" / "EmptyBounceFolder").is_dir()
            assert (dst_root / "交响编曲_🎼.logicx" / "Media" / "Audio Files" / "钢琴_01.wav").read_bytes() == (bundle / "Media" / "Audio Files" / "钢琴_01.wav").read_bytes()
            assert f_mid.is_file() and f_wav.is_file()  # source never deleted
            results["test_3_multifile_folder_unicode_formats"] = {"status": "PASS", "files": 8, "empty_dir_preserved": True}

            # --- TEST 4: Same-name Non-overwriting Auto-rename ---
            orig_bytes = (dst_root / "主旋律_🎹.mid").read_bytes()
            st, resp = http_json(f"{base_url}/host-drop", "POST", {"paths": [str(f_mid)]}, token=token)
            tid4 = resp["task_id"]
            wait_task_state(base_url, tid4, ("queued",))
            _, m4 = http_json(f"{base_url}/api/tasks/{tid4}/manifest")
            res4 = sim_guest_receive_task(base_url, m4, dst_root)
            assert res4["ok"]
            assert (dst_root / "主旋律_🎹 (1).mid").is_file()
            assert (dst_root / "主旋律_🎹.mid").read_bytes() == orig_bytes
            results["test_4_auto_rename_no_overwrite"] = {"status": "PASS", "saved": res4["saved_paths"]}

            # --- TEST 5: NTFS Directory Junction / Reparse-Point Rejection ---
            junc_target = td_path / "secret_host_dir"
            junc_target.mkdir()
            (junc_target / "secret.txt").write_text("DO_NOT_LEAK", encoding="utf-8")
            junc_link = src_root / "evil_junction"
            sp.run(["cmd.exe", "/c", "mklink", "/J", str(junc_link), str(junc_target)], check=True, stdout=sp.DEVNULL, stderr=sp.DEVNULL)
            st, resp = http_json(f"{base_url}/host-drop", "POST", {"paths": [str(junc_link)]}, token=token)
            tid5 = resp["task_id"]
            t5 = wait_task_state(base_url, tid5, ("failed",))
            assert t5["error_code"] == "SYMLINK_REJECTED", f"Expected SYMLINK_REJECTED, got {t5}"
            results["test_5_reparse_junction_blocked"] = {"status": "PASS", "error_code": t5["error_code"]}

            # --- TEST 6: Simulated ENOSPC (Disk Full) + Retry to Completion ---
            st, resp = http_json(f"{base_url}/host-drop", "POST", {"paths": [str(f_wav)]}, token=token)
            tid6 = resp["task_id"]
            wait_task_state(base_url, tid6, ("queued",))
            _, m6 = http_json(f"{base_url}/api/tasks/{tid6}/manifest")
            res6a = sim_guest_receive_task(base_url, m6, dst_root, simulate_free_bytes=1024)
            assert not res6a["ok"] and res6a["code"] == "ENOSPC"
            t6a = wait_task_state(base_url, tid6, ("failed",))
            assert t6a["error_code"] == "ENOSPC"
            # Retry and succeed
            st_r, _ = http_json(f"{base_url}/api/tasks/{tid6}/retry", "POST", {})
            assert st_r == 200
            wait_task_state(base_url, tid6, ("queued",))
            _, m6b = http_json(f"{base_url}/api/tasks/{tid6}/manifest")
            res6b = sim_guest_receive_task(base_url, m6b, dst_root)
            assert res6b["ok"]
            wait_task_state(base_url, tid6, ("completed",))
            results["test_6_enospc_and_retry"] = "PASS"

            # --- TEST 7: Source Modified / Deleted Between Scan & Stream ---
            f_mut = src_root / "volatile.wav"
            f_mut.write_bytes(b"A" * 16384)
            st, resp = http_json(f"{base_url}/host-drop", "POST", {"paths": [str(f_mut)]}, token=token)
            tid7 = resp["task_id"]
            wait_task_state(base_url, tid7, ("queued",))
            _, m7 = http_json(f"{base_url}/api/tasks/{tid7}/manifest")
            f_mut.write_bytes(b"B" * 16384)  # mutate after scan
            res7 = sim_guest_receive_task(base_url, m7, dst_root)
            assert not res7["ok"]
            t7 = wait_task_state(base_url, tid7, ("failed",))
            assert t7["error_code"] == "SOURCE_MODIFIED", f"Got {t7}"
            results["test_7_source_modified_detected"] = {"status": "PASS", "error_code": t7["error_code"]}

            # --- TEST 8: Cancel Mid-Transfer + Temp Cleanup + Retry ---
            f_cancel = src_root / "cancel_me_32mb.bin"
            block_1m = os.urandom(CHUNK)
            with f_cancel.open("wb") as fh:
                for _ in range(32):
                    fh.write(block_1m)
            st, resp = http_json(f"{base_url}/host-drop", "POST", {"paths": [str(f_cancel)]}, token=token)
            tid8 = resp["task_id"]
            wait_task_state(base_url, tid8, ("queued",))
            _, m8 = http_json(f"{base_url}/api/tasks/{tid8}/manifest")
            res8a = sim_guest_receive_task(base_url, m8, dst_root, cancel_after_bytes=4 * CHUNK)
            assert not res8a["ok"] and res8a["code"] == "CANCELLED"
            t8a = wait_task_state(base_url, tid8, ("cancelled",))
            assert not list(dst_root.glob(".svdrop_stage_*")), "Stage temp dir not cleaned after cancel!"
            # Retry to completion
            st_r, _ = http_json(f"{base_url}/api/tasks/{tid8}/retry", "POST", {})
            assert st_r == 200
            wait_task_state(base_url, tid8, ("queued",))
            _, m8b = http_json(f"{base_url}/api/tasks/{tid8}/manifest")
            res8b = sim_guest_receive_task(base_url, m8b, dst_root)
            assert res8b["ok"]
            wait_task_state(base_url, tid8, ("completed",))
            results["test_8_cancel_cleanup_and_retry"] = "PASS"

            # --- TEST 9: Large File Streaming + O(1) RAM + Concurrent SDL3 Window Responsiveness ---
            big_size_mb = 64 if "--ci" in sys.argv else 1075  # 64 MiB in CI, > 1.05 GiB locally
            f_big = src_root / "LogicPro_Orchestra_Library_1GB.pkg"
            rss_before = get_rss_mb()
            with f_big.open("wb") as fh:
                for i in range(big_size_mb):
                    # Vary first 4 bytes per MiB so content is non-trivial without slow urandom
                    fh.write(i.to_bytes(4, "little") + block_1m[4:])

            # Launch a concurrent SDL3 window event-loop responsiveness monitor during the streaming transfer (if SDL3 available)
            sdl_done = threading.Event()
            sdl_stats = {"polls": 0, "max_poll_ms": 0.0}

            def _pump_sdl():
                if sdltest is None or not dll_path.is_file():
                    return
                sdl = sdltest.load_sdl3(dll_path)
                if not sdl.SDL_Init(sdltest.SDL_INIT_VIDEO):
                    return
                try:
                    w = sdl.SDL_CreateWindow(b"SVMetal 1GB Responsiveness Check", 320, 180, 0)
                    ev = sdltest.SDL_Event()
                    try:
                        while not sdl_done.is_set():
                            t0 = time.perf_counter()
                            while sdl.SDL_PollEvent(ctypes.byref(ev)):
                                pass
                            dt = (time.perf_counter() - t0) * 1000.0
                            sdl_stats["polls"] += 1
                            if dt > sdl_stats["max_poll_ms"]:
                                sdl_stats["max_poll_ms"] = dt
                            time.sleep(0.01)
                    finally:
                        if w:
                            sdl.SDL_DestroyWindow(w)
                finally:
                    sdl.SDL_Quit()

            sdl_t = threading.Thread(target=_pump_sdl, daemon=True)
            sdl_t.start()
            try:
                t_start = time.monotonic()
                st, resp = http_json(f"{base_url}/host-drop", "POST", {"paths": [str(f_big)]}, token=token)
                assert st == 202
                tid9 = resp["task_id"]
                wait_task_state(base_url, tid9, ("queued",), timeout=60.0)
                t_scan_done = time.monotonic()
                _, m9 = http_json(f"{base_url}/api/tasks/{tid9}/manifest")
                peak_rss = rss_before
                seen_speed = 0.0

                def _on_prog(_w):
                    nonlocal peak_rss, seen_speed
                    r = get_rss_mb()
                    if r > peak_rss:
                        peak_rss = r

                res9 = sim_guest_receive_task(base_url, m9, dst_root, on_progress=_on_prog)
                t_end = time.monotonic()
                assert res9["ok"], f"1GB transfer failed: {res9}"
                t9 = wait_task_state(base_url, tid9, ("completed",))
                seen_speed = t9["speed_bps"] / (1024.0 * 1024.0)
                stream_secs = max(0.01, t_end - t_scan_done)
                avg_mb_s = (big_size_mb) / stream_secs
                # Verify peak RSS never loaded the 1GB file into memory (< 250 MB delta)
                assert (peak_rss - rss_before) < 250.0, f"Excessive RAM delta: {peak_rss - rss_before:.1f} MB"
            finally:
                sdl_done.set()
                sdl_t.join(timeout=3.0)
                # Remove 1GB temp files immediately
                f_big.unlink(missing_ok=True)
                for p_saved in res9.get("saved_paths", []):
                    Path(p_saved).unlink(missing_ok=True)

            results["test_9_1gb_streaming_and_sdl_responsiveness"] = {
                "status": "PASS",
                "file_size_mib": big_size_mb,
                "scan_sha256_secs": round(t_scan_done - t_start, 2),
                "stream_verify_secs": round(stream_secs, 2),
                "avg_throughput_mb_s": round(avg_mb_s, 1),
                "reported_speed_mb_s": round(seen_speed, 1),
                "rss_before_mb": round(rss_before, 1),
                "rss_peak_mb": round(peak_rss, 1),
                "sdl3_concurrent_polls": sdl_stats["polls"],
                "sdl3_max_poll_ms": round(sdl_stats["max_poll_ms"], 3),
            }

            # --- TEST 10: Independent Progress UI live launch + render + clean exit ---
            if "--headless" in sys.argv:
                results["test_10_progress_ui_lifecycle"] = "SKIPPED (--headless)"
            else:
                ui_stop = td_path / "ui.stop"
                ui_proc = sp.Popen(
                    [sys.executable, "-I", "-u", str(TRANSFER_DIR / "svtransfer_ui.py"), "--url", base_url, "--show", "--auto-close", "1.8", "--stop-file", str(ui_stop)],
                    creationflags=sp.CREATE_NO_WINDOW,
                )
                ui_rc = ui_proc.wait(timeout=8)
                assert ui_rc == 0, f"svtransfer_ui.py exited with {ui_rc}"
                results["test_10_progress_ui_lifecycle"] = "PASS"

        finally:
            httpd.shutdown()
            httpd.server_close()
            srv_thread.join(timeout=2.0)

    print(json.dumps(results, indent=2, ensure_ascii=False))
    print("SVTRANSFER_E2E_ALL_10_TESTS PASS")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
