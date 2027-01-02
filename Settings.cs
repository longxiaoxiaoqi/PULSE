using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Noun
{
    internal sealed class Settings : DisplayForm
    {
        readonly Preferences p;
        public readonly string Before;
        internal event Action Changed;
        event Action Translate;
        void Localize(Action update) { Translate += update; update(); }

        void Apply()
        {
            try { Json.Save(Preferences.FileName, p); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(this, T("设置已生效，但未能保存。", "Changes applied but could not be saved.") + Environment.NewLine + ex.Message, "PULSE");
            }
            Changed?.Invoke();
        }
        readonly Color ink = Draw.C(0x163744), teal = Draw.C(0x08776e), muted = Draw.C(0x425f6d);
        readonly Panel main = new Panel(), sources = new Panel();
        string T(string zh, string en) => p.T(zh, en);

        readonly Bitmap logo;
        readonly bool shortcutAvailable;
        readonly int footer;
        const int PageWidth = 512;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // Form.DoubleBuffered alone does not include the child HWNDs.
                cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
                return cp;
            }
        }

        public Settings(Engine e, bool hotkey, StartupShortcut startup = null)
        {
            SuspendLayout();
            p = e.P;
            startup = startup ?? new StartupShortcut();
            shortcutAvailable = hotkey;
            DoubleBuffered = true;
            using (var icon = Draw.Icon(96)) logo = icon.ToBitmap();
            Disposed += (o, a) => logo.Dispose();
            Before = p.Root;
            Localize(() => Text = T("PULSE   设置", "PULSE   Settings"));
            Icon = Draw.Icon();

            ForeColor = ink;
            BackColor = Color.White;
            MaximizeBox = MinimizeBox = false;

            var screens = Screen.AllScreens;
            int extra = screens.Length > 1 ? 51 : 0;
            footer = 503 + extra;
            ClientSize = new Size(PageWidth, footer + 72);
            foreach (var page in new[] { main, sources })
            {
                page.SetBounds(0, 68, PageWidth, footer - 68);
                page.BackColor = Color.Transparent;
                page.Paint += (o, a) => PaintPage(a.Graphics, o == main, extra);
                Controls.Add(page);
            }
            sources.Visible = false;
            var close = ButtonAt(this, "", 459, 17, 34);
            Localize(() => close.AccessibleName = T("关闭", "Close"));
            CancelButton = close;
            close.DialogResult = DialogResult.Cancel;
            close.TabStop = false;
            LabelAt(main, () => T("组件位置", "Widget position"), 24, 0, 410, 20).ForeColor = muted;
            int previousStyle = p.Style;
            bool legacy = previousStyle >= 3 && previousStyle <= 5;
            int[] styles = legacy ? new[] { 0, 1, 2, 6, 7, previousStyle } : new[] { 0, 1, 2, 6, 7 };
            string Styles()
            {
                string list = T("贴顶|悬浮|双环|流光|月弧", "Top|Float|Rings|Flow|Arc");
                if (legacy)
                    list += "|" + T("贴边|任务栏|底部", "Edge|Bar|Base").Split('|')[previousStyle - 3];
                return list;
            }
            Choice(() => T("位置", "Position"), Styles, 28, Array.IndexOf(styles, p.Style),
                i => p.Style = styles[i], styles);
            Choice(() => T("语言", "Language"), () => "简体中文|English", 141, p.English ? 1 : 0, i =>
            {
                p.English = i == 1;
                Translate();
                Invalidate(true);
            });
            Choice(() => T("主金额", "Value"), () => T("额度剩余|今日 Token", "Quota left|Tokens today"),
                192, p.TokenPrimary ? 1 : 0, i => p.TokenPrimary = i == 1);
            ComboBox monitor = null;
            if (extra > 0)
            {
                LabelAt(main, () => T("显示器", "Display"), 40, 243, 110, 34);
                monitor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                monitor.SetBounds(214, 247, 258, 28);
                monitor.Items.Add("");
                Localize(() => monitor.Items[0] = T("跟随主屏", "Primary display"));
                for (int i = 0; i < screens.Length; i++)
                    monitor.Items.Add((i + 1) + "    " + screens[i].Bounds.Width + " × " + screens[i].Bounds.Height);
                monitor.SelectedIndex = Array.FindIndex(screens, s => s.DeviceName == p.Monitor) + 1;
                main.Controls.Add(monitor);
                monitor.SelectionChangeCommitted += (s,a) =>
                {
                    if (monitor.SelectedIndex < 0) return;
                    string name = monitor.SelectedIndex == 0 ? "" : screens[monitor.SelectedIndex-1].DeviceName;
                    if (p.Monitor == name) return;
                    p.Monitor = name;
                    Apply();
                };
            }
            var shrink = Check(main, () => T("最大化或全屏时收成细条", "Collapse on maximize or full screen"), 245 + extra, !p.NoShrink);
            var marker = Check(main, () => T("显示剩余时间刻度点", "Show remaining time marker"), 296 + extra, !p.HideTimeMarker);
            marker.Name = "TimeMarker";
            shrink.CheckedChanged += (s,a) => { p.NoShrink = !shrink.Checked; Apply(); };
            marker.CheckedChanged += (s,a) => { p.HideTimeMarker = !marker.Checked; Apply(); };
            bool started = false, replaces = false;
            var auto = Check(main, () => T("开机自启动", "Start at sign-in"), 347 + extra, false);
            auto.Name = "AutoStart";
            try
            {
                auto.Checked = started = startup.Enabled;
                replaces = !started && startup.Registered;
            }
            catch (Exception) { auto.Enabled = false; }
            void StartupLabel()
            {
                auto.Text = !auto.Enabled ? T("开机自启动（无法读取启动项）", "Start at sign-in (shortcut unavailable)")
                    : replaces ? T("开机自启动（开启后替换旧路径）", "Start at sign-in (replaces previous path)")
                    : T("开机自启动", "Start at sign-in");
            }
            Localize(StartupLabel);
            auto.CheckedChanged += (s,a) =>
            {
                if (!auto.Enabled || auto.Checked == started) return;
                try
                {
                    startup.Set(auto.Checked);
                    started = auto.Checked;
                    replaces = false;
                    StartupLabel();
                }
                catch (Exception ex)
                {
                    auto.Checked = started;
                    MessageBox.Show(this, T("无法更改开机自启动。", "Could not change startup.") + Environment.NewLine + ex.Message, "PULSE");
                }
            };

            LabelAt(sources, () => T("数据源", "Sources"), 24, 0, 430, 28, true);
            LabelAt(sources, () => T("留空时自动查找。只选择可信的官方 codex.exe。", "Leave blank for defaults. Use only the official codex.exe."), 24, 30, 465, 24).ForeColor = muted;
            var rpc = Check(sources, () => T("从 Codex 账户更新额度", "Read quota from Codex"), 78, !p.DisableRpc);
            var account = Check(sources, () => T("图表优先使用账户日汇总", "Prefer account daily totals in charts"), 129, p.AccountDays);
            rpc.CheckedChanged += (s,a) => { p.DisableRpc = !rpc.Checked; Apply(); };
            account.CheckedChanged += (s,a) => { p.AccountDays = account.Checked; Apply(); };
            TextBox exe = null, home = null;
            void PathSelected()
            {
                FinishPaths();
                if (Before != p.Root) Close();
            }
            exe = PathField(() => T("程序", "CLI"), 188, p.Exe, true, PathSelected);
            home = PathField(() => T("数据目录", "Home"), 239, p.Home, false, PathSelected);
            var status = LabelAt(sources, () => e.RpcStatus, 40, 297, 432, 26);
            status.ForeColor = muted;
            var refresh = new Timer { Interval = 500 };
            refresh.Tick += (s,a) => status.Text = e.RpcStatus;
            sources.VisibleChanged += (s,a) => refresh.Enabled = sources.Visible;
            Disposed += (s,a) => refresh.Dispose();
            LabelAt(sources, () => T("会话文件 ", "Files ") + e.FileCount + T("   ·   跳过 ", "   ·   Skipped ") + e.Errors
                + T("   ·   未计价 ", "   ·   Unpriced ") + e.UnknownCount, 40, 326, 432, 26).ForeColor = muted;
            var more = ButtonAt(this, "", 22, footer + 18, 126);
            more.ForeColor = teal;
            more.TextAlign = ContentAlignment.MiddleLeft;
            void Page(bool data)
            {
                sources.Visible = data;
                main.Visible = !data;
                more.Text = data ? T("‹  返回", "‹  Back") : T("数据源  ›", "Sources  ›");
            }
            Localize(() => Page(false));
            // Only paths need an editing boundary. Never save a partial directory on each keystroke.
            void FinishPaths()
            {
                string path = exe.Text.Trim(), root = home.Text.Trim();
                if (path != p.Exe && path != "" && (!Path.IsPathRooted(path) || !File.Exists(path)
                    || !Path.GetFileName(path).Equals("codex.exe", StringComparison.OrdinalIgnoreCase)))
                {
                    exe.Text = path = p.Exe;
                    MessageBox.Show(this, T("请选择有效的 codex.exe", "Select a valid codex.exe"));
                }
                if (root != p.Home && root != "" && (!Path.IsPathRooted(root) || !Directory.Exists(root)))
                {
                    home.Text = root = p.Home;
                    MessageBox.Show(this, T("数据目录不存在", "Missing directory"));
                }
                if (path == p.Exe && root == p.Home) return;
                p.Exe = path;
                p.Home = root;
                Apply();
            }
            more.Click += (s,a) =>
            {
                if (sources.Visible) FinishPaths();
                if (Before != p.Root) Close();
                else Page(!sources.Visible);
            };
            FormClosing += (s,a) => { if (sources.Visible && a.CloseReason == CloseReason.UserClosing) FinishPaths(); };
            foreach (var box in new[]{exe,home})
            {
                box.KeyDown += (s,a) =>
                {
                    if (a.KeyCode != Keys.Enter) return;
                    a.SuppressKeyPress = true;
                    PathSelected();
                };
            }
            CaptureLayout(this);
            PrepareDisplay(ClientSize);
            ResumeLayout(true);
        }

        readonly Dictionary<Control, Rectangle> logical = new Dictionary<Control, Rectangle>();
        Label headingLabel;
        Font normalFont, headingFont;

        static int PixelSize(int size, float scale) => Math.Max(1, (int)Math.Round(size * scale));

        // Scale the artwork continuously, but give GDI whole device pixels for text.
        static void UiText(Graphics g, string text, float x, float y, float w, float h,
            int size, Color color, bool bold = false, int align = 0)
        {
            float scale;
            using (var matrix = g.Transform) scale = matrix.Elements[0];
            int Px(float v) => (int)Math.Round(v * scale);
            var bounds = Rectangle.FromLTRB(Px(x), Px(y), Px(x + w), Px(y + h));
            // Bounds already use device pixels. Reapplying the scaled GDI+ clip to the
            // buffered control DC cuts off the bottom of the card captions above 100%.
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            if (align == 1) flags |= TextFormatFlags.HorizontalCenter;
            var state = g.Save();
            try
            {
                g.ResetTransform();
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                using (var font = new Font("Microsoft YaHei UI", PixelSize(size, scale),
                    bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
                    TextRenderer.DrawText(g, text, font, bounds, color, flags);
            }
            finally { g.Restore(state); }
        }

        void CaptureLayout(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                logical[child] = child.Bounds;
                CaptureLayout(child);
            }
        }

        protected override void LayoutContent(float scale)
        {
            // Rebuild from original coordinates so repeated monitor changes never compound rounding.
            // WinForms keeps the existing Font when the rounded pixel size is unchanged.
            void ResizeFont(Control control, ref Font owned, int size, FontStyle style)
            {
                int pixels = PixelSize(size, scale);
                if (owned != null && owned.Size == pixels) return;
                var previous = owned;
                control.Font = owned = new Font("Microsoft YaHei UI", pixels, style, GraphicsUnit.Pixel);
                previous?.Dispose();
            }
            ResizeFont(this, ref normalFont, 13, FontStyle.Regular);
            ResizeFont(headingLabel, ref headingFont, 18, FontStyle.Bold);
            int Px(int n) => (int)Math.Round(n * scale);
            foreach (var item in logical)
            {
                var box = item.Value;
                item.Key.Bounds = Rectangle.FromLTRB(Px(box.Left), Px(box.Top), Px(box.Right), Px(box.Bottom));
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                normalFont?.Dispose();
                headingFont?.Dispose();
            }
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x84 && m.Result == (IntPtr)1) // WM_NCHITTEST, HTCLIENT
            {
                var pt = PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
                if (pt.Y < 68f * ClientSize.Width / PageWidth && pt.X < 450f * ClientSize.Width / PageWidth)
                    m.Result = (IntPtr)2;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            Draw.Setup(g);
            float scale = ClientSize.Width / (float)PageWidth;
            var state = g.Save();
            g.ScaleTransform(scale, scale);
            using (var fill = new LinearGradientBrush(new Rectangle(0, 0, PageWidth, footer + 72), Draw.C(0xfbffff), Draw.C(0xebf3f9), 40f))
                g.FillRectangle(fill, 0, 0, PageWidth + 2, footer + 74);
            g.DrawImage(logo, 23, 20, 28, 28);
            UiText(g, "P U L S E", 59, 14, 100, 38, 17, ink, true);
            Draw.Box(g, Draw.C(0xcfdee7), 155, 24, 1, 20);
            UiText(g, T("设置", "Settings"), 167, 14, 200, 38, 14, ink, true);
            Draw.Box(g, Draw.C(0xdbe7ed), 22, footer, 468, 1);
            g.Restore(state);
        }

        void PaintPage(Graphics g, bool primary, int extra)
        {
            Draw.Setup(g);
            float scale = main.Width / (float)PageWidth;
            var state = g.Save();
            g.ScaleTransform(scale, scale);
            void Rule(float y) => Draw.Box(g, Draw.C(0xe7eff3), 40, y, 432, 1);
            if (primary)
            {
                Draw.Box(g, Color.White, 22, 133, 468, 255 + extra, 15);
                for (int y = 184; y < 388 + extra; y += 51) Rule(y);
                int top = 388 + extra;
                string hint = shortcutAvailable ? T("显示或隐藏组件", "Show or hide widget")
                    : T("快捷键已占用，单击托盘图标切换显示", "Shortcut in use. Click the tray icon to toggle.");
                UiText(g, hint, 38, top, 440, 46, 13, muted);
                if (shortcutAvailable)
                {
                    int x = 348;
                    foreach (string key in new[] { "Ctrl", "Alt", "N" })
                    {
                        int width = key == "N" ? 23 : 33;
                        Draw.Box(g, Draw.C(0xdce7ed), x, top + 12, width, 23, 5);
                        Draw.Box(g, Color.White, x + 1, top + 13, width - 2, 20, 4);
                        UiText(g, key, x, top + 11, width, 23, 11, muted, true, 1);
                        if (key != "N") UiText(g, "+", x + width, top + 11, 17, 23, 12, muted, false, 1);
                        x += width + 17;
                    }
                }
            }
            else
            {
                Draw.Box(g, Color.White, 22, 67, 468, 102, 15);
                Rule(118);
                Draw.Box(g, Color.White, 22, 179, 468, 103, 15);
                Rule(230);
            }
            g.Restore(state);
        }

        Label LabelAt(Control page, Func<string> text, int x, int y, int w, int h, bool heading = false)
        {
            var label = new Label { BackColor = Color.Transparent, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
            Localize(() => label.Text = text());
            page.Controls.Add(label);
            if (heading) headingLabel = label;
            label.SetBounds(x, y, w, h);
            return label;
        }

        // Flat WinForms buttons may reuse a buffer without painting transparent corners.
        static void PaintBackdrop(Control control, Graphics g)
        {
            var form = control.FindForm();
            if (form == null) { g.Clear(Color.White); return; }
            int x = 0, y = 0;
            for (var c = control; c != form; c = c.Parent)
            {
                x += c.Left;
                y += c.Top;
            }
            var bounds = new Rectangle(-x, -y, form.ClientSize.Width, form.ClientSize.Height);
            using (var brush = new LinearGradientBrush(bounds, Draw.C(0xfbffff), Draw.C(0xebf3f9), 40f))
                g.FillRectangle(brush, control.ClientRectangle);
        }

        sealed class Segment : RadioButton
        {
            public int Position = -1;

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                Draw.Setup(g);
                bool hover = ClientRectangle.Contains(PointToClient(Cursor.Position));
                if (Position >= 0) PaintBackdrop(this, g);
                float k = Height / (Position < 0 ? 29f : 91f);
                g.ScaleTransform(k, k);
                float w = Width / k;
                if (Position < 0)
                {
                    g.Clear(Draw.C(0xebf1f5));
                    if (Checked || hover) Draw.Box(g, Checked ? Color.White : Draw.C(0xf5fbff), 0, 0, w, 29, 8);
                    UiText(g, Text, 0, 0, w, 29, 13, ForeColor, Checked, 1);
                }
                else
                {
                    FineArt.Paint(g, new RectangleF(0,0,w,91), new { Position, Checked, hover }, layer =>
                    {
                        using (var path = Draw.Shape(.5f, .5f, w - 1, 90, 13))
                        using (var fill = new LinearGradientBrush(new RectangleF(0, 0, w, 91),
                            Checked ? Draw.C(0xd8f6ef) : Color.White, Checked ? Draw.C(0xecfaf7) : Draw.C(0xfafdff), 30f))
                        using (var border = new Pen(Checked || hover ? Draw.C(0x78cfc1) : Color.White))
                        {
                            layer.FillPath(fill, path);
                            layer.DrawPath(border, path);
                        }
                        float x = w / 2 - 30;
                        using (var path = Draw.Shape(x, 15, 60, 35, 5))
                        using (var pen = new Pen(Checked ? Draw.C(0x07877e) : Draw.C(0x6483a0), 1.5f))
                        {
                            layer.FillPath(Brushes.White, path);
                            layer.DrawPath(pen, path);
                            layer.DrawLine(pen, x + 30, 50, x + 30, 55);
                            layer.DrawLine(pen, x + 20, 55, x + 40, 55);
                            if (Position == 2)
                            {
                                pen.Width = 2.3f;
                                pen.StartCap = pen.EndCap = LineCap.Round;
                                pen.Color = Draw.C(0x0a988a);
                                layer.DrawArc(pen, x + 20, 22, 20, 20, -90, 285);
                                pen.Color = Draw.C(0x6089bd);
                                layer.DrawArc(pen, x + 24, 26, 12, 12, -90, 215);
                            }
                            else if (Position == 6)
                            {
                                Draw.FillBox(layer, Draw.C(0x0a988a), x + 13, 27, 34, 3, 1.5f);
                                Draw.FillBox(layer, Draw.C(0x6089bd), x + 13, 35, 23, 3, 1.5f);
                            }
                            else if (Position == 7)
                            {
                                pen.Width = 2.5f;
                                pen.StartCap = pen.EndCap = LineCap.Round;
                                pen.Color = Draw.C(0x0a988a);
                                layer.DrawArc(pen, x + 10, 25, 17, 17, 140, 235);
                                pen.Color = Draw.C(0x6089bd);
                                layer.DrawArc(pen, x + 33, 25, 17, 17, 140, 180);
                            }
                            else if (Position == 3)
                                Draw.FillBox(layer, pen.Color, x, 23, 5, 19);
                            else
                                Draw.FillBox(layer, Checked ? Draw.C(0x09877b) : Draw.C(0x6089bd), x + 12,
                                    Position == 0 ? 15 : Position == 1 ? 29 : 43, 36, 7, 3);
                            if (Checked)
                            {
                                Draw.FillBox(layer, Draw.C(0x0a9082), w - 25, 9, 16, 16, 8);
                                pen.Width = 1.5f;
                                pen.Color = Color.White;
                                layer.DrawLines(pen, new[] { new PointF(w - 21, 17), new PointF(w - 18, 20), new PointF(w - 13, 14) });
                            }
                        }
                    });
                    UiText(g, Text, 0, 60, w, 25, 13, ForeColor, Checked, 1);
                }
                g.ResetTransform();
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4));
            }
        }

        void Choice(Func<string> title, Func<string> options, int y, int selected, Action<int> change, int[] positions = null)
        {
            bool cards = positions != null;
            if (!cards) LabelAt(main, title, 40, y, 150, 35);
            var group = new Panel { BackColor = Color.Transparent };
            if (!cards) group.Paint += (s, a) =>
            {
                Draw.Setup(a.Graphics);
                Draw.Box(a.Graphics, Draw.C(0xebf1f5), 0, 0, group.Width, group.Height, group.Height * .28f);
            };
            group.SetBounds(cards ? 22 : 214, y, cards ? 468 : 258, cards ? 91 : 35);
            main.Controls.Add(group);
            var names = options().Split('|');
            var items = new RadioButton[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                var b = items[i] = new Segment {
                    Position = cards ? positions[i] : -1, BackColor = Color.Transparent,
                    Appearance = Appearance.Button, Text = names[i], FlatStyle = FlatStyle.Flat,
                    TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand
                };
                if (cards)
                {
                    int left = i * 478 / names.Length;
                    b.SetBounds(left, 0, (i + 1) * 478 / names.Length - left - 10, 91);
                }
                else b.SetBounds(3 + 126 * i, 3, 126, 29);
                b.FlatAppearance.BorderSize = 0;
                b.ForeColor = muted;
                b.CheckedChanged += (s, a) => b.ForeColor = b.Checked ? teal : muted;
                group.Controls.Add(b);
                b.Checked = i == Math.Max(0, selected);
            }
            Localize(() =>
            {
                group.AccessibleName = title();
                var labels = options().Split('|');
                for (int i=0; i<items.Length; i++) items[i].Text = labels[i];
            });
            foreach (var item in items)
                item.CheckedChanged += (s,a) =>
                {
                    if (!item.Checked) return;
                    change(Array.IndexOf(items,item));
                    Apply();
                };
        }

        sealed class Switch : CheckBox
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                Draw.Setup(g);
                g.Clear(Color.White);
                float h = Height * .65f, w = h * 1.85f, y = (Height - h) / 2, r = h * .13f;
                Draw.Box(g, Draw.C(Checked ? 0x0b9486 : 0xb9c7cd), Width - w, y, w, h, h / 2);
                Draw.Box(g, Color.White, Width - (Checked ? h : w) + r, y + r, h - 2*r, h - 2*r, h / 2);
                var area = new Rectangle(0, 0, Width - (int)w - 8, Height);
                UiText(g, Text, area.X, area.Y, area.Width, area.Height, (int)Font.Size, ForeColor);
                if (Focused && ShowFocusCues)
                    ControlPaint.DrawFocusRectangle(g, area);
            }
        }

        CheckBox Check(Control page, Func<string> title, int y, bool value)
        {
            var box = new Switch { Checked = value, Cursor = Cursors.Hand, BackColor = Color.White };
            Localize(() => box.Text = title());
            box.SetBounds(40, y, 432, 31);
            page.Controls.Add(box);
            return box;
        }

        sealed class ActionButton : Button
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                Draw.Setup(g);
                bool hover = ClientRectangle.Contains(PointToClient(Cursor.Position));
                if (Parent is Settings) PaintBackdrop(this, g);
                else g.Clear(Color.White);
                float k = Height / 34f, w = Width / k;
                g.ScaleTransform(k, k);
                if (Text.Length == 0)
                {
                    if (hover) Draw.Box(g, Draw.C(0xd93d48), 0, 0, w, 34, 9);
                    FineArt.Paint(g, new RectangleF(10,10,14,14), new { close = hover }, layer =>
                    {
                        using (var pen = new Pen(hover ? Color.White : Draw.C(0x486477), 1.5f))
                        {
                            layer.DrawLine(pen, 12, 12, 22, 22);
                            layer.DrawLine(pen, 12, 22, 22, 12);
                        }
                    });
                }
                else if (TextAlign == ContentAlignment.MiddleLeft)
                {
                    if (hover) Draw.Box(g, Draw.C(0xdff3ef), 0, 0, w, 34, 9);
                    if (Text[0] != '‹')
                    FineArt.Paint(g, new RectangleF(2,8,18,19), new { ForeColor }, layer =>
                    {
                        using (var pen = new Pen(ForeColor, 1.4f))
                        {
                            layer.DrawEllipse(pen, 4, 10, 13, 5);
                            layer.DrawLine(pen, 4, 12, 4, 22);
                            layer.DrawLine(pen, 17, 12, 17, 22);
                            layer.DrawArc(pen, 4, 15, 13, 5, 0, 180);
                            layer.DrawArc(pen, 4, 19, 13, 5, 0, 180);
                        }
                    });
                    UiText(g, Text, Text[0] == '‹' ? 4 : 23, 0, w - 24, 34, 13, ForeColor, true);
                }
                else
                {
                    Draw.Box(g, Draw.C(hover ? 0xdceced : 0xfafcfe), 0, 0, w, 34, 10);
                    UiText(g, Text, 0, 0, w, 34, 12, ForeColor, true, 1);
                }
                g.ResetTransform();
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4));
            }
        }

        Button ButtonAt(Control page, string title, int x, int y, int w)
        {
            var b = new ActionButton { Text = title, FlatStyle = FlatStyle.Flat, BackColor = Color.Transparent, Cursor = Cursors.Hand };
            b.FlatAppearance.BorderSize = 0;
            b.SetBounds(x, y, w, 34);
            page.Controls.Add(b);
            return b;
        }

        TextBox PathField(Func<string> title, int y, string path, bool file, Action selected)
        {
            LabelAt(sources, title, 40, y, 74, 34);
            var box = new TextBox { Text = path };
            Localize(() => box.AccessibleName = title());
            box.SetBounds(116, y + 5, 265, 26);
            sources.Controls.Add(box);
            var browse = ButtonAt(sources, "", 392, y, 80);
            Localize(() => browse.Text = T("浏览", "Browse"));
            browse.Click += (s, a) =>
            {
                if (file)
                {
                    using (var d = new OpenFileDialog { Filter = "Codex|codex.exe" })
                        if (d.ShowDialog(this) == DialogResult.OK) { box.Text = d.FileName; selected(); }
                }
                else
                {
                    using (var d = new FolderBrowserDialog())
                        if (d.ShowDialog(this) == DialogResult.OK) { box.Text = d.SelectedPath; selected(); }
                }
            };
            return box;
        }
    }
}
