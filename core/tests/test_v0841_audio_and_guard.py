#!/usr/bin/env python3
"""Core v0.8.4.1 unit tests: studio/f32 audio params, auto sample-rate resolver, and GPU power-warn vs thermal-stop guard."""
from __future__ import annotations

import importlib.util
import json
import subprocess as sp
import sys
import tempfile
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[2]
SVAUDIO_PATH = REPO_ROOT / "core" / "services" / "audio" / "svaudio_host.py"
TI_PS1 = REPO_ROOT / "core" / "scripts" / "Ti.ps1"


def load_svaudio():
    spec = importlib.util.spec_from_file_location("svaudio_host", str(SVAUDIO_PATH))
    mod = importlib.util.module_from_spec(spec)
    sys.modules["svaudio_host"] = mod
    spec.loader.exec_module(mod)
    return mod


def test_audio_params(mod) -> None:
    p_studio = mod.compute_audio_params("studio", 48000, 512, out_format="auto")
    assert p_studio["qemu_out_format"] == "f32"
    assert p_studio["qemu_buffer_length_us"] == 400000
    assert p_studio["qemu_dsound_reserve_ms"] == 120.0
    arg_studio = mod.build_qemu_audiodev_arg("dsound", p_studio, include_input=False)
    assert "out.format=f32" in arg_studio
    assert "out.buffer-length=400000" in arg_studio
    assert "in.buffer-length=" not in arg_studio

    p_studio_s16 = mod.compute_audio_params("studio", 44100, 512, out_format="s16")
    assert p_studio_s16["qemu_out_format"] == "s16"
    arg_s16 = mod.build_qemu_audiodev_arg("dsound", p_studio_s16, include_input=True)
    assert "out.format=s16" in arg_s16
    assert "out.frequency=44100" in arg_s16
    assert "in.buffer-length=240000" in arg_s16

    p_bal = mod.compute_audio_params("balanced", 48000, 256, out_format="auto")
    assert p_bal["qemu_out_format"] == "s16"
    assert p_bal["qemu_buffer_length_us"] == 185760

    r44 = mod.resolve_host_sample_rate(44100)
    assert r44["resolved_rate"] == 44100 and r44["mode"] == "manual"
    r48 = mod.resolve_host_sample_rate("48000")
    assert r48["resolved_rate"] == 48000 and r48["mode"] == "manual"
    rauto = mod.resolve_host_sample_rate("auto")
    assert rauto["resolved_rate"] in (44100, 48000) and rauto["mode"] == "auto"


def test_ti_power_warn_vs_thermal_stop() -> None:
    with tempfile.TemporaryDirectory() as td:
        tdp = Path(td)
        cfg_dir = tdp / "config"
        scr_dir = tdp / "scripts"
        cfg_dir.mkdir()
        scr_dir.mkdir()
        (scr_dir / "Ti.ps1").write_text(TI_PS1.read_text(encoding="utf-8"), encoding="utf-8")
        (cfg_dir / "gpu.json").write_text(
            json.dumps({
                "name": "Synthetic Test GPU",
                "uuid": "GPU-SYNTHETIC-TEST-ONLY",
                "pci_vendor_device": "10de:2d04",
                "expected_pcie_min_gen": 1,
                "expected_pcie_width": "4x",
                "max_temp_c": 72.0,
                "max_avg_power_w": 120.0,
                "max_inst_power_w": 145.0,
            }),
            encoding="utf-8",
        )
        ps_code = f"""
$ErrorActionPreference = 'Stop'
. '{(scr_dir / "Ti.ps1")}'
$sHighPower = [pscustomobject]@{{
  current_link_width = '4x'; current_link_gen = 4; replay_counter = 0; replay_rollover_counter = 0;
  gpu_temp = 62; average_power_draw = 135; instant_power_draw = 152; gpu_util = 95
}}
Test-TiLimits $sHighPower
$warn = Test-TiPowerWarning $sHighPower
if (-not $warn -or $warn -notmatch 'high power warning') {{ throw "Expected power warning popup text, got: $warn" }}

$sNormal = [pscustomobject]@{{
  current_link_width = '4x'; current_link_gen = 4; replay_counter = 0; replay_rollover_counter = 0;
  gpu_temp = 55; average_power_draw = 80; instant_power_draw = 95; gpu_util = 40
}}
Test-TiLimits $sNormal
if ($null -ne (Test-TiPowerWarning $sNormal)) {{ throw 'Unexpected warning on normal sample' }}

$sHot = [pscustomobject]@{{
  current_link_width = '4x'; current_link_gen = 4; replay_counter = 0; replay_rollover_counter = 0;
  gpu_temp = 74; average_power_draw = 80; instant_power_draw = 95; gpu_util = 40
}}
$threwHot = $false
try {{ Test-TiLimits $sHot }} catch {{ $threwHot = ($_.Exception.Message -match 'Thermal limit exceeded') }}
if (-not $threwHot) {{ throw 'Expected thermal hard stop at >= 72C' }}

$sReplay = [pscustomobject]@{{
  current_link_width = '4x'; current_link_gen = 4; replay_counter = 1; replay_rollover_counter = 0;
  gpu_temp = 50; average_power_draw = 40; instant_power_draw = 45; gpu_util = 20
}}
$threwRep = $false
try {{ Test-TiLimits $sReplay }} catch {{ $threwRep = ($_.Exception.Message -match 'replay') }}
if (-not $threwRep) {{ throw 'Expected PCIe replay hard stop' }}
Write-Output 'TI_GUARD_PS_PASS'
"""
        res = sp.run(
            ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", ps_code],
            capture_output=True,
            text=True,
            timeout=20,
        )
        assert res.returncode == 0 and "TI_GUARD_PS_PASS" in res.stdout, (
            f"Ti.ps1 guard test failed rc={res.returncode}\nSTDOUT:\n{res.stdout}\nSTDERR:\n{res.stderr}"
        )


def main() -> int:
    mod = load_svaudio()
    test_audio_params(mod)
    test_ti_power_warn_vs_thermal_stop()
    print("TEST_V0841_AUDIO_AND_GUARD PASS (studio/f32/auto-rate + power-warn vs thermal/replay hard-stop)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
