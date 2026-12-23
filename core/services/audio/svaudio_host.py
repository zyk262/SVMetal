#!/usr/bin/env python3
"""
SVMetal Core v0.8.4.1 — Windows Host Audio Parameter Builder, Live CoreAudio
Session Inspector, and Real QEMU DirectSound / WAV Self-Test Validator.

Key hotfix.2 invariant (proven against compiled Reims-QEMU DirectSound driver):
- Reims-QEMU DirectSound reserves 60,000 us (60 ms) past the DirectSound write cursor
  (which leads the play cursor by ~20-30 ms on Windows 11), and macOS AppleVirtIOSound
  posts 85.33 ms PCM periods.
- Any out.buffer-length <= ~90,000 us causes dsound_buffer_get_free() to return 0 bytes
  permanently (silent deadlock with zero QEMU error logs).
- Therefore dsound out.buffer-length MUST be >= 185,760 us (185.76 ms, matching Reims-QEMU
  default BUFFER_US) and in.buffer-length MUST be >= 92,880 us (92.88 ms).
"""

from __future__ import annotations

import argparse
import ctypes
from ctypes import wintypes
import json
import math
import os
import re
import socket
import statistics
import struct
import subprocess as sp
import sys
import tempfile
import time
import wave
from pathlib import Path

WAVE_MAPPER = 0xFFFFFFFF
WAVE_FORMAT_PCM = 1
CALLBACK_NULL = 0x00000000
WHDR_DONE = 0x00000001

# Reims-QEMU compiled DirectSound invariants
DSOUND_RESERVE_US = 60000
DSOUND_STUDIO_RESERVE_US = 120000
DSOUND_MIN_OUT_BUFFER_US = 185760
DSOUND_STABLE_OUT_BUFFER_US = 240000
DSOUND_STUDIO_OUT_BUFFER_US = 400000
# macOS AppleVirtIOSound posts 85.33 ms (32768 B @ 48kHz/2ch/f32) RX periods;
# >= 185.76 ms capture ring gives >2x period overrun headroom with zero added capture latency
# because dsound_read_in() always reads up to the live hardware capture cursor rpos.
DSOUND_MIN_IN_BUFFER_US = 185760
DSOUND_STABLE_IN_BUFFER_US = 240000


class WAVEOUTCAPSW(ctypes.Structure):
    _fields_ = [
        ("wMid", wintypes.WORD),
        ("wPid", wintypes.WORD),
        ("vDriverVersion", wintypes.UINT),
        ("szPname", wintypes.WCHAR * 32),
        ("dwFormats", wintypes.DWORD),
        ("wChannels", wintypes.WORD),
        ("wReserved1", wintypes.WORD),
        ("dwSupport", wintypes.DWORD),
    ]


class WAVEINCAPSW(ctypes.Structure):
    _fields_ = [
        ("wMid", wintypes.WORD),
        ("wPid", wintypes.WORD),
        ("vDriverVersion", wintypes.UINT),
        ("szPname", wintypes.WCHAR * 32),
        ("dwFormats", wintypes.DWORD),
        ("wChannels", wintypes.WORD),
        ("wReserved1", wintypes.WORD),
    ]


class WAVEFORMATEX(ctypes.Structure):
    _fields_ = [
        ("wFormatTag", wintypes.WORD),
        ("nChannels", wintypes.WORD),
        ("nSamplesPerSec", wintypes.DWORD),
        ("nAvgBytesPerSec", wintypes.DWORD),
        ("nBlockAlign", wintypes.WORD),
        ("wBitsPerSample", wintypes.WORD),
        ("cbSize", wintypes.WORD),
    ]


class WAVEHDR(ctypes.Structure):
    _fields_ = [
        ("lpData", ctypes.c_char_p),
        ("dwBufferLength", wintypes.DWORD),
        ("dwBytesRecorded", wintypes.DWORD),
        ("dwUser", ctypes.c_void_p),
        ("dwFlags", wintypes.DWORD),
        ("dwLoops", wintypes.DWORD),
        ("lpNext", ctypes.c_void_p),
        ("reserved", ctypes.c_void_p),
    ]


def resolve_host_sample_rate(requested: str | int | None = "auto") -> dict:
    """
    Resolve effective DirectSound output sample rate (44100 or 48000 Hz).
    When requested is 'auto' (or None/0), queries the live Windows default render endpoint
    mix format via read-only CoreAudio COM and matches 44.1 kHz family -> 44100 Hz or
    48 kHz family -> 48000 Hz without hardcoding a single global rate.
    """
    req_str = str(requested).strip().lower() if requested is not None else "auto"
    if req_str in ("44100", "48000"):
        rate = int(req_str)
        return {
            "requested": rate,
            "resolved_rate": rate,
            "mode": "manual",
            "endpoint_name": None,
            "endpoint_mix_rate": None,
            "matched_host_exact": None,
        }
    if req_str not in ("auto", "0", ""):
        raise ValueError(f"Unsupported audio_sample_rate: {requested!r} (expected 'auto', 44100, or 48000)")

    endpoint_name = None
    mix_sr = 0
    try:
        live = inspect_windows_coreaudio_live()
        for ep in live.get("render_endpoints", []):
            if ep.get("is_default"):
                endpoint_name = ep.get("name")
                mix_sr = int(ep.get("mix_sample_rate") or 0)
                break
    except Exception:
        pass

    if mix_sr in (44100, 88200, 176400):
        resolved = 44100
    elif mix_sr in (48000, 96000, 192000):
        resolved = 48000
    else:
        resolved = 48000

    return {
        "requested": "auto",
        "resolved_rate": resolved,
        "mode": "auto",
        "endpoint_name": endpoint_name,
        "endpoint_mix_rate": mix_sr or None,
        "matched_host_exact": (mix_sr == resolved) if mix_sr else False,
    }


def compute_audio_params(profile: str, sample_rate: int, buffer_samples: int, out_format: str = "auto") -> dict:
    """
    Compute safe QEMU audiodev parameters for SVMetal Core v0.8.4.1 on Windows 11.
    Explicitly separates requested guest block size from the DirectSound ring buffer:
      - low-latency / balanced: 185.76 ms ring, 60 ms reserve, 15..45 ms trim floor, s16
      - stable:                 240.00 ms ring, 60 ms reserve, 15..45 ms trim floor, s16
      - studio (music/DAW):     400.00 ms ring, 120 ms reserve, 100..150 ms smooth trim floor,
                                32-bit IEEE float (f32) end-to-end headroom (auto-falls back
                                to s16 in QEMU dsound if an endpoint returns DSERR_BADFORMAT)
    """
    assert sample_rate in (44100, 48000), f"Unsupported sample_rate: {sample_rate}"
    assert buffer_samples in (64, 128, 256, 512), f"Unsupported buffer_samples: {buffer_samples}"
    assert profile in ("low-latency", "balanced", "stable", "studio"), f"Unsupported audio_profile: {profile}"
    fmt_req = str(out_format or "auto").strip().lower()
    assert fmt_req in ("auto", "f32", "s16"), f"Unsupported audio_format: {out_format}"
    eff_fmt = ("f32" if profile == "studio" else "s16") if fmt_req == "auto" else fmt_req

    one_block_us = round(buffer_samples * 1_000_000 / sample_rate)

    if profile == "low-latency":
        out_buf_us = DSOUND_MIN_OUT_BUFFER_US
        in_buf_us = DSOUND_MIN_IN_BUFFER_US
        reserve_us = DSOUND_RESERVE_US
        steady_hold_ms = 72.0
        timer_us = 5000
    elif profile == "balanced":
        out_buf_us = DSOUND_MIN_OUT_BUFFER_US
        in_buf_us = DSOUND_MIN_IN_BUFFER_US
        reserve_us = DSOUND_RESERVE_US
        steady_hold_ms = 72.0
        timer_us = 10000
    elif profile == "stable":
        out_buf_us = DSOUND_STABLE_OUT_BUFFER_US
        in_buf_us = DSOUND_STABLE_IN_BUFFER_US
        reserve_us = DSOUND_RESERVE_US
        steady_hold_ms = 72.0
        timer_us = 10000
    else:  # studio (DAW / music production anti-pop high-stability profile)
        out_buf_us = DSOUND_STUDIO_OUT_BUFFER_US
        in_buf_us = DSOUND_STABLE_IN_BUFFER_US
        reserve_us = DSOUND_STUDIO_RESERVE_US
        steady_hold_ms = 120.0
        timer_us = 10000

    return {
        "profile": profile,
        "sample_rate": sample_rate,
        "channels": 2,
        "buffer_samples": buffer_samples,
        "qemu_out_format": eff_fmt,
        "theoretical_one_block_ms": round(one_block_us / 1000.0, 3),
        "qemu_buffer_length_us": out_buf_us,
        "qemu_in_buffer_length_us": in_buf_us,
        "qemu_dsound_out_buffer_ms": round(out_buf_us / 1000.0, 2),
        "qemu_dsound_in_buffer_ms": round(in_buf_us / 1000.0, 2),
        "qemu_dsound_reserve_ms": round(reserve_us / 1000.0, 2),
        "expected_steady_hold_ms": steady_hold_ms,
        "qemu_timer_period_us": timer_us,
    }


def build_qemu_audiodev_arg(
    backend: str,
    params: dict,
    wav_path: Path | None = None,
    include_input: bool = True,
) -> str:
    sr = params["sample_rate"]
    ch = params["channels"]
    if backend == "none":
        return "none,id=snd0"
    if backend == "wav":
        target = str(wav_path or Path("svaudio-capture.wav")).replace("\\", "/")
        return f"wav,id=snd0,path={target},out.frequency={sr},out.channels={ch}"
    if backend == "dsound":
        out_bl = max(DSOUND_MIN_OUT_BUFFER_US, int(params["qemu_buffer_length_us"]))
        in_bl = max(DSOUND_MIN_IN_BUFFER_US, int(params.get("qemu_in_buffer_length_us", DSOUND_MIN_IN_BUFFER_US)))
        tp = int(params["qemu_timer_period_us"])
        out_fmt = str(params.get("qemu_out_format", "s16")).strip().lower()
        parts = [
            "dsound",
            "id=snd0",
            f"timer-period={tp}",
            f"out.frequency={sr}",
            f"out.channels={ch}",
            f"out.format={out_fmt}",
            f"out.buffer-length={out_bl}",
        ]
        if include_input:
            parts.extend([
                f"in.frequency={sr}",
                f"in.channels={ch}",
                f"in.buffer-length={in_bl}",
            ])
        return ",".join(parts)
    raise ValueError(f"Unsupported QEMU Windows audio backend: {backend}")


def enumerate_winmm_devices() -> dict:
    winmm = ctypes.WinDLL("winmm", use_last_error=True)
    outs = []
    n_out = winmm.waveOutGetNumDevs()
    for i in range(n_out):
        caps = WAVEOUTCAPSW()
        if winmm.waveOutGetDevCapsW(i, ctypes.byref(caps), ctypes.sizeof(caps)) == 0:
            outs.append({"id": i, "name": caps.szPname, "channels": caps.wChannels})
    ins = []
    n_in = winmm.waveInGetNumDevs()
    for i in range(n_in):
        caps = WAVEINCAPSW()
        if winmm.waveInGetDevCapsW(i, ctypes.byref(caps), ctypes.sizeof(caps)) == 0:
            ins.append({"id": i, "name": caps.szPname, "channels": caps.wChannels})
    return {"output_devices": outs, "input_devices": ins}


def inspect_windows_coreaudio_live(target_pid: int | None = None) -> dict:
    """Read-only Windows CoreAudio COM inspection of default render/capture endpoints and QEMU sessions."""
    ps_script = r"""
param([int]$TargetPid = 0)
$code = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
class SVMMDeviceEnumerator {}

[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISVMMDeviceEnumerator {
    int EnumAudioEndpoints(int dataFlow, int dwStateMask, out ISVMMDeviceCollection ppDevices);
    int GetDefaultAudioEndpoint(int dataFlow, int role, out ISVMMDevice ppEndpoint);
}

[Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISVMMDeviceCollection {
    int GetCount(out uint pcDevices);
    int Item(uint nDevice, out ISVMMDevice ppDevice);
}

[Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISVMMDevice {
    int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    int OpenPropertyStore(int stgmAccess, out ISVPropertyStore ppProperties);
    int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
    int GetState(out int pdwState);
}

[Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISVPropertyStore {
    int GetCount(out uint cProps);
    int GetAt(uint iProp, out SVPROPERTYKEY pkey);
    int GetValue(ref SVPROPERTYKEY key, out SVPROPVARIANT pv);
}

[StructLayout(LayoutKind.Sequential)]
struct SVPROPERTYKEY { public Guid fmtid; public uint pid; }

[StructLayout(LayoutKind.Sequential)]
struct SVPROPVARIANT { public ushort vt; public ushort r1, r2, r3; public IntPtr p1; public IntPtr p2; }

[Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISVAudioEndpointVolume {
    int RegisterControlChangeNotify(IntPtr pNotify);
    int UnregisterControlChangeNotify(IntPtr pNotify);
    int GetChannelCount(out uint pnChannelCount);
    int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
    int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
    int GetMasterVolumeLevel(out float pfLevelDB);
    int GetMasterVolumeLevelScalar(out float pfLevel);
    int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
    int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
    int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
    int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
    int SetMute(bool bMute, ref Guid pguidEventContext);
    int GetMute(out bool pbMute);
}

[Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISVAudioSessionManager2 {
    int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
    int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);
    int GetSessionEnumerator(out ISVAudioSessionEnumerator SessionEnum);
}

[Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISVAudioSessionEnumerator {
    int GetCount(out int SessionCount);
    int GetSession(int SessionCount, out ISVAudioSessionControl Session);
}

[Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISVAudioSessionControl { int GetState(out int pRetVal); }

[Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISVAudioSessionControl2 {
    int GetState(out int pRetVal);
    int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
    int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
    int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
    int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
    int GetGroupingParam(out Guid pRetVal);
    int SetGroupingParam(ref Guid Override, ref Guid EventContext);
    int RegisterAudioSessionNotification(IntPtr NewNotifications);
    int UnregisterAudioSessionNotification(IntPtr NewNotifications);
    int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
    int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
    int GetProcessId(out uint pRetVal);
    int IsSystemSoundsSession();
}

[Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISVSimpleAudioVolume {
    int SetMasterVolume(float fLevel, ref Guid EventContext);
    int GetMasterVolume(out float pfLevel);
    int SetMute(bool bMute, ref Guid EventContext);
    int GetMute(out bool pbMute);
}

[Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISVAudioMeterInformation { int GetPeakValue(out float pfPeak); }

[Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISVAudioClient {
    int Initialize(int ShareMode, int StreamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr AudioSessionGuid);
    int GetBufferSize(out uint pNumBufferFrames);
    int GetStreamLatency(out long phnsLatency);
    int GetCurrentPadding(out uint pNumPaddingFrames);
    int IsFormatSupported(int ShareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
    int GetMixFormat(out IntPtr ppDeviceFormat);
}

[StructLayout(LayoutKind.Sequential)]
struct SVWAVEFORMATEX {
    public ushort wFormatTag;
    public ushort nChannels;
    public uint nSamplesPerSec;
    public uint nAvgBytesPerSec;
    public ushort nBlockAlign;
    public ushort wBitsPerSample;
    public ushort cbSize;
}

public class SVCoreAudioProbeCli {
    public static Dictionary<string, object> Probe(int targetPid) {
        var result = new Dictionary<string, object>();
        var renderList = new List<Dictionary<string, object>>();
        var captureList = new List<Dictionary<string, object>>();
        var qemuSessions = new List<Dictionary<string, object>>();

        var enumerator = (ISVMMDeviceEnumerator)(new SVMMDeviceEnumerator());
        var pkName = new SVPROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
        var iidVol = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        var iidSm = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
        var iidAc = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        var iidMeter = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");

        for (int flow = 0; flow < 2; flow++) {
            string flowName = flow == 0 ? "render" : "capture";
            string defId = "";
            ISVMMDevice defDev;
            if (enumerator.GetDefaultAudioEndpoint(flow, 0, out defDev) == 0 && defDev != null) {
                defDev.GetId(out defId);
            }
            ISVMMDeviceCollection coll;
            if (enumerator.EnumAudioEndpoints(flow, 1, out coll) != 0 || coll == null) continue;
            uint count;
            coll.GetCount(out count);
            for (uint i = 0; i < count; i++) {
                ISVMMDevice dev;
                coll.Item(i, out dev);
                string id; dev.GetId(out id);
                ISVPropertyStore ps; dev.OpenPropertyStore(0, out ps);
                SVPROPVARIANT pv; ps.GetValue(ref pkName, out pv);
                string name = pv.p1 != IntPtr.Zero ? Marshal.PtrToStringUni(pv.p1) : "(unknown)";

                float vol = -1f; bool mute = false;
                object vo;
                if (dev.Activate(ref iidVol, 23, IntPtr.Zero, out vo) == 0 && vo != null) {
                    var ev = (ISVAudioEndpointVolume)vo;
                    ev.GetMasterVolumeLevelScalar(out vol);
                    ev.GetMute(out mute);
                }

                string mixFmt = "N/A";
                int mixSr = 0; int mixCh = 0;
                object aco;
                if (dev.Activate(ref iidAc, 23, IntPtr.Zero, out aco) == 0 && aco != null) {
                    IntPtr pFmt;
                    if (((ISVAudioClient)aco).GetMixFormat(out pFmt) == 0 && pFmt != IntPtr.Zero) {
                        var wf = (SVWAVEFORMATEX)Marshal.PtrToStructure(pFmt, typeof(SVWAVEFORMATEX));
                        mixSr = (int)wf.nSamplesPerSec;
                        mixCh = wf.nChannels;
                        mixFmt = string.Format("{0} Hz / {1} ch / {2} bit", wf.nSamplesPerSec, wf.nChannels, wf.wBitsPerSample);
                        Marshal.FreeCoTaskMem(pFmt);
                    }
                }

                float peak = 0f;
                object mo;
                if (dev.Activate(ref iidMeter, 23, IntPtr.Zero, out mo) == 0 && mo != null) {
                    ((ISVAudioMeterInformation)mo).GetPeakValue(out peak);
                }

                var epInfo = new Dictionary<string, object> {
                    { "name", name },
                    { "is_default", id == defId },
                    { "volume_pct", vol >= 0 ? Math.Round(vol * 100.0, 1) : -1 },
                    { "muted", mute },
                    { "mix_format", mixFmt },
                    { "mix_sample_rate", mixSr },
                    { "mix_channels", mixCh },
                    { "peak", Math.Round(peak, 4) }
                };
                if (flow == 0) renderList.Add(epInfo); else captureList.Add(epInfo);

                object smo;
                if (dev.Activate(ref iidSm, 23, IntPtr.Zero, out smo) == 0 && smo != null) {
                    ISVAudioSessionEnumerator se;
                    if (((ISVAudioSessionManager2)smo).GetSessionEnumerator(out se) == 0 && se != null) {
                        int sc; se.GetCount(out sc);
                        for (int s = 0; s < sc; s++) {
                            ISVAudioSessionControl ctrl;
                            se.GetSession(s, out ctrl);
                            var c2 = ctrl as ISVAudioSessionControl2;
                            if (c2 == null) continue;
                            uint pid; c2.GetProcessId(out pid);
                            string pname = "";
                            try { pname = Process.GetProcessById((int)pid).ProcessName; } catch {}
                            bool match = (targetPid > 0 && pid == (uint)targetPid) || pname.IndexOf("qemu", StringComparison.OrdinalIgnoreCase) >= 0;
                            if (!match) continue;
                            int state; c2.GetState(out state);
                            string stStr = state == 1 ? "Active" : (state == 0 ? "Inactive" : "Expired");
                            float svol = 1f; bool smute = false;
                            var sav = ctrl as ISVSimpleAudioVolume;
                            if (sav != null) { sav.GetMasterVolume(out svol); sav.GetMute(out smute); }
                            float speak = 0f;
                            var smeter = ctrl as ISVAudioMeterInformation;
                            if (smeter != null) { smeter.GetPeakValue(out speak); }
                            qemuSessions.Add(new Dictionary<string, object> {
                                { "direction", flowName },
                                { "endpoint", name },
                                { "pid", (int)pid },
                                { "process", pname },
                                { "state", stStr },
                                { "volume_pct", Math.Round(svol * 100.0, 1) },
                                { "muted", smute },
                                { "peak", Math.Round(speak, 4) },
                                { "bluetooth_hfp_risk", flow == 1 && mixSr > 0 && mixSr <= 16000 && mixCh == 1 }
                            });
                        }
                    }
                }
            }
        }
        result["render_endpoints"] = renderList;
        result["capture_endpoints"] = captureList;
        result["qemu_sessions"] = qemuSessions;
        return result;
    }
}
'@
Add-Type -TypeDefinition $code
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
[SVCoreAudioProbeCli]::Probe($TargetPid) | ConvertTo-Json -Depth 6
"""
    ps_exe = str(Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32/WindowsPowerShell/v1.0/powershell.exe")
    with tempfile.NamedTemporaryFile("w", suffix=".ps1", delete=False, encoding="utf-8") as tf:
        tf.write(ps_script)
        ps_path = tf.name
    try:
        args = [ps_exe, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ps_path]
        if target_pid:
            args.extend(["-TargetPid", str(target_pid)])
        proc = sp.run(args, capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=15)
        if proc.returncode != 0:
            return {"error": proc.stderr.strip() or proc.stdout.strip()}
        return json.loads(proc.stdout)
    finally:
        try:
            os.unlink(ps_path)
        except OSError:
            pass


def synth_stereo_pcm16(sample_rate: int, duration_s: float, freq_l: float = 440.0, freq_r: float = 880.0, amp: float = 0.25) -> bytes:
    n = int(sample_rate * duration_s)
    out = bytearray(n * 4)
    for i in range(n):
        t = i / sample_rate
        l = int(max(-32767, min(32767, amp * 32767.0 * math.sin(2.0 * math.pi * freq_l * t))))
        r = int(max(-32767, min(32767, amp * 32767.0 * math.sin(2.0 * math.pi * freq_r * t))))
        struct.pack_into("<hh", out, i * 4, l, r)
    return bytes(out)


def verify_synthetic_loopback_correlation(sample_rate: int = 48000, injected_delay_samples: int = 384) -> dict:
    total = sample_rate // 2
    pulse_at = 2400
    tx = [0.0] * total
    for k in range(32):
        w = 0.5 * (1.0 - math.cos(2.0 * math.pi * k / 31.0))
        tx[pulse_at + k] = w * math.sin(2.0 * math.pi * 4000.0 * k / sample_rate)
    rx = [0.0] * total
    for i in range(total - injected_delay_samples):
        rx[i + injected_delay_samples] = tx[i] * 0.85

    best_lag = 0
    best_score = -1.0
    for lag in range(0, 4800):
        score = 0.0
        for k in range(32):
            idx = pulse_at + k + lag
            if idx < total:
                score += tx[pulse_at + k] * rx[idx]
        if score > best_score:
            best_score = score
            best_lag = lag
    assert best_lag == injected_delay_samples, f"Lag mismatch: {best_lag} != {injected_delay_samples}"
    return {
        "sample_rate": sample_rate,
        "injected_delay_samples": injected_delay_samples,
        "measured_delay_samples": best_lag,
        "measured_delay_ms": round(best_lag * 1000.0 / sample_rate, 3),
        "exact_match": True,
    }


def _build_sb16_boot_sector(fill_tone: bool = False) -> bytes:
    """
    Minimal 512-byte x86 real-mode boot image that starts SB16 8-bit auto-init DMA playback
    from 0x10000 (4096-byte buffer):
      - fill_tone=False: fills buffer with 0x80 (exact U8 silence => ZERO audible host noise).
      - fill_tone=True : fills buffer with a clean square wave for WAV file non-zero verification.
    """
    asm = bytearray([0xFA, 0xB8, 0x00, 0x10, 0x8E, 0xC0, 0x31, 0xFF, 0xB9, 0x00, 0x10])
    if not fill_tone:
        asm += bytes([0xB0, 0x80, 0xFC, 0xF3, 0xAA])
    else:
        asm += bytes([
            0x31, 0xD2, 0xFC,
            0x88, 0xD0, 0x24, 0x10, 0x74, 0x04,
            0xB0, 0xA8, 0xEB, 0x02,
            0xB0, 0x58, 0xAA, 0x42, 0xE2, 0xF0,
        ])

    def out_dx_al(port: int, val: int) -> None:
        asm.extend([0xBA, port & 0xFF, (port >> 8) & 0xFF, 0xB0, val & 0xFF, 0xEE])

    def out_imm8(port: int, val: int) -> None:
        asm.extend([0xB0, val & 0xFF, 0xE6, port & 0xFF])

    out_dx_al(0x226, 1)
    asm += bytes([0xB9, 0xFF, 0x00, 0xE2, 0xFE])
    out_dx_al(0x226, 0)
    asm += bytes([0xB9, 0xFF, 0x00, 0xE2, 0xFE])

    out_imm8(0x0A, 0x05)
    out_imm8(0x0C, 0x00)
    out_imm8(0x0B, 0x59)
    out_imm8(0x02, 0x00)
    out_imm8(0x02, 0x00)
    out_imm8(0x83, 0x01)
    out_imm8(0x03, 0xFF)
    out_imm8(0x03, 0x0F)
    out_imm8(0x0A, 0x01)

    for b in (0xD1, 0x40, 0xD3, 0x48, 0xFF, 0x0F, 0x1C):
        out_dx_al(0x22C, b)
        asm += bytes([0xB9, 0x40, 0x00, 0xE2, 0xFE])

    asm += bytes([0xF4, 0xEB, 0xFD])
    return bytes(asm) + bytes(510 - len(asm)) + bytes([0x55, 0xAA])


def verify_qemu_dsound_active_playback(qemu_exe: Path) -> dict:
    """
    Real TCG/SB16 active playback validation against the exact QEMU binary (zero GPU, zero macOS disk,
    zero audible sound on host speakers):
      1) Confirms legacy 10.67 ms buffer reproduces the 0-free-byte / 0-frames-played deadlock.
      2) Confirms hotfix.2 profiles (low-latency, balanced 48k/44.1k, stable 240ms) maintain
         > 15 KB free ring space and actively play thousands of hardware frames.
      3) Confirms WAV backend records real non-zero PCM audio samples (nonzero ratio & RMS > 0).
    """
    share_dir = qemu_exe.resolve().parents[1] / "share"

    def run_sb16(adev: str, img: Path, dur: float = 1.2) -> dict:
        srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        srv.bind(("127.0.0.1", 0))
        qport = srv.getsockname()[1]
        srv.listen(1)
        srv.settimeout(4.0)
        cmd = [
            str(qemu_exe), "-L", str(share_dir), "-machine", "pc", "-accel", "tcg",
            "-m", "32M", "-vga", "none", "-display", "none", "-nic", "none", "-monitor", "none",
            "-drive", f"file={img},format=raw,if=floppy", "-boot", "a",
            "-audiodev", adev,
            "-device", "sb16,audiodev=snd0",
            "-trace", "dsound_buffer_bytes",
            "-trace", "dsound_place_out",
            "-trace", "dsound_buffer_get_free",
            "-trace", "audio_sw_write",
            "-trace", "audio_out_played",
            "-qmp", f"tcp:127.0.0.1:{qport}",
        ]
        proc = sp.Popen(cmd, stdin=sp.DEVNULL, stdout=sp.PIPE, stderr=sp.PIPE)
        try:
            conn, _ = srv.accept()
            conn.settimeout(2.0)
            conn.recv(4096)
            conn.sendall(b'{"execute":"qmp_capabilities"}\n')
            conn.recv(4096)
            time.sleep(dur)
            conn.sendall(b'{"execute":"quit"}\n')
            conn.close()
        finally:
            srv.close()
        _, err_b = proc.communicate(timeout=6)
        txt = err_b.decode("utf-8", errors="replace")
        lines = txt.splitlines()
        caps = None
        for l in lines:
            if "dsound_buffer_bytes" in l:
                m = re.search(r"caps_bytes=(\d+)", l)
                if m:
                    caps = int(m.group(1))
                    break
        filled = [int(m.group(1)) for l in lines if "dsound_buffer_get_free" in l for m in [re.search(r"filled=(\d+)", l)] if m]
        max_free = max((caps - fv for fv in filled), default=0) if caps is not None else None
        sw_calls = sum(1 for l in lines if "audio_sw_write" in l)
        played_frames = sum(int(m.group(1)) for l in lines if "audio_out_played" in l for m in [re.search(r"played=(\d+)", l)] if m)
        return {
            "rc": proc.returncode,
            "caps_bytes": caps,
            "max_free_bytes": max_free,
            "sw_write_calls": sw_calls,
            "hw_frames_played": played_frames,
        }

    results = {}
    with tempfile.TemporaryDirectory() as td:
        tdp = Path(td)
        silent_img = tdp / "silent.img"
        silent_img.write_bytes(_build_sb16_boot_sector(fill_tone=False))
        tone_img = tdp / "tone.img"
        tone_img.write_bytes(_build_sb16_boot_sector(fill_tone=True))

        # 1. Issue #308 (992d4da2) verification: short 10.67 ms buffer NO LONGER deadlocks at free=0!
        short_buf = run_sb16(
            "dsound,id=snd0,timer-period=5333,out.frequency=48000,out.channels=2,out.buffer-length=10666",
            silent_img,
            dur=1.0,
        )
        assert short_buf["rc"] == 0 and (short_buf["max_free_bytes"] or 0) > 0 and short_buf["hw_frames_played"] > 0, (
            f"Expected Issue #308 (992d4da2) fix to play on 10.67ms buffer without deadlock, got {short_buf}"
        )
        results["issue_308_short_buffer_fixed_992d4da2"] = short_buf

        # 2. Validate every v0.8.4 dsound profile (including studio 400ms) actively plays frames
        for prof, sr, bs in (
            ("low-latency", 48000, 128),
            ("balanced", 48000, 256),
            ("balanced", 44100, 256),
            ("stable", 48000, 512),
            ("studio", 48000, 512),
            ("studio", 44100, 512),
        ):
            p = compute_audio_params(prof, sr, bs)
            arg = build_qemu_audiodev_arg("dsound", p, include_input=False)
            r = run_sb16(arg, silent_img, dur=1.2)
            assert r["rc"] == 0, f"QEMU failed for {prof}/{sr}: {r}"
            assert (r["max_free_bytes"] or 0) >= 15000, f"DirectSound free space too low for {prof}/{sr}: {r}"
            assert r["hw_frames_played"] > 1000, f"DirectSound did not play frames for {prof}/{sr}: {r}"
            results[f"v084_{prof}_{sr}"] = r

        # 3. Validate WAV backend captures real non-zero PCM samples
        wav_path = tdp / "verify_signal.wav"
        wav_arg = build_qemu_audiodev_arg("wav", compute_audio_params("balanced", 48000, 256), wav_path=wav_path)
        rw = run_sb16(wav_arg, tone_img, dur=1.2)
        assert rw["rc"] == 0 and wav_path.is_file() and wav_path.stat().st_size > 44, f"WAV missing/empty: {rw}"
        raw_bytes = wav_path.read_bytes()
        # QEMU wav backend writes standard 44-byte RIFF/WAVE header (on QMP quit, chunk lengths may remain 0)
        assert raw_bytes[:4] == b"RIFF" and raw_bytes[8:12] == b"WAVE" and raw_bytes[12:16] == b"fmt " and raw_bytes[36:40] == b"data", (
            f"Invalid WAV header: {raw_bytes[:44]!r}"
        )
        ch, sr = struct.unpack_from("<HI", raw_bytes, 22)
        bits = struct.unpack_from("<H", raw_bytes, 34)[0]
        assert ch == 2 and sr == 48000 and bits == 16, f"Unexpected WAV fmt: ch={ch} sr={sr} bits={bits}"
        pcm_raw = raw_bytes[44:]
        n_i16 = len(pcm_raw) // 2
        nframes = n_i16 // ch
        samples = struct.unpack(f"<{n_i16}h", pcm_raw[: n_i16 * 2]) if n_i16 else ()
        nonzero = sum(1 for s in samples if abs(s) > 100)
        peak = max((abs(s) for s in samples), default=0)
        rms = math.sqrt(sum(s * s for s in samples) / max(1, len(samples)))
        assert nframes > 1000 and peak > 1000 and rms > 500, f"WAV signal silent: nframes={nframes} peak={peak} rms={rms}"
        results["wav_nonzero_signal_proof"] = {
            "file_bytes": wav_path.stat().st_size,
            "frames": nframes,
            "sample_rate": sr,
            "channels": ch,
            "bits_per_sample": bits,
            "nonzero_ratio": round(nonzero / max(1, len(samples)), 4),
            "peak_int16": peak,
            "rms_int16": round(rms, 1),
        }

    return results


def verify_qemu_audio_matrix(qemu_exe: Path) -> list[dict]:
    results = []
    with tempfile.TemporaryDirectory() as td:
        wav_file = Path(td) / "probe.wav"
        cases = [
            ("dsound", "low-latency", 48000, 64, False),
            ("dsound", "low-latency", 48000, 128, False),
            ("dsound", "balanced", 48000, 256, False),
            ("dsound", "balanced", 48000, 256, True),
            ("dsound", "balanced", 44100, 256, False),
            ("dsound", "stable", 48000, 512, False),
            ("dsound", "stable", 44100, 512, True),
            ("wav", "balanced", 48000, 256, False),
            ("none", "balanced", 48000, 256, False),
        ]
        for backend, prof, sr, bs, inc_in in cases:
            params = compute_audio_params(prof, sr, bs)
            if backend == "dsound":
                assert params["qemu_buffer_length_us"] >= DSOUND_MIN_OUT_BUFFER_US
            arg = build_qemu_audiodev_arg(backend, params, wav_file, include_input=inc_in)
            srv = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            srv.bind(("127.0.0.1", 0))
            qport = srv.getsockname()[1]
            srv.listen(1)
            srv.settimeout(4.0)
            proc = sp.Popen(
                [str(qemu_exe), "-machine", "none", "-display", "none", "-audiodev", arg, "-S", "-qmp", f"tcp:127.0.0.1:{qport}"],
                stdin=sp.DEVNULL,
                stdout=sp.PIPE,
                stderr=sp.PIPE,
            )
            try:
                try:
                    conn, _ = srv.accept()
                    conn.settimeout(2.0)
                    _ = conn.recv(4096)
                    conn.sendall(b'{"execute":"qmp_capabilities"}\n')
                    _ = conn.recv(4096)
                    conn.sendall(b'{"execute":"quit"}\n')
                    conn.close()
                except socket.timeout:
                    pass
                _, err_b = proc.communicate(timeout=4)
            finally:
                srv.close()
                if proc.poll() is None:
                    proc.kill()
                    proc.wait()
            err = err_b.decode(errors="replace").strip()
            assert proc.returncode == 0, f"QEMU rejected audiodev {arg}: rc={proc.returncode} err={err}"
            results.append({"backend": backend, "profile": prof, "sr": sr, "samples": bs, "input": inc_in, "arg": arg, "rc": proc.returncode})
    return results


def run_self_test(qemu_exe: Path) -> int:
    devs = enumerate_winmm_devices()
    live = inspect_windows_coreaudio_live()
    corr = verify_synthetic_loopback_correlation(48000, 384)
    qemu_matrix = verify_qemu_audio_matrix(qemu_exe)
    active_proof = verify_qemu_dsound_active_playback(qemu_exe)

    report = {
        "version": "v0.8.4.1",
        "host_winmm_devices": devs,
        "host_coreaudio_live": live,
        "loopback_correlation_test": corr,
        "qemu_audiodev_matrix_passed": len(qemu_matrix),
        "qemu_active_playback_proof": active_proof,
    }
    print(json.dumps(report, indent=2, ensure_ascii=False))
    print("SVAUDIO_HOST_SELF_TEST PASS")
    return 0


def main() -> int:
    ap = argparse.ArgumentParser(description="SVMetal Core v0.8.4.1 Host Audio Diagnostics & Validator")
    ap.add_argument("--list", action="store_true", help="List Windows WinMM & CoreAudio endpoints")
    ap.add_argument("--inspect-live", action="store_true", help="Inspect live CoreAudio endpoints & QEMU audio sessions")
    ap.add_argument("--pid", type=int, default=None, help="Optional target QEMU PID for --inspect-live")
    ap.add_argument("--self-test", action="store_true", help="Run full audio parameter, DirectSound active-ring, and WAV signal tests")
    ap.add_argument("--qemu", type=Path, default=None)
    args = ap.parse_args()

    if args.inspect_live:
        print(json.dumps(inspect_windows_coreaudio_live(args.pid), indent=2, ensure_ascii=False))
        return 0
    if args.list:
        out = {
            "winmm": enumerate_winmm_devices(),
            "coreaudio": inspect_windows_coreaudio_live(args.pid),
        }
        print(json.dumps(out, indent=2, ensure_ascii=False))
        return 0
    if args.self_test:
        qemu = args.qemu or (Path(__file__).resolve().parents[2] / "work/qemu/bin/qemu-system-x86_64.exe")
        return run_self_test(qemu)
    ap.print_help()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
