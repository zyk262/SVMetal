import collections, socket, os, json, sys, ctypes as c, time, subprocess as sp, threading, re, shutil, hashlib, importlib.util, secrets, urllib.request
from pathlib import Path
from datetime import datetime
from ctypes import wintypes as wt

# Prevent UnicodeEncodeError on GBK/OEM redirected pipes under isolated `python -I`
for _stream in (sys.stdout, sys.stderr):
    try:
        if hasattr(_stream, 'reconfigure'):
            _stream.reconfigure(errors='replace')
    except Exception:
        pass

here = Path(__file__).resolve().parent
core_root = here.parent
dev_root = core_root
sv_root = core_root.parent
root = Path.cwd()
mode = sys.argv[1]
group = os.environ['SV075_GROUP']
exe = root / 'qemu/bin/qemu-system-x86_64.exe'
if not exe.is_file():
    exe = root / 'fixed/qemu/bin/qemu-system-x86_64.exe'
a = json.loads((here / 'args.json').read_text(encoding='utf-8-sig'))
prof = json.loads((here / 'profile.json').read_text(encoding='utf-8-sig'))
inst = root / 'instance'

_gpu_cfg_path = core_root / 'config' / 'gpu.json'
_gpu_cfg = json.loads(_gpu_cfg_path.read_text(encoding='utf-8-sig')) if _gpu_cfg_path.is_file() else {}
target_gpu_uuid = os.environ.get('SVMETAL_GPU_UUID', str(_gpu_cfg.get('uuid', ''))).strip()
target_gpu_uuid_hex = re.sub(r'^GPU-|-', '', target_gpu_uuid, flags=re.I).lower()
target_gpu_pci = os.environ.get('SVMETAL_GPU_PCI', str(_gpu_cfg.get('pci_vendor_device', ''))).strip().lower()
target_gpu_name = os.environ.get('SVMETAL_GPU_NAME', str(_gpu_cfg.get('name', 'NVIDIA GeForce'))).strip()

# Load v0.7.9 audio parameter helper without relying on sys.path (isolated -I mode)
_audio_path = core_root / 'services' / 'audio' / 'svaudio_host.py'
if not _audio_path.is_file():
    _audio_path = dev_root / 'audio' / 'svaudio_host.py'
_audio_spec = importlib.util.spec_from_file_location('svaudio_host', str(_audio_path))
_audio_mod = importlib.util.module_from_spec(_audio_spec)
sys.modules['svaudio_host'] = _audio_mod
_audio_spec.loader.exec_module(_audio_mod)

# Load v0.8.2 host standby guard and monotonic monitor guard (isolated -I mode)
# Register modules in sys.modules BEFORE exec_module so Python 3.12 @dataclass + postponed annotations resolve cleanly.
_power_spec = importlib.util.spec_from_file_location('power_guard', str(here / 'power_guard.py'))
_power_mod = importlib.util.module_from_spec(_power_spec)
sys.modules['power_guard'] = _power_mod
_power_spec.loader.exec_module(_power_mod)

_mguard_spec = importlib.util.spec_from_file_location('monitor_guard', str(here / 'monitor_guard.py'))
_mguard_mod = importlib.util.module_from_spec(_mguard_spec)
sys.modules['monitor_guard'] = _mguard_mod
_mguard_spec.loader.exec_module(_mguard_mod)

_sguard_spec = importlib.util.spec_from_file_location('session_guard', str(here / 'session_guard.py'))
_sguard_mod = importlib.util.module_from_spec(_sguard_spec)
sys.modules['session_guard'] = _sguard_mod
_sguard_spec.loader.exec_module(_sguard_mod)

HEARTBEAT_TIMEOUT_SEC = 15.0
HEARTBEAT_DELAY_WARN_SEC = 5.0
ACPI_GRACE_SEC = 25.0

ALLOWED_MODES = {'1280x720', '1920x1080', '2560x1440', '2560x1600'}
ALLOWED_REFRESH = {60, 120}
ALLOWED_WINDOW_MODES = {'windowed', 'fullscreen'}
ALLOWED_NICS = {'virtio-net-pci', 'vmxnet3', 'e1000-82545em'}
ALLOWED_AUDIO_BACKENDS = {'dsound', 'wav', 'none'}
ALLOWED_AUDIO_DEVICES = {'virtio-sound', 'usb-audio', 'hda', 'hybrid'}
ALLOWED_AUDIO_PROFILES = {'low-latency', 'balanced', 'stable', 'studio'}
ALLOWED_QEMU_PRIORITIES = {'normal', 'above_normal'}
ABOVE_NORMAL_PRIORITY_CLASS = 0x00008000
ALLOWED_DROP_TARGETS = {'desktop', 'downloads', 'dedicated'}
STATIC_FORBIDDEN_USB = {'0bda:9210', '0e8d:7925', '32c2:0018'}

guest_mode = str(prof.get('guest_mode', '1280x720')).strip()
assert guest_mode in ALLOWED_MODES, f'Invalid guest_mode {guest_mode}'
guest_scale = int(prof.get('guest_scale', 1))
if guest_mode not in ('2560x1440', '2560x1600'):
    guest_scale = 1
expected_scale120 = 240 if guest_scale == 2 else 120
refresh_hz = int(prof.get('refresh_hz', 60))
assert refresh_hz in ALLOWED_REFRESH, f'Invalid refresh_hz {refresh_hz}'
expected_mhz = refresh_hz * 1000
window_mode = str(prof.get('window_mode', 'windowed')).strip()
assert window_mode in ALLOWED_WINDOW_MODES, f'Invalid window_mode {window_mode}'
clipboard_enabled = bool(prof.get('clipboard', False))
network_enabled = bool(prof.get('network', False))
global_proxy_enabled = bool(prof.get('global_proxy', False))
global_proxy_addr = str(prof.get('global_proxy_addr', '')).strip()
if global_proxy_addr:
    assert re.fullmatch(r'(127\.0\.0\.1|localhost):\d{2,5}', global_proxy_addr), f'Invalid global_proxy_addr {global_proxy_addr}'
nic_model = str(prof.get('nic_model', 'virtio-net-pci')).strip()
assert nic_model in ALLOWED_NICS, f'Invalid nic_model {nic_model}'
mac_addr = str(prof.get('mac', '52:54:00:aa:bb:cc')).strip()
assert re.fullmatch(r'([0-9a-fA-F]{2}:){5}[0-9a-fA-F]{2}', mac_addr), f'Invalid MAC {mac_addr}'
tools_iso_enabled = bool(prof.get('tools_iso', False))
tools_iso_path = core_root / 'tools-iso' / 'svmetal-tools-v0841.iso'
tools_iso_sha_file = core_root / 'tools-iso' / 'svmetal-tools-v0841.iso.sha256'

# Resolve decoupled daily disk (env SV080_DISK_PATH -> profile.disk_path -> disks/disks.json -> local instance qcow2)
def resolve_guest_disk():
    cand = os.environ.get('SV080_DISK_PATH', '').strip() or str(prof.get('disk_path', '')).strip()
    if not cand:
        reg_p = sv_root / 'disks' / 'disks.json'
        if reg_p.is_file():
            try:
                reg = json.loads(reg_p.read_text(encoding='utf-8-sig'))
                act_id = reg.get('activeDailyDiskId', '')
                for item in reg.get('disks', []):
                    if item.get('id') == act_id and item.get('path') and Path(item['path']).is_file():
                        cand = item['path']
                        break
            except Exception:
                pass
    if not cand:
        for fallback in (
            sv_root / 'disks' / 'macOS-Daily.qcow2',
            sv_root / 'disks' / 'Tahoe-Daily.qcow2',
            inst / 'macOS-Daily.qcow2',
            inst / 'Tahoe-5060Ti.qcow2',
        ):
            if fallback.is_file():
                cand = str(fallback)
                break
    p = Path(cand).resolve() if cand else (sv_root / 'disks' / 'macOS-Daily.qcow2').resolve()
    ps = str(p)
    if re.search(r'\\baseline\\|\\archives\\|\\evidence\\|^G:\\', ps, re.I):
        raise RuntimeError(f'SAFETY BLOCK: Refused protected read-only disk path {ps}')
    return p

resolved_guest_disk = resolve_guest_disk()
a = [
    re.sub(r'file=[^,]+', lambda _m: f'file={resolved_guest_disk}', arg, count=1)
    if arg.startswith('id=disk,') else arg
    for arg in a
]

audio_enabled = bool(prof.get('audio', False))
audio_backend = str(prof.get('audio_backend', 'dsound')).strip()
assert audio_backend in ALLOWED_AUDIO_BACKENDS, f'Invalid audio_backend {audio_backend}'
audio_device = str(prof.get('audio_device', 'virtio-sound')).strip()
assert audio_device in ALLOWED_AUDIO_DEVICES, f'Invalid audio_device {audio_device}'
audio_profile = str(prof.get('audio_profile', 'studio')).strip()
assert audio_profile in ALLOWED_AUDIO_PROFILES, f'Invalid audio_profile {audio_profile}'
audio_auto_rate = bool(prof.get('audio_auto_sample_rate', False))
audio_rate_raw = 'auto' if audio_auto_rate else prof.get('audio_sample_rate', 'auto')
audio_rate_info = _audio_mod.resolve_host_sample_rate(audio_rate_raw)
audio_rate = int(audio_rate_info['resolved_rate'])
assert audio_rate in (44100, 48000), f'Invalid resolved audio_sample_rate {audio_rate}'
audio_buf = int(prof.get('audio_buffer_samples', 512 if audio_profile == 'studio' else 256))
assert audio_buf in (64, 128, 256, 512), f'Invalid audio_buffer_samples {audio_buf}'
audio_input_enabled = bool(prof.get('audio_input', False))
audio_diag_trace_enabled = bool(prof.get('audio_diag_trace', True))
audio_format = str(prof.get('audio_format', 'auto')).strip().lower()
assert audio_format in ('auto', 'f32', 's16'), f'Invalid audio_format {audio_format}'
audio_params = _audio_mod.compute_audio_params(audio_profile, audio_rate, audio_buf, out_format=audio_format)
qemu_priority = str(prof.get('qemu_priority', 'above_normal')).strip().lower()
assert qemu_priority in ALLOWED_QEMU_PRIORITIES, f'Invalid qemu_priority {qemu_priority}'

midi_enabled = bool(prof.get('midi', False))
midi_port = int(prof.get('midi_port', 5004))
assert 1024 <= midi_port <= 65534, f'Invalid midi_port {midi_port}'

file_share_enabled = bool(prof.get('file_share', False))
file_share_port = int(prof.get('file_share_port', 18080))
assert 1024 <= file_share_port <= 65535, f'Invalid file_share_port {file_share_port}'

drag_drop_enabled = bool(prof.get('drag_drop', False))
drop_target = str(prof.get('drop_target', 'desktop')).strip()
assert drop_target in ALLOWED_DROP_TARGETS, f'Invalid drop_target {drop_target}'
drop_port = int(prof.get('drop_port', 18090))
assert 1024 <= drop_port <= 65535, f'Invalid drop_port {drop_port}'
drop_ui_enabled = bool(prof.get('drop_ui', True))

usb_passthrough_enabled = bool(prof.get('usb_passthrough', False))
usb_whitelist = [str(v).strip().lower() for v in (prof.get('usb_whitelist') or []) if str(v).strip()]
for vp in usb_whitelist:
    assert re.fullmatch(r'[0-9a-f]{4}:[0-9a-f]{4}', vp), f'Invalid USB VID:PID {vp}'
    assert vp not in STATIC_FORBIDDEN_USB, f'USB safety guard rejected host-critical device {vp}'
if usb_passthrough_enabled and not usb_whitelist:
    raise RuntimeError('usb_passthrough is enabled but usb_whitelist is empty')

host_max_w = int(prof.get('host_swapchain_max_width', 4096))
host_max_h = int(prof.get('host_swapchain_max_height', 2560))

# Apply selected guest resolution to reims-graphics-pci argument dynamically
a = [
    re.sub(r'resolution=\d+x\d+', f'resolution={guest_mode}', arg)
    if arg.startswith('reims-graphics-pci,') else arg
    for arg in a
]
assert f'resolution={guest_mode}' in ' '.join(a) and 'displays=1' in ' '.join(a)
assert not c.windll.shell32.IsUserAnAdmin()
assert os.environ['VK_DRIVER_FILES'].endswith('nv-vk64.json')

run = root / 'runs' / (datetime.now().strftime('%Y%m%d-%H%M%S') + '-' + group + '-' + mode)
run.mkdir(parents=True)
print(run)

def halt(reason):
    (root / 'STOP.txt').write_text(str(run) + '\n' + reason, encoding='utf8')
    raise RuntimeError(reason)

def guard():
    if (root / 'STOP.txt').exists():
        raise RuntimeError('STOP')
    gf = root / 'guard.alive'
    if not gf.is_file():
        halt('Monitor guard.alive missing before launch')
    mon_pid, mon_start_ticks, _ = _mguard_mod.parse_guard_info(gf)
    if mon_pid is not None and not _mguard_mod.is_windows_pid_alive(mon_pid, mon_start_ticks):
        halt(f'Independent monitor process exited or PID reused before launch (PID={mon_pid})')
    # Allow brief clock tolerance on preflight; runtime loop uses strictly monotonic time.
    age = time.time() - gf.stat().st_mtime
    if age > HEARTBEAT_TIMEOUT_SEC:
        halt(f'Monitor guard.alive stale before launch ({age:.1f}s > {HEARTBEAT_TIMEOUT_SEC:.0f}s, PID={mon_pid})')

def verify_tools_iso_file():
    if not tools_iso_path.is_file():
        raise RuntimeError(f'Missing tools ISO: {tools_iso_path}')
    if tools_iso_sha_file.is_file():
        expected = tools_iso_sha_file.read_text(encoding='utf8').strip().split()[0].lower()
        actual = hashlib.sha256(tools_iso_path.read_bytes()).hexdigest().lower()
        if actual != expected:
            raise RuntimeError(f'Tools ISO SHA256 mismatch: {actual} != {expected}')

def stop_helper(proc, stop_file):
    if proc is None:
        return
    try:
        if stop_file is not None:
            stop_file.write_text('stop', encoding='ascii')
        proc.wait(timeout=3)
    except Exception:
        try:
            proc.terminate()
            proc.wait(timeout=2)
        except Exception:
            try:
                proc.kill()
                proc.wait(timeout=2)
            except Exception:
                pass

def step(name, args, marker, env=None):
    guard()
    print(name, args)
    path = run / (name + '.log')
    start = time.monotonic()
    with path.open('wb') as f:
        task = sp.Popen(args, env=env, stdout=f, stderr=sp.STDOUT)
        try:
            while task.poll() is None:
                guard()
                if time.monotonic() - start > 15:
                    halt(name + ' deadline')
                if re.search(rb'ERROR_DEVICE_LOST|VK_TIMEOUT|SV076 REJECT|SV075 STOP|was lost at', path.read_bytes()):
                    halt(name + ' fault')
                time.sleep(.06)
        finally:
            if task.poll() is None:
                task.kill()
                task.wait()
    guard()
    s = path.read_text(errors='replace')
    expected = 'SV076 runtime_uuid=' if name in ('play', 'sv075_surface') or name.startswith('on_vulkan') else 'SV076 target_uuid='
    if target_gpu_uuid_hex and (expected + target_gpu_uuid_hex) not in s:
        halt(name + ' missing UUID proof')
    if task.returncode or marker not in s or 'nvoglv64.dll' not in s.lower() or re.search(r'amdvlk|amd_vk|Found ICD manifest file .*amd-vulkan|vulkan_lvp|vulkan_dzn|SYNC-HAZARD|VVL\[1000\]|ERROR_DEVICE_LOST|VK_TIMEOUT|SV076 REJECT|SV075 STOP|was lost at', s, re.I):
        halt(name + ' check raw evidence ' + str(path))
    print(name, 'PASS', round(time.monotonic() - start, 3))
    return s

_expected_enum_marker = 'type=2'
if re.fullmatch(r'[0-9a-f]{4}:[0-9a-f]{4}', target_gpu_pci):
    _ven, _dev = target_gpu_pci.split(':')
    _expected_enum_marker = f'vendor={_ven} device={_dev} type=2'

_probe_exe = root / 'probe.exe'
if _probe_exe.is_file():
    step('enum', [_probe_exe], _expected_enum_marker)
elif mode == 'Enum':
    raise RuntimeError(f'Diagnostic binary missing: {_probe_exe}')
if mode == 'Enum':
    sys.exit()
if mode == 'Clock':
    s = step('clock', [root / 'clock.exe', '3'], 'PASS threads=')
    if s.count('GPU interval') != 6:
        halt('incomplete timestamps')
    sys.exit()
if mode == 'Replay':
    os.environ['HOME'] = os.environ['USERPROFILE']
    stream = root / 'record/65068.0000.m2vr'
    assert hashlib.sha256(stream.read_bytes()).hexdigest() == '2d2dc98efe1e75192c983e27db808deb5ed5d923e04c53f1e10c8e5305f2e055'
    s = step('play', [root / 'replay.exe', 'play', '--stream', stream, '--out', run / 'out', '--device-type', 'gpu', '--shader-cache', run / 'cache', '--gpu-wait-timeout', '2', '--video-handle', 'opaque-win32'], target_gpu_name)
    rows = [s for s in (run / 'out/report.txt').read_text().splitlines() if s.startswith('completed #')]
    if len(rows) != 389 or not all({'commits=1', 'draws=1', 'skipped_calls=0', 'skipped_draws=0', 'failed_finishes=0'} <= set(z.split()) for z in rows):
        halt('Replay counters differ')
    print('389 draws completed')
    sys.exit()
if mode == 'Validate':
    env = os.environ.copy()
    env['VK_LAYER_PATH'] = str(root.parent.parent / 'sv072/deps/Library/bin')
    env['VK_LAYER_SETTINGS_PATH'] = str(root)
    for k, n in enumerate(('core', 'sync', 'gpuav')):
        s = step(n, [root / 'check.exe', str(k), '1', '1', '1', '0', '64'], 'PASS exact', env)
        if k == 2 and not re.search('instrumentation count: [1-9]', s):
            halt('no instrumentation')
    step('draw', [root / 'probe.exe', '3'], 'PASS threads=')
    sys.exit()
if mode == 'Surface':
    env = os.environ.copy()
    env['PATH'] = str(exe.parent) + ';' + env['PATH']
    env['REIMS_VGPU_WINDOW'] = '0'
    for case in ['on_vulkan_a_shown_surface_reads_its_own_pixels_after_its_index_is_placed_again', 'sv075_surface']:
        s = step(case, [root / 'surface.exe', case, '--nocapture'], '1 passed', env)
        if case == 'sv075_surface' and s.count('SV075 checked input') != 8:
            halt('surface missing')
    sys.exit()
if mode == 'WSI':
    s = step('win32', [root / 'probe.exe', 'wsi'], 'win32 present 3')
    sys.exit()
if mode in ('Firmware', 'Guest'):
    guard()

_reims_dll_path = exe.parent / 'reims_vgpu_c.dll'
_driver_version = _sguard_mod.query_nvidia_driver_version(target_gpu_uuid)
_val_fingerprint = _sguard_mod.compute_validation_fingerprint(
    gpu_uuid=target_gpu_uuid,
    driver_version=_driver_version,
    profile_path=here / 'profile.json',
    reims_dll_path=_reims_dll_path if _reims_dll_path.is_file() else None,
    manifest_path=(here / 'manifest.txt') if (here / 'manifest.txt').is_file() else None,
    core_version='v0.8.4.1',
)

if mode == 'Guest':
    ok_chk, why_chk = _sguard_mod.validate_marker_file(root / 'passed-Check.txt', _val_fingerprint)
    if not ok_chk:
        raise RuntimeError(f'Check validation marker invalid ({why_chk}). Re-run Check after GPU/driver/config/Core changes.')
    fw_marker = root / f'passed-{group}-{guest_mode}-{refresh_hz}hz.txt'
    ok_fw, why_fw = _sguard_mod.validate_marker_file(fw_marker, _val_fingerprint)
    if not ok_fw:
        raise RuntimeError(f'Firmware validation marker invalid ({why_fw}). Re-run Firmware for {guest_mode}@{refresh_hz}Hz.')

if mode in ('Check', 'Guest'):
    if not exe.is_file():
        raise RuntimeError(f'Missing QEMU binary: {exe}. Build qemu-reims-vgpu (see docs/INSTALL-AND-BUILD.md).')
    if tools_iso_enabled:
        verify_tools_iso_file()
    guest_disk = resolved_guest_disk
    def _qcow2_valid(p):
        try:
            with p.open('rb') as fh:
                return fh.read(4) == b'QFI\xfb'
        except OSError:
            return False
    has_disk = guest_disk.is_file() and _qcow2_valid(guest_disk)
    if mode == 'Guest' and not has_disk:
        raise RuntimeError(f'Guest disk not ready or invalid qcow2: {guest_disk}. Place your licensed macOS .qcow2 or configure disk_path.')
    for z in a:
        if 'file=' in z:
            path = Path(z.split('file=')[-1].split(',')[0])
            if z.startswith('id=disk,'):
                if mode == 'Check' and not has_disk:
                    continue
                if path.resolve() != guest_disk:
                    raise RuntimeError('unexpected disk path ' + z)
                continue
            if not path.is_file():
                raise RuntimeError(f'Missing required runtime image ({path}) referenced by argument: {z}')
            if path.parent.resolve() != inst.resolve() and not z.startswith('id=installer,if=none,format=raw,snapshot=on,'):
                raise RuntimeError('unexpected path ' + z)
    assert any(str(guest_disk) in z for z in a)
    if mode == 'Check':
        _sguard_mod.write_validation_marker(root / 'passed-Check.txt', run, _val_fingerprint)
        disk_note = f'ready ({guest_disk})' if has_disk else f'deferred ({guest_disk})'
        print(
            f'Verified SVMetal v0.8.4.1 config (gpu={target_gpu_name}/{target_gpu_pci}, drv={_driver_version or "N/A"}, '
            f'mode={guest_mode}@{refresh_hz}Hz/scale={guest_scale}/win={window_mode}, prio={qemu_priority}, '
            f'net={network_enabled}/{nic_model}/global_proxy={global_proxy_enabled}({global_proxy_addr or "auto"}), '
            f'clip={clipboard_enabled}, tools_iso={tools_iso_enabled}, '
            f'audio={audio_enabled}/{audio_device}/{audio_backend}/{audio_profile}/{audio_params["qemu_out_format"]}/{audio_rate}Hz'
            f'(req={audio_rate_info["requested"]},host={audio_rate_info["endpoint_name"] or "N/A"}@{audio_rate_info["endpoint_mix_rate"] or "?"}Hz)/'
            f'ring={audio_params["qemu_dsound_out_buffer_ms"]}ms/res={audio_params["qemu_dsound_reserve_ms"]}ms/in={audio_input_enabled}/diag={audio_diag_trace_enabled}, '
            f'midi={midi_enabled}:{midi_port}, share={file_share_enabled}:{file_share_port}, '
            f'drag_drop={drag_drop_enabled}({drop_target}/:{drop_port}/ui={drop_ui_enabled}), '
            f'usb_pass={usb_passthrough_enabled}({len(usb_whitelist)}), guest_disk={disk_note}); no guest start'
        )
        sys.exit()

assert mode in ('Firmware', 'Guest')

need_xhci = clipboard_enabled or (audio_enabled and audio_device == 'usb-audio') or (usb_passthrough_enabled and len(usb_whitelist) > 0)
if mode in ('Firmware', 'Headless'):
    gfx = next(x for x in a if x.startswith('reims-graphics-pci,'))
    mem_val = a[a.index('-m') + 1] if '-m' in a else '32768M'
    smp_val = a[a.index('-smp') + 1] if '-smp' in a else '8,sockets=1,cores=8,threads=1'
    shutil.copyfile(inst / 'OVMF_VARS.fd', run / 'vars.fd')
    a = a[:2] + [
        '-nodefaults', '-no-user-config',
        '-machine', 'q35,sata=off,memory-backend=ram,max-ram-below-4g=1G',
        '-object', f'memory-backend-ram,id=ram,size={mem_val},share=on',
        '-m', mem_val, '-smp', smp_val,
        '-accel', 'whpx,nested-virt=off',
        '-drive', 'if=pflash,format=raw,readonly=on,file=' + str(inst / 'OVMF_CODE.fd'),
        '-drive', 'if=pflash,format=raw,file=' + str(run / 'vars.fd'),
        '-vga', 'none', '-device', gfx, '-display', 'none', '-nic', 'none',
        '-monitor', 'none', '-qmp', 'stdio', '-msg', 'timestamp=on'
    ]
    if tools_iso_enabled:
        a.extend(['-device', 'ich9-ahci,id=sata,addr=0x2'])
    if need_xhci:
        a.extend(['-device', 'qemu-xhci,id=xhci,addr=0x5,conditional-intr-mapping=on,p2=7,p3=7'])
    assert 'qcow2' not in str(a) and '.img' not in str(a)

# Optional audio device + backend (default OFF => zero audio devices in minimal fallback)
audio_wav_path = None
if audio_enabled:
    if audio_backend == 'wav':
        audio_wav_path = run / 'qemu-audio-capture.wav'
    audiodev_arg = _audio_mod.build_qemu_audiodev_arg(
        audio_backend, audio_params, wav_path=audio_wav_path, include_input=audio_input_enabled
    )
    a.extend(['-audiodev', audiodev_arg])
    input_audiodev = 'snd0' if audio_input_enabled else 'sndin'
    if not audio_input_enabled and audio_device in ('virtio-sound', 'hybrid'):
        # Keep macOS Audio HAL happy without opening Windows Bluetooth HFP microphone
        a.extend(['-audiodev', 'none,id=sndin'])
    if audio_device == 'virtio-sound':
        a.extend([
            '-device', 'virtio-sound-pci,id=audio,audiodev=snd0,addr=0x7,streams=1',
            '-device', f'virtio-sound-pci,id=audioin,audiodev={input_audiodev},addr=0x8,streams=1,input-streams=1',
        ])
    elif audio_device == 'usb-audio':
        a.extend([
            '-device', 'usb-audio,id=usbaudio,bus=xhci.0,audiodev=snd0,multi=on',
        ])
    elif audio_device == 'hda':
        a.extend([
            '-device', 'ich9-intel-hda,id=hda,addr=0x1b',
            '-device', 'hda-duplex,bus=hda.0,audiodev=snd0',
        ])
    elif audio_device == 'hybrid':
        a.extend([
            '-device', 'virtio-sound-pci,id=audio,audiodev=snd0,addr=0x7,streams=1',
            '-device', f'virtio-sound-pci,id=audioin,audiodev={input_audiodev},addr=0x8,streams=1,input-streams=1',
            '-device', 'ich9-intel-hda,id=hda,addr=0x1b',
            '-device', 'hda-output,bus=hda.0,audiodev=snd0',
        ])
    if audio_diag_trace_enabled:
        trace_events = [
            'dsound_wave_format',
            'dsound_buffer_bytes',
            'dsound_place_out',
            'dsound_trim',
            'audio_timer_delayed',
            'virtio_snd_pcm_params',
            'virtio_snd_pcm_state',
        ]
        if audio_input_enabled:
            trace_events.append('audio_open_in')
        for ev in trace_events:
            a.extend(['-trace', ev])
else:
    assert '-audiodev' not in a

# Optional read-only companion tools ISO on SATA port 3 (never interferes with OpenCore bootindex=1)
if tools_iso_enabled:
    verify_tools_iso_file()
    a.extend([
        '-drive', f'id=svtools,if=none,media=cdrom,readonly=on,format=raw,file={tools_iso_path}',
        '-device', 'ide-cd,bus=sata.3,drive=svtools',
    ])

# Optional network: either QEMU user-mode NAT or v0.8.3 Global Transparent Proxy (svnet_tproxy over -netdev socket)
tproxy_net_port = None
tproxy_proc = None
tproxy_stop_file = None
tproxy_log_fh = None
tproxy_status_file = root / 'proxy-gw-status.json'
if network_enabled:
    idx = a.index('-nic')
    del a[idx : idx + 2]
    if global_proxy_enabled:
        s_net = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        s_net.bind(('127.0.0.1', 0))
        tproxy_net_port = s_net.getsockname()[1]
        s_net.close()
        a.extend([
            '-netdev', f'socket,id=net0,connect=127.0.0.1:{tproxy_net_port}',
            '-device', f'{nic_model},netdev=net0,id=net0,mac={mac_addr},addr=0x3',
        ])
    else:
        a.extend([
            '-netdev', 'user,id=net0,ipv6=off',
            '-device', f'{nic_model},netdev=net0,id=net0,mac={mac_addr},addr=0x3',
        ])
else:
    assert '-nic' in a and a[a.index('-nic') + 1] == 'none'
    assert '-netdev' not in a

# Optional whitelisted USB device passthrough (only explicit safe VID:PIDs; requires WinUSB/UsbDk on Windows)
if usb_passthrough_enabled and usb_whitelist:
    for i, vp in enumerate(usb_whitelist):
        vid, pid = vp.split(':')
        a.extend([
            '-device', f'usb-host,id=usbpass{i},bus=xhci.0,vendorid=0x{vid},productid=0x{pid},isobsize=32,isobufs=4',
        ])

# Optional local-only bidirectional clipboard channel (usb-serial on xhci.0)
clip_port = None
clip_proc = None
if clipboard_enabled:
    s_tmp = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    s_tmp.bind(('127.0.0.1', 0))
    clip_port = s_tmp.getsockname()[1]
    s_tmp.close()
    a.extend([
        '-chardev', f'socket,id=svclip,server=on,wait=off,host=127.0.0.1,port={clip_port}',
        '-device', 'usb-serial,id=svclipdev,bus=xhci.0,chardev=svclip,always-plugged=on,serial=SVCLIP077',
    ])

# Optional Windows -> macOS Drag-and-Drop (Reims native host_drop + SVTransfer host engine + progress UI)
drop_token = None
if drag_drop_enabled:
    drop_token = secrets.token_urlsafe(32)
    os.environ['REIMS_VGPU_WINDOW_HOST_DROP_URL'] = f'http://127.0.0.1:{drop_port}/host-drop'
    os.environ['REIMS_VGPU_WINDOW_HOST_DROP_TOKEN'] = drop_token
else:
    os.environ.pop('REIMS_VGPU_WINDOW_HOST_DROP_URL', None)
    os.environ.pop('REIMS_VGPU_WINDOW_HOST_DROP_TOKEN', None)

server = socket.socket()
server.bind(('127.0.0.1', 0))
server.listen(1)
server.settimeout(0.25)
qmp_port = server.getsockname()[1]
a[a.index('-qmp') + 1] = 'tcp:127.0.0.1:' + str(qmp_port)
cmd = [str(exe)] + [x.replace('RUNPATH', str(run)) for x in a]
for k in ('REIMS_VGPU_RECORD', 'REIMS_VGPU_TRACE'):
    os.environ.pop(k, None)
if mode == 'Firmware':
    os.environ['REIMS_VGPU_TRACE'] = str(run / 'trace.log')
    os.environ['REIMS_VGPU_RECORD'] = str(run / 'record')
assert group in ('A', 'B')
# Redact Apple SMC OSK & secret tokens before persisting cmd.json or env.txt
(run / 'cmd.json').write_text(json.dumps(_sguard_mod.redact_cmd(cmd), indent=2), encoding='utf8')
(run / 'profile-snapshot.json').write_text(json.dumps(prof, indent=2), encoding='utf8')
(run / 'env.txt').write_text(
    '\n'.join(
        _sguard_mod.redact_env_line(k, v)
        for k, v in sorted(os.environ.items())
        if k.startswith(('SV075_', 'SV077_', 'SV078_', 'SV079_', 'SV0791_', 'SV080_', 'SV083_', 'SV084_', 'SV0841_', 'SVMETAL_', 'LP_NUM', 'VK_', 'LIBVA_', 'MESA_VK', 'REIMS_VGPU'))
    ),
    encoding='utf8'
)

u = c.windll.user32
u.SetThreadDpiAwarenessContext(c.c_void_p(-4))

def modules(pid):
    k = c.WinDLL('kernel32', use_last_error=True)
    class Module(c.Structure):
        _fields_ = [('size', wt.DWORD), ('id', wt.DWORD), ('pid', wt.DWORD), ('usage', wt.DWORD), ('pu', wt.DWORD), ('addr', c.c_void_p), ('length', wt.DWORD), ('h', wt.HMODULE), ('name', wt.WCHAR * 256), ('path', wt.WCHAR * 260)]
    k.CreateToolhelp32Snapshot.restype = wt.HANDLE
    h = wt.HANDLE(k.CreateToolhelp32Snapshot(8, pid))
    try:
        m = Module()
        m.size = c.sizeof(m)
        ok = k.Module32FirstW(h, c.byref(m))
        out = []
        while ok:
            out.append(m.path)
            ok = k.Module32NextW(h, c.byref(m))
        return out
    finally:
        k.CloseHandle(h)

def window(pid):
    found = []
    @c.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
    def cb(hwnd, param):
        p = wt.DWORD()
        u.GetWindowThreadProcessId(wt.HWND(hwnd), c.byref(p))
        if p.value == pid and u.IsWindowVisible(wt.HWND(hwnd)):
            r = wt.RECT()
            b = wt.RECT()
            u.GetClientRect(wt.HWND(hwnd), c.byref(r))
            u.GetWindowRect(wt.HWND(hwnd), c.byref(b))
            found.append((r.right, r.bottom, b.right - b.left, b.bottom - b.top, u.GetDpiForWindow(wt.HWND(hwnd)), hwnd))
        return True
    u.EnumWindows(cb, 0)
    return max(found, default=None)

fault = re.compile(r'DEVICE[_ ]LOST|device .* was lost at|GPU (?:hang|timeout)|VK_TIMEOUT|command buffer.{0,80}tim(?:ed out|eout)|SV076 REJECT|host_WSI_create=.*ok=false|thread .*panicked', re.I)
wsi_re = re.compile(r'host_WSI_create=(\d+)x(\d+) ok=(true|false)')
guest_display_bad_re = re.compile(
    rf'GET_DISPLAYS display=(?!0(?:\s|$))\d+(?=\s|$)'
    rf'|GET_DISPLAYS [^\r\n]*preferred=(?!{re.escape(guest_mode)}(?:\s|$))\d+x\d+(?=\s|$)'
    rf'|GET_DISPLAYS [^\r\n]*scale120=(?!{expected_scale120}(?:\s|$))\d+(?=\s|$)'
    rf'|GET_DISPLAYS [^\r\n]*mhz=(?!{expected_mhz}(?:\s|$))\d+(?=\s|$)'
    rf'|SET_SCANOUT [^\r\n]*accepted=(?!{re.escape(guest_mode)}(?:\s|$))\d+x\d+(?=\s|$)'
    rf'|SV073 REJECT (?:scanout|present)='
    rf'|present_input=(?!{re.escape(guest_mode)}(?:\s|$))\d+x\d+(?=\s|$)'
)

stop = threading.Event()
closing = threading.Event()
shutdown = threading.Event()
screen = threading.Event()
qmp_ready = threading.Event()
qmp_replies = {}
wsi_times = collections.deque()
wsi_sizes_seen = []
guest_present_sizes = set()
guest_scanout_sizes = set()
display_perf = {
    'declared_hz': refresh_hz,
    'present_mode': None,
    'samples': 0,
    'last_guest_new_fps': None,
    'last_host_present_fps': None,
    'last_host_unique_fps': None,
    'last_dup_pct': None,
    'last_avg_ms': None,
    'last_p95_ms': None,
    'last_p99_ms': None,
    'peak_guest_new_fps': 0.0,
    'peak_host_unique_fps': 0.0,
    'total_dropped': 0,
    'total_coalesced': 0,
}
perf_re = re.compile(
    r'SV080 perf declared_hz=(\d+) guest_new_fps=([\d.]+) host_present_fps=([\d.]+) '
    r'host_unique_fps=([\d.]+) dup_pct=([\d.]+) avg_ms=([\d.]+) p95_ms=([\d.]+) p99_ms=([\d.]+) '
    r'acq_ms=([\d.]+) pres_ms=([\d.]+) dropped=(\d+) coalesced=(\d+) mode=(\S+)'
)
def track_display_perf(s):
    m = perf_re.search(s)
    if not m:
        return
    display_perf['declared_hz'] = int(m.group(1))
    gn = float(m.group(2))
    hp = float(m.group(3))
    hu = float(m.group(4))
    display_perf['samples'] += 1
    display_perf['last_guest_new_fps'] = gn
    display_perf['last_host_present_fps'] = hp
    display_perf['last_host_unique_fps'] = hu
    display_perf['last_dup_pct'] = float(m.group(5))
    display_perf['last_avg_ms'] = float(m.group(6))
    display_perf['last_p95_ms'] = float(m.group(7))
    display_perf['last_p99_ms'] = float(m.group(8))
    display_perf['last_acq_ms'] = float(m.group(9))
    display_perf['last_pres_ms'] = float(m.group(10))
    display_perf['total_dropped'] += int(m.group(11))
    display_perf['total_coalesced'] += int(m.group(12))
    display_perf['present_mode'] = m.group(13)
    if gn > display_perf['peak_guest_new_fps']:
        display_perf['peak_guest_new_fps'] = gn
    if hu > display_perf['peak_host_unique_fps']:
        display_perf['peak_host_unique_fps'] = hu
    try:
        (run / 'display-telemetry.json').write_text(json.dumps(display_perf, indent=2), encoding='utf8')
    except OSError:
        pass
audio_telemetry = {
    'dsound_buffer_bytes': None,
    'dsound_wave_format': None,
    'dsound_placements': 0,
    'dsound_gaps': 0,
    'dsound_last_reserve_bytes': None,
    'dsound_trim_buckets': 0,
    'dsound_trim_least_us': None,
    'dsound_trim_drift_mhz': None,
    'dsound_trim_offset_hz': None,
    'virtio_pcm_params': None,
    'virtio_pcm_last_state': None,
    'audio_in_opened': False,
    'audio_in_format': None,
    'audio_in_active': False,
    'audio_in_activations': 0,
    'audio_timer_delayed_count': 0,
    'audio_timer_delayed_max_ms': 0,
    'dsound_errors': 0,
    'dsound_last_error': None,
}
audio_lock = threading.Lock()
audio_dirty = False
last_audio_flush = 0.0

def track_audio_line(s):
    global audio_dirty, last_audio_flush
    changed = False
    with audio_lock:
        if 'dsound_buffer_bytes ' in s:
            m = re.search(r'caps_bytes=(\d+)', s)
            if m:
                audio_telemetry['dsound_buffer_bytes'] = int(m.group(1))
                changed = True
        elif 'dsound_wave_format ' in s:
            m = re.search(r'wFormatTag=(\d+),\s*nChannels=(\d+),\s*nSamplesPerSec=(\d+).*wBitsPerSample=(\d+)', s)
            if m:
                tag = 'f32' if int(m.group(1)) == 3 else 'pcm'
                audio_telemetry['dsound_wave_format'] = f'{m.group(3)}Hz/{m.group(2)}ch/{m.group(4)}bit({tag})'
                changed = True
        elif 'audio_timer_delayed ' in s:
            m = re.search(r'interval\s+(\d+)', s)
            audio_telemetry['audio_timer_delayed_count'] += 1
            if m:
                audio_telemetry['audio_timer_delayed_max_ms'] = max(audio_telemetry['audio_timer_delayed_max_ms'], int(m.group(1)))
            changed = True
        elif 'dsound_place_out ' in s:
            audio_telemetry['dsound_placements'] += 1
            mg = re.search(r'gaps=(\d+)', s)
            mr = re.search(r'reserve=(\d+)', s)
            if mg:
                audio_telemetry['dsound_gaps'] = max(audio_telemetry['dsound_gaps'], int(mg.group(1)))
            if mr:
                audio_telemetry['dsound_last_reserve_bytes'] = int(mr.group(1))
            changed = True
        elif 'dsound_trim ' in s:
            audio_telemetry['dsound_trim_buckets'] += 1
            ml = re.search(r'least_us=(-?\d+)', s)
            md = re.search(r'drift_mhz=(-?\d+)', s)
            mo = re.search(r'offset_hz=(-?\d+)', s)
            if ml:
                audio_telemetry['dsound_trim_least_us'] = int(ml.group(1))
            if md:
                audio_telemetry['dsound_trim_drift_mhz'] = int(md.group(1))
            if mo:
                audio_telemetry['dsound_trim_offset_hz'] = int(mo.group(1))
            changed = True
        elif 'virtio_snd_pcm_params ' in s:
            audio_telemetry['virtio_pcm_params'] = s.split('virtio_snd_pcm_params ', 1)[1].strip()
            changed = True
        elif 'virtio_snd_pcm_state ' in s:
            audio_telemetry['virtio_pcm_last_state'] = s.split('virtio_snd_pcm_state ', 1)[1].strip()
            changed = True
        elif 'audio_open_in ' in s:
            audio_telemetry['audio_in_opened'] = True
            audio_telemetry['audio_in_format'] = s.split('audio_open_in ', 1)[1].strip()[:120]
            changed = True
        elif 'audio_be_set_active_in ' in s:
            is_on = 'on=1' in s or 'on=true' in s.lower()
            audio_telemetry['audio_in_active'] = is_on
            if is_on:
                audio_telemetry['audio_in_activations'] += 1
            changed = True
        elif 'dsound:' in s and ('unavailable' in s or 'error' in s.lower() or 'recovered' in s):
            if 'unavailable' in s or 'error' in s.lower():
                audio_telemetry['dsound_errors'] += 1
            audio_telemetry['dsound_last_error'] = s[-180:]
            changed = True
        if changed:
            audio_dirty = True
            now_m = time.monotonic()
            if now_m - last_audio_flush >= 1.0:
                last_audio_flush = now_m
                audio_dirty = False
                try:
                    (run / 'audio-telemetry.json').write_text(json.dumps(audio_telemetry, indent=2), encoding='utf8')
                except OSError:
                    pass

stop_category = None
stop_reason = None
shutdown_policy = 'NORMAL'  # NORMAL | EMERGENCY_HALT | GRACEFUL_ACPI
deferred_stop_text = None
graceful_acpi_attempted = False
graceful_acpi_succeeded = False

def fail(why, category='GPU_RUNTIME_FAULT', action='EMERGENCY_HALT', write_stop=True):
    global stop_category, stop_reason, shutdown_policy, deferred_stop_text
    # Hardware/runtime emergencies ALWAYS upgrade shutdown policy even if graceful ACPI is in progress!
    if action == 'EMERGENCY_HALT':
        shutdown_policy = 'EMERGENCY_HALT'
    elif shutdown_policy == 'NORMAL':
        shutdown_policy = action
    if not stop.is_set():
        stop_category = category
        stop_reason = why
        stop.set()
        print(f'STOP [{category}/{action}] {why}')
        if write_stop:
            if action == 'GRACEFUL_ACPI':
                # Defer latching STOP.txt until AFTER the 25s ACPI grace window completes so
                # check_emergency_only() never mistakes our own non-hardware shutdown for a GPU emergency!
                deferred_stop_text = f'{run}\n[{category}] {why}'
            elif not (root / 'STOP.txt').exists():
                (root / 'STOP.txt').write_text(f'{run}\n[{category}] {why}', encoding='utf8')
    elif action == 'EMERGENCY_HALT' and write_stop and not (root / 'STOP.txt').exists():
        (root / 'STOP.txt').write_text(f'{run}\n[{category}] {why}', encoding='utf8')

def check_host_wsi(s):
    m = wsi_re.search(s)
    if not m:
        return
    w, h, ok = int(m.group(1)), int(m.group(2)), m.group(3)
    if ok != 'true':
        fail('Host WSI swapchain failed ' + s)
        return
    if not (320 <= w <= host_max_w and 200 <= h <= host_max_h):
        fail(f'Host swapchain outside safe bounds ({w}x{h} vs max {host_max_w}x{host_max_h}) ' + s)
        return
    now_m = time.monotonic()
    wsi_times.append(now_m)
    while wsi_times and now_m - wsi_times[0] > 3.0:
        wsi_times.popleft()
    if len(wsi_times) > 24:
        fail(f'Host swapchain recreate storm ({len(wsi_times)} in 3s) ' + s)
        return
    tag = f'{w}x{h}'
    if not wsi_sizes_seen or wsi_sizes_seen[-1] != tag:
        wsi_sizes_seen.append(tag)

def read(pipe, name):
    with (run / name).open('wb', buffering=0) as f:
        while True:
            try:
                line = pipe.readline()
            except ConnectionResetError:
                if name != 'qmp.log' or (not closing.is_set() and p.poll() is None and not shutdown.is_set()):
                    fail('unexpected connection reset')
                break
            if not line:
                break
            f.write(line)
            s = line.decode(errors='replace').strip()
            if name == 'qmp.log':
                if '"SHUTDOWN"' in s:
                    shutdown.set()
                if '"screen"' in s:
                    if '"error"' in s:
                        fail(s)
                    else:
                        screen.set()
                if '"QMP"' in s:
                    send('qmp_capabilities', req_id='caps')
                try:
                    msg = json.loads(s)
                    if isinstance(msg, dict) and 'id' in msg:
                        rid = msg['id']
                        qmp_replies[rid] = msg
                        if rid == 'caps':
                            qmp_ready.set()
                except Exception:
                    pass
            if guest_display_bad_re.search(s):
                fail('Guest display outside profile ' + s)
            if 'host_WSI_create=' in s:
                check_host_wsi(s)
            if name == 'qemu.log' and 'SV080 perf ' in s:
                track_display_perf(s)
            if name == 'qemu.log' and audio_enabled:
                track_audio_line(s)
            mp = re.search(r'present_input=(\d+x\d+)', s)
            if mp:
                guest_present_sizes.add(mp.group(1))
            ms = re.search(r'SET_SCANOUT .*accepted=(\d+x\d+)', s)
            if ms:
                guest_scanout_sizes.add(ms.group(1))
            if fault.search(s) or re.search(rf'SV075 STOP|amdvlk|amd_vk|vulkan_lvp|vulkan_dzn|Using "(?!{re.escape(target_gpu_name)}).*with driver:', s, re.I):
                fail(s)
            if 'graphics::vaapi: hardware video:' in s and 'no VA-API' not in s and 'disabled' not in s:
                fail(s)
            if 'SV076' in s or 'SV073' in s or 'SV075' in s or 'SV077' in s or 'SV079' in s or 'SV080' in s or 'host-drop' in s or 'hardware video:' in s:
                with (run / 'timeline.txt').open('a', encoding='utf8') as timeline:
                    print(datetime.now().isoformat(), s, file=timeline)
                if 'frame=' not in s:
                    print(s[:240])

sock = None
def send(op, req_id=None, arguments=None):
    if sock:
        payload = {'execute': op}
        if arguments is not None:
            payload['arguments'] = arguments
        if req_id is not None:
            payload['id'] = req_id
        try:
            sock.sendall((json.dumps(payload) + '\n').encode())
        except OSError:
            pass

# Start SVNet Transparent Proxy Gateway BEFORE QEMU when network + global_proxy are enabled
watcher_pid = os.getpid()
tproxy_ready_snapshot = None
if network_enabled and global_proxy_enabled:
    tproxy_exe = root / 'svnet_tproxy.exe'
    if not tproxy_exe.is_file():
        raise RuntimeError(
            f'Missing global transparent proxy binary: {tproxy_exe}. '
            f'Build via core/services/netproxy/Build-NetProxy.ps1 or disable global_proxy.'
        )
    tproxy_stop_file = run / 'svnet_tproxy.stop'
    try:
        tproxy_status_file.unlink(missing_ok=True)
    except OSError:
        pass
    tp_cmd = [
        str(tproxy_exe),
        '--listen', f'127.0.0.1:{tproxy_net_port}',
        '--status-file', str(tproxy_status_file),
        '--stop-file', str(tproxy_stop_file),
        '--parent-pid', str(watcher_pid),
    ]
    if global_proxy_addr:
        tp_cmd.extend(['--proxies', global_proxy_addr])
    tproxy_log_fh = (run / 'netproxy.log').open('wb')
    tproxy_proc = sp.Popen(
        tp_cmd,
        stdin=sp.DEVNULL,
        stdout=tproxy_log_fh,
        stderr=sp.STDOUT,
        creationflags=sp.CREATE_NO_WINDOW,
    )
    tp_deadline = time.monotonic() + 5.0
    tp_expected_listen = f'127.0.0.1:{tproxy_net_port}'
    while time.monotonic() < tp_deadline:
        if tproxy_proc.poll() is not None:
            tproxy_log_fh.close()
            tproxy_log_fh = None
            raise RuntimeError(f'svnet_tproxy exited prematurely (rc={tproxy_proc.returncode}); see {run / "netproxy.log"}')
        if tproxy_status_file.is_file():
            try:
                st_obj = json.loads(tproxy_status_file.read_text(encoding='utf-8'))
                if st_obj.get('pid') == tproxy_proc.pid and st_obj.get('listen_addr') == tp_expected_listen:
                    tproxy_ready_snapshot = st_obj
                    break
            except Exception:
                pass
        time.sleep(0.08)
    if tproxy_ready_snapshot is None:
        stop_helper(tproxy_proc, tproxy_stop_file)
        if tproxy_log_fh is not None:
            tproxy_log_fh.close()
            tproxy_log_fh = None
        raise RuntimeError(f'svnet_tproxy failed readiness check on {tp_expected_listen}; see {run / "netproxy.log"}')
    print(
        f'SV083 svnet_tproxy PID {tproxy_proc.pid} READY on {tp_expected_listen} '
        f'state={tproxy_ready_snapshot.get("state")} active_proxy={tproxy_ready_snapshot.get("active_proxy") or "none"} '
        f'(fail_closed=true)'
    )

# Start SVTransfer host service BEFORE QEMU so host-drop endpoint is ready immediately
transfer_proc = None
transfer_stop_file = None
transfer_ui_proc = None
transfer_ui_stop_file = None
drop_health_verified = False
if drag_drop_enabled:
    t_script = core_root / 'services' / 'transfer' / 'svtransfer_host.py'
    transfer_stop_file = run / 'svtransfer.stop'
    t_env = os.environ.copy()
    t_env['SV0791_TRANSFER_TOKEN'] = drop_token
    transfer_proc = sp.Popen(
        [
            sys.executable, '-I', '-u', str(t_script),
            '--host', '127.0.0.1', '--port', str(drop_port),
            '--target', drop_target,
            '--log', str(run / 'transfer.log'),
            '--stop-file', str(transfer_stop_file),
            '--parent-pid', str(watcher_pid),
            '--session-id', run.name,
        ],
        env=t_env,
        creationflags=sp.CREATE_NO_WINDOW,
    )
    # Actively verify exclusive ownership of 127.0.0.1:<drop_port> by THIS session_id BEFORE starting QEMU!
    h_deadline = time.monotonic() + 4.0
    last_h_err = 'timeout'
    while time.monotonic() < h_deadline:
        if transfer_proc.poll() is not None:
            stop_helper(tproxy_proc, tproxy_stop_file)
            raise RuntimeError(
                f'SVTransfer failed to bind 127.0.0.1:{drop_port} (rc={transfer_proc.returncode}). '
                f'Check if another process occupies port {drop_port}; see {run / "transfer.log"}'
            )
        try:
            with urllib.request.urlopen(f'http://127.0.0.1:{drop_port}/api/health', timeout=0.6) as resp:
                h_obj = json.loads(resp.read().decode('utf-8'))
                if h_obj.get('ok') and h_obj.get('session_id') == run.name:
                    drop_health_verified = True
                    break
                last_h_err = f'port {drop_port} answered with mismatched session_id={h_obj.get("session_id")} (pid={h_obj.get("pid")})'
        except Exception as exc:
            last_h_err = str(exc)
        time.sleep(0.1)
    if not drop_health_verified:
        stop_helper(transfer_proc, transfer_stop_file)
        stop_helper(tproxy_proc, tproxy_stop_file)
        raise RuntimeError(f'SVTransfer readiness verification failed on 127.0.0.1:{drop_port}: {last_h_err}')
    print(f'SV081 SVTransfer engine PID {transfer_proc.pid} VERIFIED exclusive on http://127.0.0.1:{drop_port} session={run.name} target={drop_target}')
    if drop_ui_enabled:
        ui_script = core_root / 'services' / 'transfer' / 'svtransfer_ui.py'
        transfer_ui_stop_file = run / 'svtransfer_ui.stop'
        transfer_ui_proc = sp.Popen(
            [
                sys.executable, '-I', '-u', str(ui_script),
                '--url', f'http://127.0.0.1:{drop_port}',
                '--stop-file', str(transfer_ui_stop_file),
                '--parent-pid', str(watcher_pid),
            ],
            creationflags=sp.CREATE_NO_WINDOW,
        )
        print(f'SV081 SVTransfer progress UI PID {transfer_ui_proc.pid} (auto-popup on drop)')

# Atomic exclusive lockfile on shared/daily guest disk (O_CREAT | O_EXCL + PID/start_filetime stale verification)
disk_lock_path = None
disk_lock_payload = None
if mode == 'Guest':
    disk_lock_path = Path(str(resolved_guest_disk) + '.svmetal.lock')
    disk_lock_payload = _sguard_mod.acquire_disk_lock(
        disk_lock_path,
        owner_pid=os.getpid(),
        session_id=run.name,
        run_dir=run,
        core_version='v0.8.4.1',
    )

power_guard = _power_mod.HostPowerGuard(f'SVMetal Core v0.8.4.1 {mode} active (screen-off and lock allowed)')
power_status = power_guard.acquire()
power_release_status = None
print(
    f"SV082 power_guard active={power_status['active']} "
    f"system_req={power_status['system_required']} "
    f"modern_standby_exec_req={power_status['execution_required_modern_standby']} "
    f"allow_screen_off_and_lock={power_status['allow_screen_off_and_lock']}"
)
with (run / 'timeline.txt').open('a', encoding='utf8') as tl:
    print(datetime.now().isoformat(), 'SV082 power_guard', json.dumps(power_status), file=tl)

guard_tracker = _mguard_mod.MonotonicGuardTracker(
    stop_file=root / 'STOP.txt',
    guard_file=root / 'guard.alive',
    alert_file=run / 'ALERT',
    heartbeat_timeout_sec=HEARTBEAT_TIMEOUT_SEC,
    delay_warn_sec=HEARTBEAT_DELAY_WARN_SEC,
)

start = time.monotonic()
epoch = int(time.time())
(run / 'epoch.txt').write_text(str(epoch), encoding='utf8')
qemu_cflags = ABOVE_NORMAL_PRIORITY_CLASS if qemu_priority == 'above_normal' else 0
p = sp.Popen(cmd, stdin=sp.DEVNULL, stdout=sp.PIPE, stderr=sp.PIPE, bufsize=-1, creationflags=qemu_cflags)
print(
    f'QEMU PID {p.pid} priority={qemu_priority} '
    f'audio_profile={audio_profile} audio_format={audio_params["qemu_out_format"]} '
    f'audio_rate={audio_rate}Hz (req={audio_rate_info["requested"]}, host_endpoint={audio_rate_info["endpoint_name"]}@{audio_rate_info["endpoint_mix_rate"]}Hz)'
)
with (run / 'timeline.txt').open('a', encoding='utf8') as tl:
    print(datetime.now().isoformat(), 'SV0841 audio_config', json.dumps({'priority': qemu_priority, 'rate_info': audio_rate_info, 'params': audio_params}), file=tl)
active_session_path = root / 'active-session.json'
_sguard_mod.write_active_session(
    active_session_path,
    session_id=run.name,
    mode=mode,
    core_id='v0.8.4.1',
    qemu_pid=p.pid,
    watcher_pid=watcher_pid,
    qmp_port=qmp_port,
    disk_path=resolved_guest_disk,
    run_dir=run,
)
if disk_lock_path is not None and disk_lock_payload is not None:
    _sguard_mod.update_disk_lock_qemu(disk_lock_path, disk_lock_payload, p.pid)

clip_stop_file = None
if clip_port is not None:
    clip_script = core_root / 'services' / 'clipboard' / 'svclip_host.py'
    clip_stop_file = run / 'svclip.stop'
    clip_proc = sp.Popen(
        [sys.executable, '-I', '-u', str(clip_script), '--host', '127.0.0.1', '--port', str(clip_port), '--log', str(run / 'clipboard.log'), '--stop-file', str(clip_stop_file), '--parent-pid', str(watcher_pid)],
        creationflags=sp.CREATE_NO_WINDOW,
    )
    print(f'SV081 clipboard bridge PID {clip_proc.pid} on 127.0.0.1:{clip_port}')

midi_proc = None
midi_stop_file = None
if midi_enabled:
    midi_script = core_root / 'services' / 'midi' / 'svmidi_host.py'
    midi_stop_file = run / 'svmidi.stop'
    midi_proc = sp.Popen(
        [sys.executable, '-I', '-u', str(midi_script), '--host', '127.0.0.1', '--port', str(midi_port), '--log', str(run / 'midi.log'), '--stop-file', str(midi_stop_file), '--parent-pid', str(watcher_pid)],
        creationflags=sp.CREATE_NO_WINDOW,
    )
    print(f'SV081 RTP-MIDI bridge PID {midi_proc.pid} on 127.0.0.1:{midi_port}/{midi_port+1}')

share_proc = None
share_stop_file = None
if file_share_enabled:
    share_script = core_root / 'services' / 'share' / 'svshare_host.py'
    share_stop_file = run / 'svshare.stop'
    share_root = core_root / 'shared'
    share_root.mkdir(parents=True, exist_ok=True)
    share_proc = sp.Popen(
        [sys.executable, '-I', '-u', str(share_script), '--host', '127.0.0.1', '--port', str(file_share_port), '--root', str(share_root), '--log', str(run / 'share.log'), '--stop-file', str(share_stop_file), '--parent-pid', str(watcher_pid)],
        creationflags=sp.CREATE_NO_WINDOW,
    )
    print(f'SV081 WebDAV file share PID {share_proc.pid} on http://127.0.0.1:{file_share_port} root={share_root}')

events = [str(Path(os.environ['SystemRoot']) / 'System32/WindowsPowerShell/v1.0/powershell.exe'), '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', str(here / 'events.ps1'), str(run), str(epoch)]
observer = sp.Popen(events + [str(p.pid)], creationflags=sp.CREATE_NO_WINDOW)
threads = [threading.Thread(target=read, args=(pipe, name), daemon=True) for pipe, name in [(p.stderr, 'qemu.log'), (p.stdout, 'stdout.log')]]
for t in threads:
    t.start()

qmp_probed = False
try:
    with (run / 'window.csv').open('w', buffering=1) as f:
        print('time,clientW,clientH,outerW,outerH,dpi,hwnd', file=f)
        last = None
        verified = False
        lastmod = 0
        have = False
        sample = 0
        while p.poll() is None and not stop.is_set():
            now = time.monotonic()
            if sock is None:
                try:
                    sock, _ = server.accept()
                    server.close()
                    sock.settimeout(None)
                    threads.append(threading.Thread(target=read, args=(sock.makefile('rb'), 'qmp.log'), daemon=True))
                    threads[-1].start()
                except socket.timeout:
                    if now - start > 12:
                        fail('No local QMP')
                    continue
            if mode == 'Firmware' and qmp_ready.is_set() and not qmp_probed and (now - start) >= 3.0:
                qmp_probed = True
                send('query-pci', req_id='pci')
                send('query-block', req_id='block')
                send('query-chardev', req_id='chardev')
                send('human-monitor-command', req_id='usb', arguments={'command-line': 'info usb'})
            if mode == 'Control' and now - start >= 2:
                break
            if mode in ('Firmware', 'Headless') and now - start >= 8:
                break
            ev = guard_tracker.evaluate(observer_returncode=observer.poll())
            if ev.delay_warning:
                print(ev.delay_warning)
                with (run / 'timeline.txt').open('a', encoding='utf8') as tl:
                    print(datetime.now().isoformat(), ev.delay_warning, file=tl)
            if not ev.ok:
                fail(ev.reason, category=ev.category, action=ev.action, write_stop=ev.write_stop_file)
                break
            if now - lastmod > 0.5:
                lastmod = now
                mods = modules(p.pid)
                if mods:
                    have = any(Path(z) == Path(os.environ['VK_DRIVER_FILES']).parent / 'nvoglv64.dll' for z in mods)
                    with (run / 'modules.txt').open('a', encoding='utf8') as log:
                        for z in mods:
                            if re.search('vulkan|amdvlk|nvoglv|nv-vk|amd_vk|reims_vgpu', Path(z).name, re.I):
                                print(datetime.now().isoformat(), z, file=log)
                                if re.search('amdvlk|amd_vk|vulkan_lvp|vulkan_dzn', Path(z).name, re.I):
                                    fail('ICD violation ' + z)
                    if verified and not have and not shutdown.is_set() and p.poll() is None:
                        fail('NVIDIA module disappeared')
            if now - start > 6 and not verified and not shutdown.is_set():
                evidence = (run / 'qemu.log').read_text(errors='replace')
                expected_sel = f'SV076 selected_gpu={target_gpu_pci}' if target_gpu_pci else 'SV076 selected_gpu='
                verified = have and all(m in evidence for m in (expected_sel, 'nvoglv64.dll', 'VA-API=off'))
                if not verified:
                    fail('QEMU 5060Ti verification missing')
                    break
            w = window(p.pid)
            if w and (w != last or now - sample >= 5):
                last = w
                sample = now
                print(datetime.now().isoformat(), *w, sep=',', file=f)
            stop.wait(.18)
except KeyboardInterrupt:
    fail('manual emergency stop', category='MANUAL_STOP', action='EMERGENCY_HALT', write_stop=True)
finally:
    closing.set()
    stop_helper(transfer_ui_proc, transfer_ui_stop_file)
    stop_helper(transfer_proc, transfer_stop_file)
    stop_helper(clip_proc, clip_stop_file)
    stop_helper(midi_proc, midi_stop_file)
    stop_helper(share_proc, share_stop_file)
    if p.poll() is None:
        if shutdown_policy == 'GRACEFUL_ACPI' and mode == 'Guest' and qmp_ready.is_set():
            graceful_acpi_attempted = True
            msg_acpi = f'SV082 initiating graceful ACPI system_powerdown (grace={ACPI_GRACE_SEC:.0f}s, reason={stop_category})'
            print(msg_acpi)
            with (run / 'timeline.txt').open('a', encoding='utf8') as tl:
                print(datetime.now().isoformat(), msg_acpi, file=tl)
            send('system_powerdown')
            grace_deadline = time.monotonic() + ACPI_GRACE_SEC
            while p.poll() is None and time.monotonic() < grace_deadline:
                if shutdown.is_set():
                    try:
                        p.wait(timeout=3)
                    except sp.TimeoutExpired:
                        pass
                    break
                # Abort graceful wait immediately if a real hardware/event emergency fires!
                emerg = guard_tracker.check_emergency_only()
                if emerg is not None or shutdown_policy == 'EMERGENCY_HALT':
                    why_em = emerg.reason if emerg is not None else (stop_reason or 'hardware emergency')
                    print(f'SV082 EMERGENCY interrupt during ACPI grace: {why_em}')
                    shutdown_policy = 'EMERGENCY_HALT'
                    break
                time.sleep(0.2)
            if p.poll() is not None:
                graceful_acpi_succeeded = True
                print('SV082 graceful ACPI shutdown completed cleanly')
        if p.poll() is None:
            send('quit')
            try:
                p.wait(timeout=3)
            except sp.TimeoutExpired:
                fail('QMP exit timeout', category='QMP_EXIT_TIMEOUT', action='EMERGENCY_HALT', write_stop=True)
                p.kill()
                p.wait()
    power_release_status = power_guard.release()
    tproxy_final_snapshot = None
    if tproxy_proc is not None:
        if tproxy_status_file.is_file():
            try:
                tproxy_final_snapshot = json.loads(tproxy_status_file.read_text(encoding='utf-8'))
            except Exception:
                pass
        stop_helper(tproxy_proc, tproxy_stop_file)
        if tproxy_log_fh is not None:
            try:
                tproxy_log_fh.close()
            except Exception:
                pass
        if tproxy_status_file.is_file():
            try:
                shutil.copyfile(tproxy_status_file, run / 'proxy-gw-status.json')
            except OSError:
                pass
            try:
                tproxy_status_file.unlink(missing_ok=True)
            except OSError:
                pass
    if deferred_stop_text and not (root / 'STOP.txt').exists():
        try:
            (root / 'STOP.txt').write_text(deferred_stop_text, encoding='utf8')
        except OSError:
            pass
    for t in threads:
        t.join(2)
    try:
        if observer.poll() is None:
            observer.wait(timeout=4)
    except Exception:
        try:
            observer.terminate()
        except Exception:
            pass
    try:
        active_session_path.unlink(missing_ok=True)
    except OSError:
        pass
    if disk_lock_path is not None:
        try:
            disk_lock_path.unlink(missing_ok=True)
        except OSError:
            pass
    elapsed = time.monotonic() - start
    (run / 'exit.txt').write_text(str(p.returncode) + ' seconds=' + str(elapsed), encoding='utf8')
    if qmp_replies:
        (run / 'qmp-devices.json').write_text(json.dumps(qmp_replies, indent=2), encoding='utf8')
    summary = {
        'mode': mode,
        'group': group,
        'guest_configured_mode': guest_mode,
        'guest_configured_refresh_hz': refresh_hz,
        'guest_window_mode': window_mode,
        'guest_scale120': expected_scale120,
        'guest_disk_path': str(resolved_guest_disk),
        'display_perf': display_perf,
        'guest_scanout_sizes_observed': sorted(guest_scanout_sizes),
        'guest_present_input_sizes_observed': sorted(guest_present_sizes),
        'host_swapchain_sizes_sequence': wsi_sizes_seen,
        'network_enabled': network_enabled,
        'global_proxy_enabled': global_proxy_enabled if network_enabled else False,
        'global_proxy_addr': global_proxy_addr if (network_enabled and global_proxy_enabled) else None,
        'global_proxy_final_status': tproxy_final_snapshot,
        'nic_model': nic_model if network_enabled else None,
        'mac': mac_addr if network_enabled else None,
        'tools_iso_enabled': tools_iso_enabled,
        'clipboard_enabled': clipboard_enabled,
        'audio_enabled': audio_enabled,
        'audio_backend': audio_backend if audio_enabled else None,
        'audio_device': audio_device if audio_enabled else None,
        'audio_profile': audio_profile if audio_enabled else None,
        'audio_format': audio_params['qemu_out_format'] if audio_enabled else None,
        'audio_sample_rate': audio_rate if audio_enabled else None,
        'audio_sample_rate_requested': audio_rate_info['requested'] if audio_enabled else None,
        'audio_host_endpoint': audio_rate_info['endpoint_name'] if audio_enabled else None,
        'audio_host_mix_rate': audio_rate_info['endpoint_mix_rate'] if audio_enabled else None,
        'audio_buffer_samples': audio_buf if audio_enabled else None,
        'audio_input_enabled': audio_input_enabled if audio_enabled else False,
        'audio_diag_trace_enabled': audio_diag_trace_enabled if audio_enabled else False,
        'audio_dsound_out_buffer_ms': audio_params['qemu_dsound_out_buffer_ms'] if audio_enabled else None,
        'audio_dsound_reserve_ms': audio_params['qemu_dsound_reserve_ms'] if audio_enabled else None,
        'audio_dsound_in_buffer_ms': audio_params['qemu_dsound_in_buffer_ms'] if (audio_enabled and audio_input_enabled) else None,
        'audio_theoretical_one_block_ms': audio_params['theoretical_one_block_ms'] if audio_enabled else None,
        'audio_telemetry': audio_telemetry if audio_enabled else None,
        'qemu_priority': qemu_priority,
        'midi_enabled': midi_enabled,
        'midi_port': midi_port if midi_enabled else None,
        'file_share_enabled': file_share_enabled,
        'file_share_port': file_share_port if file_share_enabled else None,
        'drag_drop_enabled': drag_drop_enabled,
        'drop_health_verified': drop_health_verified,
        'drop_target': drop_target if drag_drop_enabled else None,
        'drop_port': drop_port if drag_drop_enabled else None,
        'drop_ui_enabled': drop_ui_enabled if drag_drop_enabled else False,
        'usb_passthrough_enabled': usb_passthrough_enabled,
        'usb_whitelist': usb_whitelist if usb_passthrough_enabled else [],
        'core_version': 'v0.8.4.1',
        'power_guard_acquired': power_status,
        'power_guard_released': power_release_status,
        'monitor_heartbeat_timeout_sec': HEARTBEAT_TIMEOUT_SEC,
        'monitor_max_delay_sec': round(guard_tracker.max_observed_delay_sec, 3),
        'monitor_delay_warn_count': guard_tracker.delay_warn_count,
        'stop_category': stop_category,
        'stop_reason': stop_reason,
        'shutdown_policy': shutdown_policy,
        'graceful_acpi_attempted': graceful_acpi_attempted,
        'graceful_acpi_succeeded': graceful_acpi_succeeded,
        'elapsed_seconds': round(elapsed, 3),
        'returncode': p.returncode,
        'stopped': stop.is_set(),
    }
    (run / 'session-summary.json').write_text(json.dumps(summary, indent=2), encoding='utf8')
    print('Exit', p.returncode, run)
    if mode in ('Headless', 'Firmware') and not stop.is_set():
        evidence = (run / 'qemu.log').read_text(errors='replace')
        expected_sel = f'SV076 selected_gpu={target_gpu_pci}' if target_gpu_pci else 'SV076 selected_gpu='
        markers = [
            expected_sel,
            'nvoglv64.dll',
            f'modes=1 preferred={guest_mode} scale120={expected_scale120} mhz={expected_mhz}',
            'VA-API=off',
            'ok=true',
            'host_drawable=',
        ]
        if group == 'B':
            markers.extend(['SV075 done', 'serial=true', 'SV075 copy request='])
        for m in markers:
            if m not in evidence:
                fail('Missing evidence ' + m)
    sp.run(events, creationflags=sp.CREATE_NO_WINDOW, timeout=20)
    if (run / 'ALERT').exists():
        fail('Windows fault evidence')

if p.returncode:
    fail('QEMU exit ' + str(p.returncode))
if stop.is_set():
    sys.exit(1)

if mode == 'Guest':
    evidence = (run / 'qemu.log').read_text(errors='replace')
    required = [
        f'modes=1 preferred={guest_mode} scale120={expected_scale120} mhz={expected_mhz}',
        f'accepted={guest_mode}',
        'host_WSI_create=',
        'ok=true',
        'NVDEC=off',
    ]
    if group == 'B':
        required += ['serial=true', 'SV075 done', 'SV075 copy request=']
    if not verified or any(m not in evidence for m in required):
        raise RuntimeError('Guest profile not verified; inspect logs')
if mode == 'Firmware' and verified:
    _sguard_mod.write_validation_marker(root / f'passed-{group}.txt', run, _val_fingerprint)
    _sguard_mod.write_validation_marker(root / f'passed-{group}-{guest_mode}.txt', run, _val_fingerprint)
    _sguard_mod.write_validation_marker(root / f'passed-{group}-{guest_mode}-{refresh_hz}hz.txt', run, _val_fingerprint)
