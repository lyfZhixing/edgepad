## EdgePad v1.9.2

本版本彻底修复部分环境下热键录制无响应（包括 `Alt + 方向键`、`Ctrl + A` 乃至 `Esc` 无法取消）的问题。

### 问题修复

- **彻底修复手势设置与圆盘菜单的热键录制无响应问题**：
  - 修复 `ActionDialog` 与 `RadialSectorDialog` 在 `HotkeyCapture.Active == true` 时直接跳过窗口 `PreviewKeyDown` 的问题：当底层 `WH_KEYBOARD_LL` 钩子因安全策略/钩子链等原因未拦截到按键时，窗口内录制会无缝兜底接管，不再出现「一直停在录制中、连 `Esc` 都没反应」的情况。
  - 开始录制时统一将键盘焦点收回窗口本身，避免禁用录制按钮后焦点悬空导致按键丢失。
  - 修饰键判定同时结合 `Keyboard.Modifiers` 与 `GetAsyncKeyState`，确保 `Alt + 方向键` 等系统组合键不会丢失 `Alt` 修饰键。
  - `HotkeyCapture` 钩子线程改用局部句柄防并发误卸载，安装失败时自动重试 `hMod = IntPtr.Zero` 并记录诊断日志，回调增加异常保护。

### 自检与稳定性

- `Release x64` 编译 0 警告 0 错误，全量自检通过：**`--selftest` 167/167**。

### 下载

- 下载下方 `EdgePad.exe`（Windows x64 单文件自包含版，约 __SIZE__ MB，免安装、自带 .NET 运行时），双击即用。
- 首次运行 Windows 可能提示“未知发布者”，选「更多信息 → 仍要运行」。
- v1.9.1 / v1.9.0 / v1.8.0 / v1.7.0 / v1.6.x / v1.5.x / v1.4.0 / v1.2.0 用户可以直接在应用内右下角「检查更新」升级；更早版本需要手动下载这一版。

`SHA256`: `__SHA256__`
