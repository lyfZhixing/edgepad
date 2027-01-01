# EdgePad · 触控板边缘手势

**简体中文** ｜ [English](README.en.md)

给 Windows 精准触摸板（Precision Touchpad）补上系统没给的边缘手势：**边缘滑动（音量/滚动/亮度/前进后退）、角落双击/三击、三指与五指拖动/捏合、双指画 L/X、双指圆盘菜单、9 分区视频模式与 5×4 数字小键盘**，
全部从触控板本身读出来，不依赖厂商驱动，也不改系统设置。

针对 Apple Magic Trackpad 2（USB/PTP 模式）实测开发，任何上报 PTP 集合（Usage Page 0x0D / Usage 0x05）的触控板都能用。

![主界面](docs/screenshot-edge.png)

## 解决什么问题

Magic Trackpad 在 Windows 上只能用系统那套三指/四指手势，边缘和角落是空的。
EdgePad 把触控板的四个边缘、四个角落做成独立的触发区，手指从边缘起手滑动就触发动作，
而且**边缘动作期间光标不动**——不会顺带把指针带跑偏；拖动窗口时指针反过来跟着窗口走，抬手后还停在窗口上。

| 区域 | 手势 | 默认动作 |
|---|---|---|
| 左边缘 | 上滑 / 下滑 | 音量 + / 音量 − |
| 右边缘 | 上滑 / 下滑 | 向上滚动 / 向下滚动 |
| 顶边缘 | 左滑 / 右滑 | 亮度 − / 亮度 +（DDC/CI + WMI） |
| 底边缘 | 左滑 / 右滑 | 后退 / 前进（Alt+← / Alt+→） |
| 边缘 | 双击 | 左：静音｜顶：框选截图（Win+Shift+S）｜底：播放/暂停｜右：鼠标中键（仅新装默认，老配置保持留空） |
| 四角 | 双击 / 三击 | 左上双击：Esc｜右上双击/三击：窗口截图 / 全屏截图｜左下双击/三击：下一首 / 上一首 |
| 全板 | 三指拖动 / 向内捏合 / 向外捏合 | 未设置（绑定前提示关闭系统三指手势，支持拖动窗口 / 模拟左键拖拽 / 快捷键） |
| 全板 | 三指画 L / 画 X / 画圈 / 画 Z / 画 S | 未设置（与三指手势共存：绑了轨迹动作时三指移动优先按轨迹识别） |
| 全板 | 五指停稳后拖动 / 捏合 | 拖动窗口（指针跟随、松手吸附）/ 最大化⇄最小化 / 最大化 |
| 全板 | 双指画 L / 画 X / 画圈 / 画 Z / 画 S | 锁屏 / 关闭当前窗口（默认停用）/ 未设置 |
| 全板 | 自录手势 | 在「全板手势」页录任意形状，双指 / 三指各自绑定动作 |

每个动作都能改成任意快捷键、启动命令或内置动作（音量、屏幕亮度、截图、媒体键、窗口操作、模拟左键拖拽、滚动、锁屏），
每个动作还有独立开关，可以单独停用。
绑定动作时支持搜索：中文、英文 ID、拼音首字母，模糊匹配，输入即过滤，↑↓ 选择、Enter / 单击确认。

**角落与边缘**：角落既是两条边缘的交界，也是「边缘点击」里单独的触发区——在角落起手的**滑动**仍走边缘手势，
**双击/三击**走角落动作。右下角默认在防误触区内。

| 边缘点击 | 全板手势 |
|---|---|
| ![边缘点击](docs/screenshot-tap.png) | ![全板手势](docs/screenshot-pad.png) |

### 9 分区观影交互模式

![视频模式](docs/screenshot-video.png)

## 其他细节

- **防误触**：右下角常驻手掌区（可拖动范围）+ 打字期间暂停全部手势（听键盘原始输入判断）
- **屏蔽系统点击**：边缘双击时把系统“点按即点击”合成的那次点击吞掉，不会顺手点到东西
- **回执提示**：截图完成、上一首/下一首、屏幕亮度调节会在右下角弹一条无闪烁暗色提示（亮度带实时进度条，媒体键带当前曲目）
- **无线电量展示**：连接蓝牙 / BLE 无线触摸板（或上报标准 HID 电池特征的无线设备）时，主界面顶栏与托盘悬停提示自动显示实时电量百分比

| 悬浮小窗 | 提示条 |
|---|---|
| ![悬浮小窗](docs/screenshot-mini.png) | ![提示](docs/screenshot-toast.png) |

- **托盘常驻**：最小化到托盘继续生效，可设开机自启
- **单实例**：重复双击 `EdgePad.exe` 不会再开第二个窗口，只会把已经在跑的那一个（包括缩在托盘里的）主界面唤到前台
- **一键更新**：启动 8 秒后静默检查 GitHub Releases（可关），也能点状态栏「检查更新」手动查；发现新版本点「更新到 vX」即自动下载、校验 SHA256、原地替换 exe 并重启，配置和手势映射全部保留
- **双指圆盘菜单（按应用分发的径向快捷菜单）**：
  - **呼出与防冲突**：单指落在底边缘中段静止长按（默认 400ms）即可呼出透明穿透圆盘并冻结光标；检测到底边缘横向滑动后立刻拉黑本次按压周期，滑到一半停顿也绝不复燃弹出；同时支持「仅双指落板时呼出」零冲突开关与高手第二指零等待瞬开。
  - **相对落点与双层展开**：以第二指落点作为圆盘相对圆心，三段半径分别对应「中心死区取消 / 内环 8 扇区 / 外环局部二级弧（最多 4 项）」，并带径向引导线与指针光点反馈；支持以鼠标光标为中心弹出（自动防多屏/边缘裁切）或屏幕居中弹出。
  - **松手执行与连发**：食指松手即执行当前项，默认拇指不抬可保持打开连续触发（也可切换为执行一次自动收起）；拇指先松手时若食指停在有效项则执行并关闭。
  - **应用级优先 + 槽位级继承**：内置**通用配置**与 **浏览器 / Excel / PowerPoint / Word / VS Code** 预设，自动识别 WPS Office 整合模式下的表格、演示与文字文档；应用级配置留空扇区自动继承通用配置，支持自定义进程/标题规则、按键录制、多步快捷键序列，并可直接套用全部手势内置动作。
- **视频模式（9 分区观影交互）**：手动开关（托盘菜单 / 任意手势绑定 / 主界面「视频模式」标签页）。开启后自动放宽边缘带（默认 15%，可在点阵图预览中直接拖动调整）并放行右边缘与右下角掌托区，点阵图与悬浮小窗同步切换为观影视图，并在屏幕右上角显示低透明度状态角标（系统静音时角标右侧显示静音图标）：
  - **底边缘**：速度分级进度精调（SMTC 优先，不支持时自动回退 120ms 节流方向键）/ 双击播放暂停
  - **左 / 右边缘**：上下滑连续调亮度 / 音量；双击分别切换夜间预设亮度 / 静音
  - **顶边缘**：左右滑棘轮分档倍速（`0.75×`–`2.0×`）/ 双击重置 `1.0×`
  - **四角**：左上双击全屏｜右上双击退出视频模式｜左下 / 右下双击上一集 / 下一集
  - **全板多指**：默认保留光标；双指原地长按 350ms 临时 `2.0×`（松手恢复）、双指捏合全屏/退出、三指左右滑切集；可选「全板沉浸锁」屏蔽中央区单指光标
  - **混合后端与输入法绕过**：自动识别 B 站（`[` / `]` 切集、`F` 全屏、长按 `→` 2×）、YouTube、PotPlayer、VLC、mpv、Windows 系统媒体播放器（SMTC 调速 + `F11` 全屏），并内置 **「浏览器 + Global Speed」** 策略（`D`/`A`/`S` 通吃 Plyr 及全网页视频）；发送字符快捷键时自动绕过中文输入法拦截
- **配置方案**：主界面「方案」按钮导出手势映射 / 阈值，也能从文件导入；WebDAV 同步支持选择平台（坚果云 / Nextcloud / 其他），填账号即可，云端没有 EdgePad 文件夹会自动创建 `EdgePad/profile.json`；「同步」按动作合并，上传 / 下载是覆盖；密码用 Windows DPAPI 加密保存在本机
- **恢复默认有确认**：点「恢复默认」先二次确认，并自动把当前配置备份到 `%APPDATA%\EdgePad\settings-backup-*.json`；只重置手势映射 / 阈值 / 手势开关，WebDAV 账号、开机自启、托盘和更新设置会保留
- **性能**：报文处理 P50 0.01ms（P99 0.03ms）｜帧间隔 8.0ms / 125Hz；界面线程有卡顿探针，日志里能查到是谁卡的

## 快速开始

### 直接下载

到 [Releases](https://github.com/lyfZhixing/edgepad/releases) 下载 `EdgePad.exe`（单文件、免安装、自带运行时），双击运行。
首次运行 Windows 可能提示“未知发布者”，选「更多信息 → 仍要运行」。

下载过一次之后就不用再来这里换文件了：程序会自己检查新版本，点一下「更新到 vX.Y.Z」就会下载、替换并重启。

### 自己构建

需要 .NET 10 SDK：

```bash
cd edgepad
dotnet build -c Release
./bin/Release/net10.0-windows10.0.19041.0/EdgePad.exe
```

打包成单文件：

```bash
dotnet publish -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

## 前提与限制

- 只支持**精准触摸板**（设备管理器里显示 “HID-compliant touch pad” 且是 PTP 集合）。
  普通鼠标、老式 Synaptics/Elan（PS/2）触摸板不行。
- 系统级三指/四指手势、双指滚动无法从用户态拦截：**双指画 L/X 时页面会同时滚动**，
  建议在「设置 → 蓝牙和其他设备 → 触摸板」里关掉双指滚动（右边缘滚动已经能顶替）。
- 五指捏合可能与系统四指手势冲突，三指拖动/捏合会与系统三指手势冲突，建议在系统触摸板设置里将对应系统手势设为“无”。
- 光标冻结是系统级的（`ClipCursor` 钉在 1×1），只在边缘手势持续的那一下（通常 <1s）；拖动窗口时指针改为跟着窗口走（见 `docs/edge-pad.md` 4.1）。
- 阈值、边缘带宽度、防误触范围都能在界面里拖/调。

## 目录

| 路径 | 说明 |
|---|---|
| `*.cs` / `*.xaml` | 程序本体（WPF，目标框架 `net10.0-windows10.0.19041.0`） |
| `Engine.cs` | 手势状态机：边缘锁定、方向判定、点击链、三指/五指拖动与捏合、双指轨迹 |
| `Brightness.cs` | 后台合并写入的屏幕亮度调节（DDC/CI 优先 + WMI 回退） |
| `TouchpadBattery.cs` | 无线触摸板电量检测（蓝牙 PnP `ContainerId` 关联 + HID 电池特征报告） |
| `TouchpadSource.cs` | 枚举 PTP 集合、解码 HID 报文为触点 |
| `Updates.cs` | 检查 GitHub Release、下载与 SHA256 校验、原地替换 exe 并重启 |
| `VideoMode.cs` | 9 分区观影交互模式：SMTC + 播放器/站点/Global Speed 混合后端、倍速棘轮与临时 2× |
| `NumpadMode.cs` / `NumpadOverlay.xaml*` | 5×4 纯软件触控板数字小键盘与右下角悬浮实时映射窗 |
| `RadialMenuMode.cs` / `RadialConfig.cs` / `RadialOverlay.xaml*` / `RadialSectorDialog.cs` | 双指离合多层圆盘菜单：按应用分发、槽位继承、透明穿透 HUD 与扇区可视化编辑 |
| `ForegroundApp.cs` | 前台窗口识别公共服务（含 WPS 整合模式文档类型区分与窗口置顶/直接最大化） |
| `SearchCombo.cs` | 动作绑定的可搜索下拉框（中文 / 英文 / 拼音模糊匹配） |
| `StrokeMatcher.cs` / `StrokeRecorder.cs` | 手势模板匹配（等弧长重采样 + 转角三项加权）与 GestureSign 式自录画板（实时预览、相似提醒、重画） |
| `ClickSound.cs` / `SoundFx.cs` | 触摸板点击「哒」声（三重判据区分触摸板 / 物理鼠标，注入点击带标记不二次发声）与音效渲染 |
| `GestureHud.cs` | 屏幕边缘常驻手势速查表 HUD（吸附、位置记忆、动作名同步） |
| `HotkeyCapture.cs` | 「录制按键」全局键盘钩子（WH_KEYBOARD_LL，Stop 即卸载，不常驻） |
| `KeyNames.cs` | 统一键名表：录制、发送、显示共用一份（Oem 键 / 别名兼容） |
| `TouchpadSettings.cs` | 读系统 PrecisionTouchPad 注册表，按实际状态决定是否显示「关闭系统手势」提醒 |
| `MouseAction.cs` | 中键 / 右键 / 侧键 / 横向滚动的合成注入（XBUTTON 数据齐全） |
| `GestureProfile.cs` | 手势方案的导入导出模型：字段校验、未知动作降级、数值夹取 |
| `ProfileDialog.cs` | 「方案」对话框：本地文件导入导出 + WebDAV 上传 / 下载 / 同步 |
| `WebDav.cs` | 极简 WebDAV 客户端（GET / PUT / HEAD，Basic 认证） |
| `Secret.cs` | WebDAV 密码的 Windows DPAPI 加密 / 解密 |
| `PadView.cs` | 点阵图渲染与边缘带拖动 |
| `docs/edge-pad.md` | 完整设计记录：决策、实测数据、排错过程 |
| `tools/*.ps1` | 开发用：截图、窗口定位、剪贴板、CPU / 日志观察 |

## 自检

```bash
EdgePad.exe --selftest        # 手势状态机、视频模式、小键盘、圆盘菜单、三指轨迹与自录手势 156 项
EdgePad.exe --patterntest     # 双指轨迹识别 11 项
EdgePad.exe --migratetest     # 配置迁移 32 项
EdgePad.exe --brightnesstest  # 屏幕亮度读写自检
EdgePad.exe --batterytest     # 无线触摸板电量检测
EdgePad.exe --perftest        # 单帧处理耗时实测
EdgePad.exe --scrollbench     # 滚动 / 注入 / 日志耗时
EdgePad.exe --updatecheck     # 查 GitHub 最新 Release（结果写 updatetest.txt）
EdgePad.exe --videotest       # 视频模式自检：读当前媒体会话并试一次快进 / 暂停
EdgePad.exe --profiletest     # 配置方案自检：导入导出、字段校验、DPAPI
EdgePad.exe --webdavtest URL  # WebDAV 自检：URL 是根目录，会在其下建 EdgePad/profile.json
EdgePad.exe --hudtest         # 手势速查表 HUD 自检（显示 / 关闭联动）
EdgePad.exe --soundtest       # 音效渲染自检（点击音 / 执行音，结果写 soundtest.txt）
EdgePad.exe --rectest         # 自录手势录制画板 UI 自检（截图用）
```

## License

[![License: MITNC-1.0](https://img.shields.io/badge/License-MITNC--1.0-red.svg)](LICENSE)

[MIT + NO CLAUDE License (MITNC-1.0)](LICENSE)（`LicenseRef-MITNC-1.0`）— 面向除 Anthropic, PBC 及其关联方以外的所有人按 MIT 风格宽松授权。
