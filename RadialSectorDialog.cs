using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace EdgePad
{
    /// <summary>编辑单个圆盘扇区（一级名称/动作 + 二级外环子项，最多 4 项）。</summary>
    public sealed class RadialSectorDialog : Window
    {
        public RadialItem Result { get; private set; }

        private static readonly Brush BgDark = new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x18));
        private static readonly Brush CardBg = new SolidColorBrush(Color.FromRgb(0x16, 0x18, 0x24));
        private static readonly Brush CardBd = new SolidColorBrush(Color.FromRgb(0x28, 0x2C, 0x42));
        private static readonly Brush InputBg = new SolidColorBrush(Color.FromRgb(0x1C, 0x1F, 0x2E));
        private static readonly Brush InputBd = new SolidColorBrush(Color.FromRgb(0x34, 0x3A, 0x56));
        private static readonly Brush TextPrimary = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7));
        private static readonly Brush TextSub = new SolidColorBrush(Color.FromRgb(0xA6, 0xAE, 0xC6));
        private static readonly Brush TextDim = new SolidColorBrush(Color.FromRgb(0x74, 0x7D, 0x98));
        private static readonly Brush AccentBg = new SolidColorBrush(Color.FromRgb(0x7C, 0x5C, 0xFF));

        private static readonly (string Kind, string Name)[] Kinds = new[]
        {
            ("keys", "快捷键"),
            ("keyseq", "多步快捷键（分号分隔）"),
            ("windowmax", "窗口最大化（直接最大化）"),
            ("windowcycle", "窗口最大化⇄还原"),
            ("topmost", "窗口置顶切换"),
            ("brightness", "调节亮度 (up/down)"),
            ("scroll", "模拟滚轮 (up/down)"),
            ("middleclick", "模拟鼠标中键点击"),
            ("syslock", "锁屏"),
            ("numpad", "数字小键盘开关"),
            ("videomode", "视频模式开关"),
            ("open", "运行命令"),
            ("none", "仅作二级入口 / 留空")
        };

        private static bool IsRadialCompatiblePreset(Actions.Preset p)
        {
            if (p == null) return false;
            return p.Kind != "windowdrag" && p.Kind != "mousedrag" && p.Kind != "middledrag";
        }

        private static List<Actions.Preset> GetRadialPresets()
        {
            var list = new List<Actions.Preset>();
            list.Add(new Actions.Preset { Id = "win.topmost", Name = "窗口置顶（切换）", Kind = "topmost", Value = "" });
            foreach (var p in Actions.Presets)
            {
                if (IsRadialCompatiblePreset(p)) list.Add(p);
            }
            return list;
        }

        private readonly TextBox _txtLabel;
        private readonly ComboBox _cmbKind;
        private readonly TextBox _txtValue;
        private readonly Button _btnRecord;
        private readonly StackPanel _childrenPanel;
        private readonly List<ChildRow> _childRows = new List<ChildRow>();
        private TextBox _recordingTarget;
        private Button _recordingBtn;

        private sealed class ChildRow
        {
            public Border Root;
            public TextBox TxtLabel;
            public ComboBox CmbKind;
            public TextBox TxtValue;
            public Button BtnRecord;
        }

        public RadialSectorDialog(string profileName, int sectorIndex, RadialItem current, bool isAppOverride)
        {
            string dirName = (sectorIndex >= 0 && sectorIndex < RadialSettings.DirectionNames.Length)
                ? RadialSettings.DirectionNames[sectorIndex] : ("扇区 " + sectorIndex);

            Title = "编辑圆盘扇区 · " + profileName + " · " + dirName;
            Width = 540;
            // 固定窗口高度（不再随扇区二级子项数量跳动），内容超出时由内部 ScrollViewer 滚动
            Height = 640;
            MinHeight = 640;
            MaxHeight = 640;
            SizeToContent = SizeToContent.Manual;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = BgDark;
            Foreground = TextPrimary;

            SourceInitialized += (s, e) => ActionDialog.ApplyDarkTitleBar(this);
            PreviewKeyDown += OnWindowPreviewKeyDown;
            HotkeyCapture.Captured += OnHotkeyCaptured;
            HotkeyCapture.Cancelled += OnHotkeyCancelled;
            HotkeyCapture.Modifiers += OnHotkeyModifiers;
            Closed += (s, e) =>
            {
                HotkeyCapture.Captured -= OnHotkeyCaptured;
                HotkeyCapture.Cancelled -= OnHotkeyCancelled;
                HotkeyCapture.Modifiers -= OnHotkeyModifiers;
                HotkeyCapture.Stop();
            };

            var item = current != null ? current.Clone() : new RadialItem();

            var outer = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };

            // 标题提示
            outer.Children.Add(new TextBlock
            {
                Text = profileName + " · " + dirName,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                Margin = new Thickness(0, 0, 0, 4)
            });
            outer.Children.Add(new TextBlock
            {
                Text = isAppOverride
                    ? "应用级配置优先级高于通用配置；留空时将自动继承通用配置对应方向。"
                    : "通用配置作为所有软件的默认兜底，也会被应用级留空扇区继承。",
                FontSize = 11.5,
                Foreground = TextDim,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            });

            // 一级动作卡片
            var l1Card = new Border
            {
                Background = CardBg,
                BorderBrush = CardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, 0, 12)
            };
            var l1Stack = new StackPanel();
            l1Stack.Children.Add(new TextBlock
            {
                Text = "内环主动作（第一层）",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                Margin = new Thickness(0, 0, 0, 10)
            });

            // 复用全部手势内置动作预设
            var rowPreset = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            rowPreset.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
            rowPreset.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowPreset.Children.Add(MakeLabel("内置动作"));
            var cmbPreset = MakePresetCombo((p) =>
            {
                if (p == null) return;
                _txtLabel.Text = ShortenPresetName(p.Name);
                SelectKind(_cmbKind, p.Kind);
                _txtValue.Text = p.Value ?? "";
                SyncValueEnabled(_cmbKind, _txtValue, _btnRecord);
            });
            Grid.SetColumn(cmbPreset, 1);
            rowPreset.Children.Add(cmbPreset);
            l1Stack.Children.Add(rowPreset);

            var row1 = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
            row1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row1.Children.Add(MakeLabel("显示名称"));
            _txtLabel = MakeTextBox(item.Label ?? "");
            Grid.SetColumn(_txtLabel, 1);
            row1.Children.Add(_txtLabel);
            l1Stack.Children.Add(row1);

            var row2 = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
            row2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row2.Children.Add(MakeLabel("动作类型"));
            _cmbKind = MakeKindCombo(item.Action != null ? item.Action.Kind : "none");
            Grid.SetColumn(_cmbKind, 1);
            row2.Children.Add(_cmbKind);
            l1Stack.Children.Add(row2);

            var row3 = new Grid();
            row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
            row3.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row3.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row3.Children.Add(MakeLabel("按键 / 参数"));
            _txtValue = MakeTextBox(item.Action != null ? item.Action.Value : "");
            Grid.SetColumn(_txtValue, 1);
            row3.Children.Add(_txtValue);

            _btnRecord = MakeSmallButton("录制", false);
            _btnRecord.Margin = new Thickness(8, 0, 0, 0);
            _btnRecord.Click += (s, e) => ToggleRecord(_txtValue, _btnRecord);
            Grid.SetColumn(_btnRecord, 2);
            row3.Children.Add(_btnRecord);
            l1Stack.Children.Add(row3);

            _cmbKind.SelectionChanged += (s, e) => SyncValueEnabled(_cmbKind, _txtValue, _btnRecord);
            SyncValueEnabled(_cmbKind, _txtValue, _btnRecord);

            l1Card.Child = l1Stack;
            outer.Children.Add(l1Card);

            // 二级外环子项卡片
            var l2Card = new Border
            {
                Background = CardBg,
                BorderBrush = CardBd,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, 0, 14)
            };
            var l2Stack = new StackPanel();

            var l2Head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var btnAddChild = MakeSmallButton("+ 添加二级项", false);
            btnAddChild.Click += (s, e) =>
            {
                if (_childRows.Count >= 4) return;
                AddChildRow(new RadialItem { Label = "子项", Action = new ActionSpec { Kind = "keys", Value = "", Display = "" } });
            };
            DockPanel.SetDock(btnAddChild, Dock.Right);
            l2Head.Children.Add(btnAddChild);
            l2Head.Children.Add(new TextBlock
            {
                Text = "外环二级子项（最多 4 项，外推自动展开）",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });
            l2Stack.Children.Add(l2Head);

            _childrenPanel = new StackPanel();
            l2Stack.Children.Add(_childrenPanel);

            if (item.Children != null)
            {
                foreach (var c in item.Children)
                {
                    if (_childRows.Count >= 4) break;
                    AddChildRow(c);
                }
            }

            l2Card.Child = l2Stack;
            outer.Children.Add(l2Card);

            // 底部按钮栏
            var btnBar = new DockPanel { LastChildFill = false };
            if (isAppOverride)
            {
                var btnClear = MakeSmallButton("清空（继承通用）", false);
                btnClear.Click += (s, e) =>
                {
                    Result = new RadialItem { Label = "", Action = Actions.None() };
                    DialogResult = true;
                };
                DockPanel.SetDock(btnClear, Dock.Left);
                btnBar.Children.Add(btnClear);
            }

            var btnOk = MakeSmallButton("确定保存", true);
            btnOk.Padding = new Thickness(18, 6, 18, 6);
            btnOk.Click += OnSaveClick;
            DockPanel.SetDock(btnOk, Dock.Right);
            btnBar.Children.Add(btnOk);

            var btnCancel = MakeSmallButton("取消", false);
            btnCancel.Margin = new Thickness(0, 0, 8, 0);
            btnCancel.Padding = new Thickness(14, 6, 14, 6);
            btnCancel.Click += (s, e) => { DialogResult = false; };
            DockPanel.SetDock(btnCancel, Dock.Right);
            btnBar.Children.Add(btnCancel);

            outer.Children.Add(btnBar);

            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = outer
            };
        }

        private void AddChildRow(RadialItem child)
        {
            var rowBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x12, 0x14, 0x1E)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x25, 0x29, 0x3E)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var txtLabel = MakeTextBox(child != null ? (child.Label ?? "") : "");
            txtLabel.Margin = new Thickness(0, 0, 5, 0);
            txtLabel.ToolTip = "二级项名称";
            Grid.SetColumn(txtLabel, 0);
            grid.Children.Add(txtLabel);

            var cmbKind = MakeKindCombo(child != null && child.Action != null ? child.Action.Kind : "keys");
            cmbKind.Margin = new Thickness(0, 0, 5, 0);
            Grid.SetColumn(cmbKind, 1);
            grid.Children.Add(cmbKind);

            var txtVal = MakeTextBox(child != null && child.Action != null ? (child.Action.Value ?? "") : "");
            txtVal.Margin = new Thickness(0, 0, 5, 0);
            txtVal.ToolTip = "快捷键或参数（如 Ctrl+Shift+V 或 Ctrl+L;Ctrl+C）";
            Grid.SetColumn(txtVal, 2);
            grid.Children.Add(txtVal);

            var btnRec = MakeSmallButton("录", false);
            btnRec.Padding = new Thickness(7, 3, 7, 3);
            btnRec.Margin = new Thickness(0, 0, 4, 0);
            btnRec.Click += (s, e) => ToggleRecord(txtVal, btnRec);
            Grid.SetColumn(btnRec, 4);
            grid.Children.Add(btnRec);

            var btnPreset = MakeSmallButton("预设", false);
            btnPreset.Padding = new Thickness(6, 3, 6, 3);
            btnPreset.Margin = new Thickness(0, 0, 4, 0);
            btnPreset.ToolTip = "从手势内置动作中选择";
            btnPreset.Click += (s, e) => ShowPresetMenu(btnPreset, (p) =>
            {
                txtLabel.Text = ShortenPresetName(p.Name);
                SelectKind(cmbKind, p.Kind);
                txtVal.Text = p.Value ?? "";
                SyncValueEnabled(cmbKind, txtVal, btnRec);
            });
            Grid.SetColumn(btnPreset, 3);
            grid.Children.Add(btnPreset);

            var row = new ChildRow
            {
                Root = rowBorder,
                TxtLabel = txtLabel,
                CmbKind = cmbKind,
                TxtValue = txtVal,
                BtnRecord = btnRec
            };

            var btnDel = MakeSmallButton("×", false);
            btnDel.Padding = new Thickness(7, 3, 7, 3);
            btnDel.Click += (s, e) =>
            {
                _childRows.Remove(row);
                _childrenPanel.Children.Remove(rowBorder);
            };
            Grid.SetColumn(btnDel, 5);
            grid.Children.Add(btnDel);

            cmbKind.SelectionChanged += (s, e) => SyncValueEnabled(cmbKind, txtVal, btnRec);
            SyncValueEnabled(cmbKind, txtVal, btnRec);

            rowBorder.Child = grid;
            _childRows.Add(row);
            _childrenPanel.Children.Add(rowBorder);
        }

        private void OnSaveClick(object sender, RoutedEventArgs e)
        {
            StopRecord();
            string label = (_txtLabel.Text ?? "").Trim();
            string kind = SelectedKind(_cmbKind);
            string val = (_txtValue.Text ?? "").Trim();

            var res = new RadialItem
            {
                Label = label,
                Action = BuildSpec(kind, val, label),
                Children = new List<RadialItem>()
            };

            foreach (var r in _childRows)
            {
                string cl = (r.TxtLabel.Text ?? "").Trim();
                string ck = SelectedKind(r.CmbKind);
                string cv = (r.TxtValue.Text ?? "").Trim();
                if (string.IsNullOrEmpty(cl) && ck == "none") continue;
                res.Children.Add(new RadialItem
                {
                    Label = string.IsNullOrEmpty(cl) ? cv : cl,
                    Action = BuildSpec(ck, cv, cl)
                });
            }

            Result = res;
            DialogResult = true;
        }

        private static ActionSpec BuildSpec(string kind, string val, string label)
        {
            if (string.IsNullOrEmpty(kind) || kind == "none") return Actions.None();
            if (kind == "windowmax") return new ActionSpec { Kind = "windowmax", Value = "", Display = "窗口最大化", Enabled = true };
            if (kind == "windowcycle") return new ActionSpec { Kind = "windowcycle", Value = "", Display = "最大化⇄还原", Enabled = true };
            if (kind == "topmost") return new ActionSpec { Kind = "topmost", Value = "", Display = "窗口置顶", Enabled = true };
            if (kind == "middleclick") return new ActionSpec { Kind = "middleclick", Value = "", Display = "模拟中键点击", Enabled = true };
            if (kind == "syslock") return new ActionSpec { Kind = "syslock", Value = "", Display = "锁屏", Enabled = true };
            if (kind == "numpad") return new ActionSpec { Kind = "numpad", Value = "toggle", Display = "数字小键盘", Enabled = true };
            if (kind == "videomode") return new ActionSpec { Kind = "videomode", Value = "toggle", Display = "视频模式", Enabled = true };
            return new ActionSpec
            {
                Kind = kind,
                Value = val,
                Display = string.IsNullOrEmpty(label) ? val : (label + " (" + val + ")"),
                Enabled = true
            };
        }

        private void ToggleRecord(TextBox target, Button btn)
        {
            if (_recordingTarget == target)
            {
                StopRecord();
                return;
            }
            StopRecord();
            _recordingTarget = target;
            _recordingBtn = btn;
            btn.Content = "请按键…";
            btn.Background = AccentBg;

            // 始终将焦点收回窗口，保证即使底层钩子被静默拦截时 PreviewKeyDown 也能可靠兜底
            Focusable = true;
            Focus();
            Keyboard.Focus(this);

            // 优先使用系统级键盘钩子录制（不受中文输入法、焦点控件或系统组合键拦截影响）
            HotkeyCapture.Start();
        }

        private void StopRecord()
        {
            HotkeyCapture.Stop();
            if (_recordingBtn != null)
            {
                _recordingBtn.Content = _recordingBtn == _btnRecord ? "录制" : "录";
                _recordingBtn.Background = InputBg;
            }
            _recordingTarget = null;
            _recordingBtn = null;
        }

        private void OnHotkeyCaptured(string chord)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_recordingTarget == null) return;
                _recordingTarget.Text = chord;
                StopRecord();
            }));
        }

        private void OnHotkeyCancelled()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_recordingTarget == null) return;
                StopRecord();
            }));
        }

        private void OnHotkeyModifiers(string mods)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_recordingTarget == null || _recordingBtn == null) return;
                _recordingBtn.Content = string.IsNullOrEmpty(mods) ? "请按键…" : (mods + "+…");
            }));
        }

        private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            // 不再因 HotkeyCapture.Active == true 而提前 return：钩子生效时会吞掉按键，
            // 能落到这里说明钩子未拦截到，必须由窗口兜底完成录制与 Esc 取消。
            if (_recordingTarget == null) return;
            e.Handled = true;
            Key k = e.Key == Key.System ? e.SystemKey
                  : e.Key == Key.ImeProcessed ? e.ImeProcessedKey
                  : e.Key == Key.DeadCharProcessed ? e.DeadCharProcessedKey
                  : e.Key;
            if (k == Key.Escape) { StopRecord(); return; }
            if (k == Key.LeftCtrl || k == Key.RightCtrl || k == Key.LeftAlt || k == Key.RightAlt
                || k == Key.LeftShift || k == Key.RightShift || k == Key.LWin || k == Key.RWin)
                return;

            string keyName = KeySender.KeyName(k);
            if (string.IsNullOrEmpty(keyName)) return;

            var parts = new List<string>();
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 || HotkeyCapture.IsModifierDown(0x11) || HotkeyCapture.IsModifierDown(0xA2) || HotkeyCapture.IsModifierDown(0xA3)) parts.Add("Ctrl");
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 || HotkeyCapture.IsModifierDown(0x10) || HotkeyCapture.IsModifierDown(0xA0) || HotkeyCapture.IsModifierDown(0xA1)) parts.Add("Shift");
            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0 || HotkeyCapture.IsModifierDown(0x12) || HotkeyCapture.IsModifierDown(0xA4) || HotkeyCapture.IsModifierDown(0xA5)) parts.Add("Alt");
            if ((Keyboard.Modifiers & ModifierKeys.Windows) != 0 || HotkeyCapture.IsModifierDown(0x5B) || HotkeyCapture.IsModifierDown(0x5C)) parts.Add("Win");
            parts.Add(keyName);

            _recordingTarget.Text = string.Join("+", parts);
            StopRecord();
        }

        private static string SelectedKind(ComboBox cmb)
        {
            int idx = cmb.SelectedIndex;
            if (idx < 0 || idx >= Kinds.Length) return "none";
            return Kinds[idx].Kind;
        }

        private static void SyncValueEnabled(ComboBox cmb, TextBox txt, Button btnRec)
        {
            string k = SelectedKind(cmb);
            bool needVal = (k == "keys" || k == "keyseq" || k == "open" || k == "brightness" || k == "scroll");
            txt.IsEnabled = needVal;
            txt.Opacity = needVal ? 1.0 : 0.45;
            btnRec.IsEnabled = (k == "keys");
            btnRec.Opacity = (k == "keys") ? 1.0 : 0.4;
        }

        private static void SelectKind(ComboBox cmb, string kind)
        {
            for (int i = 0; i < Kinds.Length; i++)
            {
                if (string.Equals(Kinds[i].Kind, kind, StringComparison.OrdinalIgnoreCase))
                {
                    cmb.SelectedIndex = i;
                    return;
                }
            }
        }

        private static string ShortenPresetName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            int p = name.IndexOf('（');
            if (p > 0) return name.Substring(0, p).Trim();
            return name.Trim();
        }

        private static ComboBox MakePresetCombo(Action<Actions.Preset> onPick)
        {
            var presets = GetRadialPresets();
            var cmb = new ComboBox { FontSize = 11.5 };
            cmb.Items.Add("— 点击直接套用手势内置动作 —");
            foreach (var p in presets)
            {
                string extra = !string.IsNullOrEmpty(p.Value) ? ("  (" + p.Value + ")") : "";
                cmb.Items.Add(p.Name + extra);
            }
            cmb.SelectedIndex = 0;
            cmb.SelectionChanged += (s, e) =>
            {
                int idx = cmb.SelectedIndex;
                if (idx <= 0 || idx - 1 >= presets.Count) return;
                onPick(presets[idx - 1]);
                cmb.SelectedIndex = 0;
            };
            return cmb;
        }

        private static void ShowPresetMenu(Button anchor, Action<Actions.Preset> onPick)
        {
            var menu = new ContextMenu();
            foreach (var p in GetRadialPresets())
            {
                var preset = p;
                string extra = !string.IsNullOrEmpty(preset.Value) ? (" (" + preset.Value + ")") : "";
                var mi = new MenuItem { Header = preset.Name + extra };
                mi.Click += (s, e) => onPick(preset);
                menu.Items.Add(mi);
            }
            menu.PlacementTarget = anchor;
            menu.IsOpen = true;
        }

        private static TextBlock MakeLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                Foreground = TextSub,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private static TextBox MakeTextBox(string text)
        {
            return new TextBox
            {
                Text = text,
                Background = InputBg,
                Foreground = TextPrimary,
                BorderBrush = InputBd,
                BorderThickness = new Thickness(1),
                CaretBrush = TextPrimary,
                Padding = new Thickness(7, 4, 7, 4),
                FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center
            };
        }

        private static ComboBox MakeKindCombo(string currentKind)
        {
            var cmb = new ComboBox { FontSize = 11.5 };
            int sel = 0;
            for (int i = 0; i < Kinds.Length; i++)
            {
                cmb.Items.Add(Kinds[i].Name);
                if (string.Equals(Kinds[i].Kind, currentKind, StringComparison.OrdinalIgnoreCase))
                    sel = i;
            }
            cmb.SelectedIndex = sel;
            return cmb;
        }

        private static Button MakeSmallButton(string text, bool primary)
        {
            return new Button
            {
                Content = text,
                Background = primary ? AccentBg : InputBg,
                Foreground = TextPrimary,
                BorderBrush = primary ? AccentBg : InputBd,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11.5,
                Cursor = Cursors.Hand
            };
        }
    }

    /// <summary>新建或编辑应用级圆盘配置（名称、进程名列表、可选标题关键词）。</summary>
    public sealed class RadialAppProfileDialog : Window
    {
        public string ProfileName { get; private set; }
        public List<string> Processes { get; private set; }
        public List<string> TitleKeywords { get; private set; }

        public RadialAppProfileDialog(RadialProfile existing = null)
        {
            Title = existing == null ? "新建应用圆盘配置" : ("编辑应用配置 · " + existing.Name);
            Width = 440;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x18));
            Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7));
            SourceInitialized += (s, e) => ActionDialog.ApplyDarkTitleBar(this);

            var root = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
            root.Children.Add(new TextBlock
            {
                Text = "显示名称（展示在圆盘中心，如 Photoshop / Notion）",
                Foreground = new SolidColorBrush(Color.FromRgb(0xA6, 0xAE, 0xC6)),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 0, 5)
            });
            var txtName = new TextBox
            {
                Text = existing != null ? existing.Name : "",
                Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1F, 0x2E)),
                Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x34, 0x3A, 0x56)),
                CaretBrush = Brushes.White,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 12)
            };
            root.Children.Add(txtName);

            root.Children.Add(new TextBlock
            {
                Text = "进程名（多个用逗号分隔，不区分大小写，如 photoshop, code）",
                Foreground = new SolidColorBrush(Color.FromRgb(0xA6, 0xAE, 0xC6)),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 0, 5)
            });
            var txtProcs = new TextBox
            {
                Text = existing != null && existing.Processes != null ? string.Join(", ", existing.Processes) : "",
                Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1F, 0x2E)),
                Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x34, 0x3A, 0x56)),
                CaretBrush = Brushes.White,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 12)
            };
            root.Children.Add(txtProcs);

            root.Children.Add(new TextBlock
            {
                Text = "窗口标题关键词（可选，用于区分浏览器内的特定网页应用）",
                Foreground = new SolidColorBrush(Color.FromRgb(0xA6, 0xAE, 0xC6)),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 0, 5)
            });
            var txtTitles = new TextBox
            {
                Text = existing != null && existing.TitleKeywords != null ? string.Join(", ", existing.TitleKeywords) : "",
                Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1F, 0x2E)),
                Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x34, 0x3A, 0x56)),
                CaretBrush = Brushes.White,
                Padding = new Thickness(8, 5, 8, 5),
                Margin = new Thickness(0, 0, 0, 16)
            };
            root.Children.Add(txtTitles);

            var bar = new DockPanel { LastChildFill = false };
            var btnOk = new Button
            {
                Content = "确定",
                Background = new SolidColorBrush(Color.FromRgb(0x7C, 0x5C, 0xFF)),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(18, 6, 18, 6),
                Cursor = Cursors.Hand
            };
            btnOk.Click += (s, e) =>
            {
                string nm = (txtName.Text ?? "").Trim();
                var procs = SplitCsv(txtProcs.Text);
                if (string.IsNullOrEmpty(nm) || procs.Count == 0)
                {
                    MessageBox.Show(this, "请至少填写名称和进程名。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                ProfileName = nm;
                Processes = procs;
                TitleKeywords = SplitCsv(txtTitles.Text);
                DialogResult = true;
            };
            DockPanel.SetDock(btnOk, Dock.Right);
            bar.Children.Add(btnOk);

            var btnCancel = new Button
            {
                Content = "取消",
                Background = new SolidColorBrush(Color.FromRgb(0x1C, 0x1F, 0x2E)),
                Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0xF1, 0xF7)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x34, 0x3A, 0x56)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 6, 14, 6),
                Margin = new Thickness(0, 0, 8, 0),
                Cursor = Cursors.Hand
            };
            btnCancel.Click += (s, e) => { DialogResult = false; };
            DockPanel.SetDock(btnCancel, Dock.Right);
            bar.Children.Add(btnCancel);

            root.Children.Add(bar);
            Content = root;
        }

        private static List<string> SplitCsv(string raw)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            foreach (var p in raw.Split(new[] { ',', '，', ';', '；' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = p.Trim();
                if (t.Length > 0) list.Add(t);
            }
            return list;
        }
    }
}
