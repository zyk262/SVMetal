# SVMetal Manager (`v0.2.4`)

**SVMetal Manager** is an independent, MIT-licensed native Windows desktop management application (**C# WPF, .NET Framework 4.8**) for **SVMetal Core**.

## Key Properties

- **License**: [MIT License](LICENSE) — written cleanly in C# WPF with zero GPL/LGPL linking or embedded upstream virtualization code (interacts with Core strictly via process launch, JSON files, QMP sockets, and loopback HTTP).
- **Zero NuGet Dependencies**: Builds directly against Windows built-in `.NET Framework 4.8` assemblies using Roslyn (`csc.exe`).
- **13 Navigation Pages**: Overview, VM Config, Guest Enhancements, Live Monitoring, Graphics Diagnostics, Audio Diagnostics, Network Management, File Transfer Center, Disk Management, Version Management, Log Center, Security Center, and System Settings.
- **Built-In Guest Enhancement Component (`guest-agent/`)**: Authenticated (`X-SVMetal-Token`) loopback-only (`127.0.0.1:18095`) hub with strict command whitelisting (no arbitrary remote shell execution).

## Build & Self-Test

```powershell
# Compile manager\releases\v0.2.4\SVMetalManager.exe
powershell -ExecutionPolicy Bypass -File .\manager\source\Build-Manager.ps1 -Version 0.2.4

# Run headless security & protocol self-test
.\manager\releases\v0.2.4\SVMetalManager.exe --hub-self-test

# Run 13-page GUI & DPI smoke test
.\manager\releases\v0.2.4\SVMetalManager.exe --smoke-test
```

## Configuration

Copy `manager/configs/manager.example.json` to `manager/configs/manager.json` (or let Manager create it on first run). `manager.json` and `*.token` are gitignored so personal settings and tokens are never committed.
