# macOS Licensing & Non-Redistribution Notice

## 1. No Apple Software or Keys Included

SVMetal is an open-source orchestration, stability monitoring, and management project for Windows virtualization stacks (`QEMU` + `WHPX` + `Reims vGPU` + `Metal2Vulkan`).

This repository and its releases **DO NOT** contain, host, link to, or redistribute:
- Any macOS installer image, IPSW, DMG, ISO, or virtual disk (`.qcow2`, `.img`, `.vmdk`);
- Any Apple firmware, ROM, binary, kext, or proprietary driver;
- Any Apple SMC OSK key string or SMBIOS serial numbers;
- Any mechanism to bypass Apple licensing, SIP (System Integrity Protection), Gatekeeper, or macOS privacy controls.

## 2. User Responsibility Under the Apple macOS SLA

Apple's macOS Software License Agreement (SLA) restricts the installation and use of macOS to Apple-branded hardware and specifies permitted virtualization terms.

**Users are solely responsible** for ensuring that any acquisition, installation, configuration, and execution of macOS (including obtaining macOS media, OpenCore configuration, and any required SMC parameters) complies with Apple's Software License Agreement and all applicable laws in their jurisdiction.

SVMetal Core intentionally **never** downloads macOS automatically, **never** embeds Apple proprietary keys, and **never** automatically boots a macOS guest during installation or automated testing.
