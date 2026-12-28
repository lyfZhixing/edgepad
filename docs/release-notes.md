## EdgePad v1.9.5

本版本修复社区反馈（[#5](https://github.com/lyfZhixing/edgepad/issues/5#issuecomment-8147605629)）的双指轨迹「画 Z / 画 S」关闭后在保存任意动作时自动弹回开启的问题。

### 问题修复

- **修复双指轨迹「画 Z / 画 S」（及未登记自录手势）关闭开关后保存动作时自动重新打开**：
  - `Settings.CreateDefault()` 补齐 `PAD.z` 与 `PAD.s` 默认条目（与 `PAD.circle` 一致，默认「未设置」且停用），老配置加载时也会自动补齐。
  - 新增 `Settings.SetEnabled(key, enabled)` 并在 `MainWindow.SetBindingEnabled` 中使用，确保切换任何尚未写入 `Bindings` 字典的绑定键（含刚录制的自录手势 `stroke.*`）开关时都会持久化写回字典，避免界面刷新后弹回开启。

### 自检与稳定性

- `Release x64` 编译 0 警告 0 错误，全量自检通过：**`--selftest` 172/172**、**`--migratetest` 35/35**、**`--profiletest` 17/17**。

### 下载

- 下载下方 `EdgePad.exe`（Windows x64 单文件自包含版，约 __SIZE__ MB，免安装、自带 .NET 运行时），双击即用。
- 首次运行 Windows 可能提示“未知发布者”，选「更多信息 → 仍要运行」。
- v1.9.4 / v1.9.3 / v1.9.2 / v1.9.1 / v1.9.0 / v1.8.0 / v1.7.0 / v1.6.x / v1.5.x / v1.4.0 / v1.2.0 用户可以直接在应用内右下角「检查更新」升级；更早版本需要手动下载这一版。

`SHA256`: `__SHA256__`
