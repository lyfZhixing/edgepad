using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows;
using WF = System.Windows.Forms;

namespace EdgePad
{
    /// <summary>托盘图标。用托盘是唯一能让“关掉窗口但手势还在”可发现的做法，所以退出入口放在这里。</summary>
    public sealed class Tray : IDisposable
    {
        private readonly WF.NotifyIcon _icon;
        private readonly WF.ToolStripMenuItem _enabled;
        private readonly WF.ToolStripMenuItem _sceneMenu;
        private readonly WF.ToolStripMenuItem _video;
        private readonly WF.ToolStripMenuItem _numpad;
        private readonly WF.ToolStripMenuItem _absTouch;
        private readonly WF.ToolStripMenuItem _mini;
        private readonly WF.ToolStripMenuItem _update;
        private readonly WF.ToolStripMenuItem _autoUpdate;
        private readonly WF.ToolStripMenuItem _hud;
        private readonly WF.ToolStripMenuItem _sound;
        private readonly Icon _normalIcon;
        private Icon _numpadIcon;

        public event Action OpenClicked;
        public event Action MiniClicked;
        public event Action UpdateClicked;
        public event Action AutoUpdateToggled;
        public event Action VideoModeClicked;
        public event Action NumpadModeClicked;
        public event Action AbsTouchModeClicked;
        public event Action HudClicked;
        public event Action SoundClicked;
        public event Action EnabledToggled;
        public event Action<string> SceneModeSelected;
        public event Action RestartAsAdminClicked;
        public event Action ExitClicked;

        internal static bool IsAdministrator()
        {
            try
            {
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                {
                    var principal = new System.Security.Principal.WindowsPrincipal(id);
                    return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        public Tray(bool enabled, bool miniShown, bool autoUpdate, bool hudShown = false, bool soundOn = true)
        {
            _enabled = new WF.ToolStripMenuItem("启用边缘手势", null, (s, e) => { var h = EnabledToggled; if (h != null) h(); })
            {
                Checked = enabled,
                CheckOnClick = false
            };
            _sceneMenu = new WF.ToolStripMenuItem("触控板方案");
            _mini = new WF.ToolStripMenuItem("悬浮窗", null, (s, e) => { var h = MiniClicked; if (h != null) h(); })
            {
                Checked = miniShown,
                CheckOnClick = false
            };
            _hud = new WF.ToolStripMenuItem("手势速查表", null, (s, e) => { var h = HudClicked; if (h != null) h(); })
            {
                Checked = hudShown,
                CheckOnClick = false
            };
            _sound = new WF.ToolStripMenuItem("声音反馈", null, (s, e) => { var h = SoundClicked; if (h != null) h(); })
            {
                Checked = soundOn,
                CheckOnClick = false
            };
            _video = new WF.ToolStripMenuItem("视频模式", null, (s, e) => { var h = VideoModeClicked; if (h != null) h(); })
            {
                Checked = false,
                CheckOnClick = false
            };
            _numpad = new WF.ToolStripMenuItem("数字小键盘 (Alt+N)", null, (s, e) => { var h = NumpadModeClicked; if (h != null) h(); })
            {
                Checked = false,
                CheckOnClick = false
            };
            _absTouch = new WF.ToolStripMenuItem("全屏触控·实验 (Ctrl+Alt+T)", null, (s, e) => { var h = AbsTouchModeClicked; if (h != null) h(); })
            {
                Checked = false,
                CheckOnClick = false
            };
            _update = new WF.ToolStripMenuItem("检查更新…", null, (s, e) => { var h = UpdateClicked; if (h != null) h(); });
            _autoUpdate = new WF.ToolStripMenuItem("自动检查更新", null, (s, e) => { var h = AutoUpdateToggled; if (h != null) h(); })
            {
                Checked = autoUpdate,
                CheckOnClick = false
            };

            var menu = new WF.ContextMenuStrip();
            menu.Items.Add(new WF.ToolStripMenuItem("打开主界面", null, (s, e) => { var h = OpenClicked; if (h != null) h(); }));
            menu.Items.Add(_mini);
            menu.Items.Add(_hud);
            menu.Items.Add(_update);
            menu.Items.Add(_autoUpdate);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add(_enabled);
            menu.Items.Add(_sceneMenu);
            menu.Items.Add(_video);
            menu.Items.Add(_numpad);
            menu.Items.Add(_absTouch);
            menu.Items.Add(_sound);
            menu.Items.Add(new WF.ToolStripSeparator());
            bool isAdmin = IsAdministrator();
            var adminItem = new WF.ToolStripMenuItem(
                isAdmin ? "已以管理员身份运行" : "以管理员身份重启",
                null,
                (s, e) => { var h = RestartAsAdminClicked; if (h != null) h(); })
            {
                Enabled = !isAdmin,
                Checked = isAdmin
            };
            menu.Items.Add(adminItem);
            menu.Items.Add(new WF.ToolStripMenuItem("退出 EdgePad", null, (s, e) => { var h = ExitClicked; if (h != null) h(); }));

            _normalIcon = LoadIcon();
            _icon = new WF.NotifyIcon
            {
                Icon = _normalIcon,
                Text = "EdgePad · 触控板边缘手势",
                Visible = true,
                ContextMenuStrip = menu
            };
            _icon.DoubleClick += (s, e) => { var h = OpenClicked; if (h != null) h(); };
        }

        internal static Icon LoadIcon()
        {
            try
            {
                var res = Application.GetResourceStream(new Uri("app.ico", UriKind.Relative));
                if (res != null) return new Icon(res.Stream);
            }
            catch { }
            return SystemIcons.Application;
        }

        public void SetState(bool enabled, bool miniShown, bool autoUpdate)
        {
            _enabled.Checked = enabled;
            _mini.Checked = miniShown;
            _autoUpdate.Checked = autoUpdate;
        }

        public void SetHudShown(bool shown)
        {
            try { _hud.Checked = shown; } catch { }
        }

        public void SetSoundOn(bool on)
        {
            try { _sound.Checked = on; } catch { }
        }

        /// <summary>刷新托盘右键「触控板方案」子菜单（自动匹配 / 锁定通用 / 各自定义方案）。</summary>
        public void UpdateSceneMenu(List<SceneProfile> profiles, string activeMode, SceneProfile effective)
        {
            try
            {
                string mode = string.IsNullOrWhiteSpace(activeMode) ? "auto" : activeMode.Trim();
                bool isAuto = string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase);
                bool isGlobal = string.Equals(mode, "global", StringComparison.OrdinalIgnoreCase);

                _sceneMenu.DropDownItems.Clear();

                string autoTitle = isAuto && effective != null
                    ? ("自动匹配（当前：" + effective.Name + "）")
                    : "自动匹配（按程序/最大化/全屏）";
                var miAuto = new WF.ToolStripMenuItem(autoTitle, null, (s, e) => { var h = SceneModeSelected; if (h != null) h("auto"); })
                {
                    Checked = isAuto
                };
                _sceneMenu.DropDownItems.Add(miAuto);

                var miGlobal = new WF.ToolStripMenuItem("通用方案（锁定）", null, (s, e) => { var h = SceneModeSelected; if (h != null) h("global"); })
                {
                    Checked = isGlobal
                };
                _sceneMenu.DropDownItems.Add(miGlobal);

                if (profiles != null && profiles.Count > 0)
                {
                    _sceneMenu.DropDownItems.Add(new WF.ToolStripSeparator());
                    for (int i = 0; i < profiles.Count; i++)
                    {
                        var p = profiles[i];
                        if (p == null) continue;
                        string id = p.Id;
                        bool lockedHere = string.Equals(mode, id, StringComparison.Ordinal);
                        bool activeAuto = isAuto && effective != null && string.Equals(effective.Id, id, StringComparison.Ordinal);
                        string tag = SceneTriggerModes.ShortTag(p.TriggerMode);
                        string label = p.Name + "  [" + tag + (p.AutoVideoMode ? "·视频" : "") + "]";
                        if (activeAuto) label += "  ●";
                        var item = new WF.ToolStripMenuItem(label, null, (s, e) => { var h = SceneModeSelected; if (h != null) h(id); })
                        {
                            Checked = lockedHere
                        };
                        _sceneMenu.DropDownItems.Add(item);
                    }
                }
            }
            catch { }
        }

        /// <summary>发现新版本后把菜单入口改成“更新到 vX”，没发现时恢复“检查更新…”。</summary>
        public void SetUpdateText(string text)
        {
            try { _update.Text = text; } catch { }
        }

        private bool _videoOn;
        private bool _numpadOn;
        private bool _absTouchOn;
        private BatteryInfo _lastBattery;

        public void SetVideoMode(bool on)
        {
            _videoOn = on;
            try { _video.Checked = on; } catch { }
            RefreshTrayText();
        }

        public void SetNumpadMode(bool on)
        {
            _numpadOn = on;
            try
            {
                _numpad.Checked = on;
                if (on)
                {
                    if (_numpadIcon == null) _numpadIcon = BuildNumpadIcon();
                    if (_numpadIcon != null) _icon.Icon = _numpadIcon;
                }
                else
                {
                    _icon.Icon = _normalIcon;
                }
            }
            catch { }
            RefreshTrayText();
        }

        public void SetAbsTouchMode(bool on)
        {
            _absTouchOn = on;
            try { _absTouch.Checked = on; } catch { }
            RefreshTrayText();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static Icon BuildNumpadIcon()
        {
            try
            {
                using (var bmp = new Bitmap(32, 32))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    using (var bg = new SolidBrush(Color.FromArgb(0xFF, 0x0E, 0xA5, 0xE9)))
                    using (var pen = new Pen(Color.FromArgb(0xFF, 0xE0, 0xF2, 0xFE), 2f))
                    {
                        g.FillRectangle(bg, 2, 2, 28, 28);
                        g.DrawRectangle(pen, 2, 2, 28, 28);
                    }
                    using (var font = new Font("Segoe UI", 10.5f, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var fg = new SolidBrush(Color.White))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        g.DrawString("123", font, fg, new RectangleF(0, 1, 32, 30), sf);
                    }
                    IntPtr hIcon = bmp.GetHicon();
                    try { return (Icon)Icon.FromHandle(hIcon).Clone(); }
                    finally { DestroyIcon(hIcon); }
                }
            }
            catch { return null; }
        }

        public void SetBattery(BatteryInfo info)
        {
            _lastBattery = info;
            RefreshTrayText();
        }

        private void RefreshTrayText()
        {
            try
            {
                string text;
                if (_absTouchOn)
                    text = "EdgePad · 全屏触控（实验）已开启（Ctrl+Alt+T 退出）";
                else if (_numpadOn)
                    text = "EdgePad · 数字小键盘已开启（Alt+N 退出）";
                else if (_videoOn)
                    text = "EdgePad · 视频模式已开启";
                else if (_lastBattery == null)
                    text = "EdgePad · 触控板边缘手势";
                else
                    text = "EdgePad · 触摸板电量 " + _lastBattery.Percent + "%" + (_lastBattery.Charging ? "（充电中）" : "");
                if (text.Length > 63) text = text.Substring(0, 63);
                _icon.Text = text;
            }
            catch { }
        }

        public void Notify(string title, string text)
        {
            try { _icon.ShowBalloonTip(2500, title, text, WF.ToolTipIcon.Info); }
            catch { }
        }

        public void Dispose()
        {
            try { _icon.Visible = false; _icon.Dispose(); } catch { }
            try { if (_numpadIcon != null) { _numpadIcon.Dispose(); _numpadIcon = null; } } catch { }
        }
    }
}
