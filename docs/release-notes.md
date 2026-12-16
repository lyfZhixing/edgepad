## EdgePad v1.9.0

本版本新增实验性场景模式——**全屏绝对映射触控（类灵犀悬浮触控 · `PT_TOUCH` 虚拟触屏）**，将 Windows 精密触控板 1:1 绝对映射到屏幕或当前活动窗口，带来接近平板/触屏的多指交互体验；未开启时对原有全部功能零影响。

### 新增实验性功能

- **全屏绝对映射触控（`AbsoluteTouchMode` / `TouchInjector`）**：
  - 基于 Win32 `CreateSyntheticPointerDevice` + `InjectSyntheticPointerInput` 注入原生 `PT_TOUCH` 多点触控（独立高优先级后台线程、`≥0.2ms` 节流保护、虚拟桌面边界 Clamp）。
  - **纯电容触屏语义**：单指轻点即左键、单指滑动即原生惯性滚屏/拖拽、长按呼出系统右键菜单、双指捏合缩放与旋转、多指并发独立触控。
  - **盲触精度补偿**：支持**当前屏幕 / 主屏幕 / 当前活动窗口（`DWMWA_EXTENDED_FRAME_BOUNDS`）**三种映射目标、四周 0%~10% 安全外延 Padding、`OneEuroFilter` 自适应防抖（低速稳、高速跟手）、HID `Confidence` 硬件防误触与多显示器负坐标/`PerMonitorV2` DPI 精准对齐。
  - **桌面高频手势增强**：支持**双指轻点快捷右键**与**单指双击按住框选拖拽（Tap-and-Drag）**。
  - **透明视觉闭环浮窗（`AbsoluteTouchOverlay`）**：全屏鼠标穿透浮窗按需绘制多指半透明光斑、250ms 淡出轨迹拖尾与活动窗口映射虚线框，静止时 0% CPU。
  - **原生光标隔离与外接鼠标放行（`ClickSuppressor` / `TouchpadSource`）**：活跃期拦截触控板原生光标位移、点击与纵横滚轮，同时精准放行 `PT_TOUCH` 提升的传统鼠标事件与外接物理鼠标（`RAWMOUSE`）。
  - **多重安全逃生与防幽灵触点**：全局一键开关/逃生热键 **`Ctrl+Alt+T`**、托盘与导航栏快捷切换、锁屏自动退出、400ms 断流看门狗，退出或异常时强制补发 `POINTER_FLAG_UP | POINTER_FLAG_CANCELED`。

### 自检与稳定性

- `Release x64` 编译 0 警告 0 错误，全量自检通过：**`--selftest` 163/163**（新增 4 项 `PT_TOUCH` 结构体布局、负坐标/Padding 映射、One Euro Filter 与多指状态机/超时取消自检）。

### 下载

- 下载下方 `EdgePad.exe`（Windows x64 单文件自包含版，约 __SIZE__ MB，免安装、自带 .NET 运行时），双击即用。
- 首次运行 Windows 可能提示“未知发布者”，选「更多信息 → 仍要运行」。
- v1.8.0 / v1.7.0 / v1.6.x / v1.5.x / v1.4.0 / v1.3.0 / v1.2.0 用户可以直接在应用内右下角「检查更新」升级；更早版本需要手动下载这一版。

`SHA256`: `__SHA256__`
