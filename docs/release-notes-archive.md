# EdgePad 历史版本发布说明

> 仅作存档；`docs/release-notes.md` 只保留当前版本的发布说明。

## EdgePad v1.10.3

本版本重点修复社区反馈（[#6](https://github.com/lyfZhixing/edgepad/issues/6) / [#7](https://github.com/lyfZhixing/edgepad/issues/7)）的两项 P1 问题：触控板声音反馈长期闲置后第一声失灵/偶发卡死，以及视频模式在 PotPlayer 与 Edge 全屏 B 站下上下边缘及四角失效。

### 问题修复

- **修复触控板声音反馈长期不用第一下无声与偶发失灵**：
  - `SoundFx` 空闲关流时间由 `12s` 延长至 `60s`，减少日常间隙频繁冷启动。
  - 冷启动预热延长至 `12` 块缓冲（约 `139ms`）并改用人耳不可闻的 `±1 LSB`（约 -90dB）微弱底噪唤醒功放 DAC，避免 Realtek / Senary / Intel SST 声卡将全 0 静音判为无信号而吞掉第一声。
  - `AudioLoop` 新增 `500ms` 缓冲滞留超时检测，驱动切换或休眠唤醒导致缓冲不归还时自动 `waveOutReset` 并重开默认音频设备自愈。
- **修复视频模式在 PotPlayer 与 Edge 全屏看 B 站下上下边缘及四角双击失效**：
  - `Engine.InPalmZone` 在视频模式下由仅放行右边/底边升级为**自动放行四条边缘带与全部四个角落**，避免自定义的左上/右上防误触区吞掉全屏、退出视频模式与倍速操作。
  - `VideoMode` 对 **PotPlayer / VLC / mpv** 等本地桌面播放器改为直接发送前景原生快捷键（`Space`、`Left/Right`、`PgUp/PgDn`、`Enter`、`C/X/Z`），并对浏览器/系统播放器增加 SMTC 前台进程来源校验，彻底解决后台浏览器媒体会话劫持前景 PotPlayer 的问题。
  - 修复在自动视频模式下通过右上角双击退出后会被 250ms 定时器立刻重新拉起的问题。
  - 「视频模式」页新增「已适配播放器与手势说明」卡片。

### 自检与稳定性

- `Release x64` 编译 0 代码警告 0 错误，全量自检通过：**`--selftest` 178/178**、**`--migratetest` 35/35**、**`--profiletest` 17/17**。

### 下载

- 下载下方 `EdgePad.exe`（Windows x64 单文件自包含版，约 __SIZE__ MB，免安装、自带 .NET 运行时），双击即用。
- 首次运行 Windows 可能提示“未知发布者”，选「更多信息 → 仍要运行」。
- v1.10.x / v1.9.x / v1.8.0 / v1.7.0 / v1.6.x / v1.5.x / v1.4.0 / v1.2.0 用户可以直接在应用内右下角「检查更新」升级；更早版本需要手动下载这一版。

`SHA256`: `__SHA256__`
