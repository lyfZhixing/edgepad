using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace EdgePad
{
    public sealed class ActionDialog : Window
    {
        public ActionSpec Result { get; private set; }

        private const string IdNone = "__none";
        private const string IdCustom = "__custom";
        private const string IdCommand = "__command";

        private readonly string _bindingKey;
        private readonly bool _isThreeFinger;
        private readonly ComboBox _combo = new ComboBox();
        private readonly TextBox _text = new TextBox();
        private readonly Button _record = new Button { Content = "录制按键" };
        private readonly TextBlock _hint = new TextBlock();

        private bool _recording;

        public ActionDialog(ActionSpec current, string bindingKey = null)
        {
            _bindingKey = bindingKey;
            _isThreeFinger = BindingDefs.IsThreeFinger(bindingKey);

            var def = bindingKey != null ? BindingDefs.Find(bindingKey) : null;
            Title = def != null ? ("设置动作 · " + def.EdgeName + " " + def.DirName) : "设置手势动作";
            Width = 500;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x18));
            Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7));

            SourceInitialized += (s, e) => ApplyDarkTitleBar(this);

            HotkeyCapture.Captured += OnCaptured;
            HotkeyCapture.Cancelled += OnCaptureCancelled;
            HotkeyCapture.Modifiers += OnCaptureModifiers;
            Closed += (s, e) =>
            {
                HotkeyCapture.Captured -= OnCaptured;
                HotkeyCapture.Cancelled -= OnCaptureCancelled;
                HotkeyCapture.Modifiers -= OnCaptureModifiers;
                HotkeyCapture.Stop();
            };

            BuildUi(def);
            SelectCurrent(current);
        }

        internal static void ApplyDarkTitleBar(Window w)
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            int dark = 1;
            Native.DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
            Native.DwmSetWindowAttribute(hwnd, 19, ref dark, 4);
        }

        internal static void OpenTouchpadSettings()
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:devices-touchpad") { UseShellExecute = true }); }
            catch { }
        }

        /// <summary>设置或启用三指手势动作时的冲突确认弹窗，确保用户已关闭系统三指手势。
        /// 系统三指手势已经关掉时直接放行，不打扰。</summary>
        public static bool ConfirmThreeFingerConflict(Window owner, string gestureName, string actionDisplay)
        {
            if (!TouchpadSettings.ThreeFingerConflict()) return true;   // 系统手势已关，无需确认

            string gName = string.IsNullOrEmpty(gestureName) ? "三指手势" : gestureName;
            var dlg = new Window
            {
                Title = "系统三指手势冲突提醒",
                Owner = owner,
                Width = 450,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Background = new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x18)),
                Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7))
            };
            dlg.SourceInitialized += (s, e) => ApplyDarkTitleBar(dlg);

            var root = new StackPanel();
            var shell = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x18)),
                Padding = new Thickness(22, 20, 22, 20),
                Child = root
            };

            var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            badgeRow.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x36, 0x26, 0x10)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x78, 0x52, 0x18)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Width = 28,
                Height = 28,
                Margin = new Thickness(0, 0, 10, 0),
                Child = new TextBlock
                {
                    Text = "!",
                    Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)),
                    FontSize = 15,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
            badgeRow.Children.Add(new TextBlock
            {
                Text = "请确认已关闭 Windows 系统三指手势",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xD3, 0x4D)),
                VerticalAlignment = VerticalAlignment.Center
            });
            root.Children.Add(badgeRow);

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x19, 0x1A, 0x25)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2B, 0x2E, 0x43)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, 0, 16)
            };
            var descStack = new StackPanel();
            descStack.Children.Add(new TextBlock
            {
                Text = "你正在为「" + gName + "」设置动作：" + (string.IsNullOrEmpty(actionDisplay) ? "自定义动作" : actionDisplay),
                Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7)),
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });
            descStack.Children.Add(new TextBlock
            {
                Text = "Windows 默认会将三指手势映射为「切换应用 / 任务视图 / 显示桌面」。若未在系统设置中将三指手势设为「无」，系统手势会与 EdgePad 同时触发，导致动作冲突。",
                Foreground = new SolidColorBrush(Color.FromRgb(0xA3, 0xA8, 0xBD)),
                FontSize = 12,
                LineHeight = 19,
                TextWrapping = TextWrapping.Wrap
            });
            card.Child = descStack;
            root.Children.Add(card);

            var btnRow = new DockPanel { LastChildFill = false };
            var openSys = new Button
            {
                Content = "打开系统触摸板设置",
                Style = (Style)Application.Current.FindResource("WarnButton"),
                Padding = new Thickness(12, 6, 12, 6)
            };
            openSys.Click += (s, e) => OpenTouchpadSettings();
            DockPanel.SetDock(openSys, Dock.Left);
            btnRow.Children.Add(openSys);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var cancel = new Button
            {
                Content = "取消",
                Style = (Style)Application.Current.FindResource("GhostButton"),
                Padding = new Thickness(14, 6, 14, 6),
                Margin = new Thickness(0, 0, 8, 0)
            };
            cancel.Click += (s, e) => { dlg.DialogResult = false; dlg.Close(); };

            var confirm = new Button
            {
                Content = "已关闭，继续启用",
                Style = (Style)Application.Current.FindResource("PrimaryButton"),
                Padding = new Thickness(14, 6, 14, 6)
            };
            confirm.Click += (s, e) => { dlg.DialogResult = true; dlg.Close(); };

            rightBtns.Children.Add(cancel);
            rightBtns.Children.Add(confirm);
            DockPanel.SetDock(rightBtns, Dock.Right);
            btnRow.Children.Add(rightBtns);
            root.Children.Add(btnRow);

            dlg.Content = shell;
            return dlg.ShowDialog() == true;
        }

        private void BuildUi(BindingDef def)
        {
            var root = new StackPanel();
            var shell = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x18)),
                Padding = new Thickness(22, 20, 22, 20),
                Child = root
            };

            if (def != null)
            {
                var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
                header.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x23, 0x1D, 0x40)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0x39, 0x8F)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(0, 0, 10, 0),
                    Child = new TextBlock
                    {
                        Text = def.EdgeName,
                        Foreground = new SolidColorBrush(Color.FromRgb(0xC4, 0xB5, 0xFD)),
                        FontSize = 11.5,
                        FontWeight = FontWeights.Medium
                    }
                });
                header.Children.Add(new TextBlock
                {
                    Text = def.DirName,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7)),
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
                root.Children.Add(header);
            }

            // 冲突提醒卡片：只在系统三指手势确实开着时显示
            if (_isThreeFinger && TouchpadSettings.ThreeFingerConflict())
            {
                var warnCard = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(0x26, 0x1E, 0x11)),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(0x63, 0x46, 0x17)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 10, 12, 10),
                    Margin = new Thickness(0, 0, 0, 16)
                };
                var warnDock = new DockPanel();
                var openBtn = new Button
                {
                    Content = "打开系统设置",
                    Style = (Style)Application.Current.FindResource("WarnButton"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 0, 0)
                };
                openBtn.Click += (s, e) => OpenTouchpadSettings();
                DockPanel.SetDock(openBtn, Dock.Right);
                warnDock.Children.Add(openBtn);

                var warnText = new StackPanel();
                warnText.Children.Add(new TextBlock
                {
                    Text = "⚠ 冲突提醒：请先关闭系统三指手势",
                    Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xD3, 0x4D)),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold
                });
                warnText.Children.Add(new TextBlock
                {
                    Text = "请在 Windows 触摸板设置中将三指手势设为「无」，否则会与本手势动作冲突。",
                    Foreground = new SolidColorBrush(Color.FromRgb(0xD6, 0xBD, 0x8A)),
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 0, 0)
                });
                warnDock.Children.Add(warnText);
                warnCard.Child = warnDock;
                root.Children.Add(warnCard);
            }

            root.Children.Add(new TextBlock
            {
                Text = "预设动作",
                Foreground = new SolidColorBrush(Color.FromRgb(0xA3, 0xA8, 0xBD)),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 6)
            });

            _combo.Height = 34;
            _combo.Margin = new Thickness(0, 0, 0, 14);
            _combo.Items.Add(MakeItem("未设置", IdNone));
            foreach (var p in Actions.Presets) _combo.Items.Add(MakeItem(p.Name, p.Id));
            _combo.Items.Add(MakeItem("自定义快捷键…", IdCustom));
            _combo.Items.Add(MakeItem("运行命令…", IdCommand));
            _combo.SelectionChanged += (s, e) => UpdateEnabled();
            root.Children.Add(_combo);

            root.Children.Add(new TextBlock
            {
                Text = "按键组合 / 命令",
                Foreground = new SolidColorBrush(Color.FromRgb(0xA3, 0xA8, 0xBD)),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var row = new DockPanel();
            _record.Padding = new Thickness(14, 6, 14, 6);
            _record.Margin = new Thickness(8, 0, 0, 0);
            _record.Click += (s, e) => StartRecording();
            DockPanel.SetDock(_record, Dock.Right);
            _text.Height = 34;
            _text.VerticalContentAlignment = VerticalAlignment.Center;
            row.Children.Add(_record);
            row.Children.Add(_text);
            root.Children.Add(row);

            _hint.Text = _isThreeFinger
                ? "三指轨迹：选预设动作；或直接点「录制按键」录任意组合键（如 Ctrl+C、Ctrl+Shift+T）。"
                : "选预设动作；或直接点「录制按键」录任意组合键（如 Ctrl+C、Ctrl+Shift+T）；选「运行命令」时填写 cmd 命令。";
            _hint.Foreground = new SolidColorBrush(Color.FromRgb(0x72, 0x77, 0x8F));
            _hint.FontSize = 11.5;
            _hint.TextWrapping = TextWrapping.Wrap;
            _hint.Margin = new Thickness(0, 10, 0, 0);
            root.Children.Add(_hint);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };
            var cancel = new Button
            {
                Content = "取消",
                Style = (Style)Application.Current.FindResource("GhostButton"),
                Padding = new Thickness(18, 7, 18, 7),
                Margin = new Thickness(0, 0, 10, 0)
            };
            var ok = new Button
            {
                Content = "保存动作",
                Style = (Style)Application.Current.FindResource("PrimaryButton"),
                Padding = new Thickness(18, 7, 18, 7)
            };
            cancel.Click += (s, e) => { DialogResult = false; Close(); };
            ok.Click += (s, e) => Confirm();
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            root.Children.Add(buttons);

            Content = shell;

            PreviewKeyDown += OnKeyDownCapture;
        }

        private static ComboBoxItem MakeItem(string text, string tag)
        {
            return new ComboBoxItem { Content = text, Tag = tag };
        }

        private void SelectCurrent(ActionSpec current)
        {
            if (current == null || current.Kind == "none") { _combo.SelectedIndex = 0; return; }

            if (current.Kind == "open")
            {
                _combo.SelectedIndex = _combo.Items.Count - 1;
                _text.Text = current.Value ?? "";
                return;
            }

            foreach (ComboBoxItem item in _combo.Items)
            {
                string tag = item.Tag as string;
                if (tag == null || tag.StartsWith("__")) continue;
                var p = Actions.Find(tag);
                if (p != null && p.Value == current.Value && p.Kind == current.Kind) { item.IsSelected = true; return; }
            }

            foreach (ComboBoxItem item in _combo.Items)
            {
                if ((item.Tag as string) == IdCustom) { item.IsSelected = true; break; }
            }
            _text.Text = current.Value ?? "";
        }

        private void UpdateEnabled()
        {
            string tag = SelectedTag();
            bool editable = tag == IdCustom || tag == IdCommand;
            _text.IsEnabled = editable;
            // 录制按钮始终可用。以前只有选了「自定义快捷键…」才能点，用户看到灰按钮
            // 就以为「这个软件录不了快捷键」——点下去自动切到自定义模式就行。
            _record.IsEnabled = !_recording;
        }

        private string SelectedTag()
        {
            var item = _combo.SelectedItem as ComboBoxItem;
            return item == null ? IdNone : (item.Tag as string);
        }

        /// <summary>按 tag 选中下拉项（不触发 SelectedIndex=-1 的中间态）。</summary>
        private bool SelectTag(string tag)
        {
            foreach (ComboBoxItem item in _combo.Items)
            {
                if ((item.Tag as string) == tag) { item.IsSelected = true; return true; }
            }
            return false;
        }

        private void StartRecording()
        {
            // 当前选的是预设动作：先切到「自定义快捷键」，否则录出来的组合键无处安放
            string tag = SelectedTag();
            if (tag != IdCustom && tag != IdCommand)
            {
                SelectTag(IdCustom);
                _text.IsEnabled = true;
                _text.Text = "";
            }

            _recording = true;
            _record.IsEnabled = false;
            _record.Content = "录制中…";
            _hint.Foreground = new SolidColorBrush(Color.FromRgb(0xA7, 0x92, 0xFF));
            _hint.Text = "正在录制……按住修饰键再按主键，例如 Ctrl+C（Esc 取消）";

            // 用系统级键盘钩子录：跟焦点无关，也不怕控件的命令把组合键吃掉
            if (!HotkeyCapture.Start())
            {
                _hint.Text = "键盘钩子没装上，改用窗口内录制：请保持本窗口焦点后按键";
                _hint.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0x95, 0x95));
                Focus();
                Keyboard.Focus(this);
            }
        }

        private void EndRecording(string text, bool ok)
        {
            _recording = false;
            _record.IsEnabled = true;
            _record.Content = "录制按键";
            HotkeyCapture.Stop();
            _hint.Text = text;
            _hint.Foreground = new SolidColorBrush(ok
                ? Color.FromRgb(0x34, 0xD3, 0x99)
                : Color.FromRgb(0x72, 0x77, 0x8F));
        }

        // 钩子回调在钩子线程上，必须切回界面线程再碰控件
        private void OnCaptured(string chord)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _text.Text = chord;
                EndRecording("已录制：" + chord, true);
            }));
        }

        private void OnCaptureCancelled()
        {
            Dispatcher.BeginInvoke(new Action(() => EndRecording("已取消录制", false)));
        }

        private void OnCaptureModifiers(string mods)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_recording) return;
                _hint.Text = string.IsNullOrEmpty(mods)
                    ? "正在录制……按住修饰键再按主键，例如 Ctrl+C（Esc 取消）"
                    : "正在录制……已按下 " + mods + "，再按主键";
            }));
        }

        /// <summary>兜底路径：钩子装不上时才走 WPF 的按键事件。</summary>
        private void OnKeyDownCapture(object sender, KeyEventArgs e)
        {
            if (!_recording || HotkeyCapture.Active) return;
            e.Handled = true;

            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape) { EndRecording("已取消录制", false); return; }
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftShift || key == Key.RightShift ||
                key == Key.LeftAlt || key == Key.RightAlt || key == Key.LWin || key == Key.RWin)
                return;

            string name = KeySender.KeyName(key);
            if (name == null) { _hint.Text = "不支持的按键：" + key; return; }

            var parts = new List<string>();
            var mods = Keyboard.Modifiers;
            if ((mods & ModifierKeys.Control) != 0) parts.Add("Ctrl");
            if ((mods & ModifierKeys.Shift) != 0) parts.Add("Shift");
            if ((mods & ModifierKeys.Alt) != 0) parts.Add("Alt");
            if ((mods & ModifierKeys.Windows) != 0) parts.Add("Win");
            parts.Add(name);

            _text.Text = string.Join("+", parts);
            EndRecording("已录制：" + _text.Text, true);
        }

        private void Confirm()
        {
            string tag = SelectedTag();
            string value = (_text.Text ?? "").Trim();

            ActionSpec candidate;
            if (tag == IdNone) candidate = Actions.None();
            else if (tag == IdCommand)
            {
                if (value.Length == 0) { _hint.Text = "请填写要运行的命令"; return; }
                candidate = new ActionSpec { Kind = "open", Value = value, Display = "运行 " + value };
            }
            else if (tag == IdCustom)
            {
                if (value.Length == 0) { _hint.Text = "请录制或填写按键组合"; return; }
                candidate = new ActionSpec { Kind = "keys", Value = value, Display = value };
            }
            else candidate = Actions.FromPreset(tag);

            // 设置三指手势为有效动作时，再次弹框确认系统三指手势已关闭
            if (_isThreeFinger && candidate.Kind != "none")
            {
                var def = _bindingKey != null ? BindingDefs.Find(_bindingKey) : null;
                string gName = def != null ? def.DirName : "三指轨迹";
                if (!ConfirmThreeFingerConflict(this, gName, candidate.Display))
                    return;
            }

            Result = candidate;
            DialogResult = true;
            Close();
        }
    }
}
