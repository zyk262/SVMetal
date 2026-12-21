# SVMetal v0.7.9.1 — Windows → macOS 文件拖拽传输架构与使用说明

## 一、设计原则与范围

- **方向**：仅支持 Windows 宿主向 macOS 虚拟机窗口直接拖放文件与文件夹（反向拖拽、文件剪贴板、直接拖入 Logic Pro 音轨等留待后续版本）。
- **零侵入图形与音频**：复用 Reims `reims-vgpu-window` 已内置的异步 `host_drop` 通道（`REIMS_VGPU_WINDOW_HOST_DROP_URL` + 每次会话随机 256-bit Bearer Token），不阻塞 SDL3 事件线程、Vulkan 渲染线程或音频线程；进度提示使用独立宿主状态窗口 `svtransfer_ui.py`。
- **零驱动与零公网暴露**：复用 QEMU 用户态 NAT（`10.0.2.2:18090` → 宿主 `127.0.0.1:18090`），不修改 Windows 防火墙、不启用系统 SMB、不关闭 macOS SIP、不依赖 Xcode Command Line Tools。

## 二、SDL3 Windows 拖放实测结论

实测 SVMetal 内置 `SDL3.dll`（3.4.18）在 Windows 11 上：
1. `SDL_CreateWindow` 自动注册标准 Windows **OLE `IDropTarget`**（窗口属性 `OleDropTargetInterface` 非空）。
2. 资源管理器/桌面拖放触发完整四事件：`SDL_EVENT_DROP_BEGIN` → `SDL_EVENT_DROP_POSITION` → `SDL_EVENT_DROP_FILE`（UTF-16LE 转 UTF-8，无损支持中文与 Emoji）→ `SDL_EVENT_DROP_COMPLETE`。
3. SVMetal 坚持以 **Medium Integrity（普通权限，`S-1-16-8192`）** 运行 QEMU，与 `explorer.exe` 权限层级一致，Windows UIPI 不拦截拖放消息。

## 三、安全与完整性保障

- **严格授权白名单**：每次拖放生成独立 `task_id` 与 30 分钟 TTL；客体仅能按 `(task_id, index)` 拉取用户主动拖入的项，无法访问宿主其他任意路径。
- **符号链接与重解析点拦截**：宿主扫描与流式读取前双重检测 `FILE_ATTRIBUTE_REPARSE_POINT` 与 `is_symlink()`，拒绝符号链接、NTFS Junction 与目录穿越。
- **零全量内存加载**：宿主与客体均采用 512 KiB–1 MiB 流式分块读写与流式 SHA-256，支持 1 GB+ 音源与 `.logicx` 工程包。
- **原子提交与不覆盖**：客体先写入同卷隐藏暂存目录的 `.svpart` 临时文件，全部 SHA-256 通过后原子重命名提交，同名自动追加 `(1)`、`(2)`，文件权限设为 `0644`（永不自动执行），永不删除宿主源文件。
- **macOS 隐私权限兼容**：默认保存至 `~/Desktop`（可配置 `desktop` / `downloads` / `dedicated`）；若 macOS TCC 限制桌面写入，不绕过系统安全，自动提示权限设置并安全回退至 `~/SVMetal-Drops`。

## 四、启用与使用步骤

1. 在 Windows 启动器启用拖拽（需配合 `-Network on` 供客体访问 `10.0.2.2:18090`，首次安装代理时同时挂载 `-ToolsIso on`）：
   ```powershell
   .\Switch-Profile.ps1 -Network on -ToolsIso on -DragDrop on -DropTarget desktop
   ```
2. 首次在 macOS 客体终端安装零依赖接收代理（开机自动运行，与 `SVClipAgent` 兼容）：
   ```bash
   bash /Volumes/SVMETAL_TOOLS/transfer/install-svdrop.sh
   ```
3. 直接从 Windows 桌面或资源管理器拖拽单文件、多文件或整个文件夹（含 `.logicx`）到 macOS 虚拟机窗口松手，宿主独立进度窗自动弹出显示文件名、数量、进度、速度、ETA、取消与重试。
4. 随时可通过 `.\Switch-Profile.ps1 -DragDrop off` 单独关闭，或通过 `.\Rollback-720p.cmd` 一键回到最小安全 720p 配置。
