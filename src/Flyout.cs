using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MonCtl
{
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(32, 32, 32);
        public static readonly Color Border = Color.FromArgb(70, 70, 70);
        public static readonly Color Button = Color.FromArgb(55, 55, 55);
        public static readonly Color ButtonHover = Color.FromArgb(75, 75, 75);
        public static readonly Color Fg = Color.FromArgb(235, 235, 235);
        public static readonly Color Dim = Color.FromArgb(150, 150, 150);
        public static readonly Color Accent = Color.FromArgb(255, 196, 60);
    }

    /// <summary>Mazais logs, kas atveras, klikšķinot uz ikonas teknē.</summary>
    sealed class Flyout : Form
    {
        sealed class Row
        {
            public byte Code;
            public TrackBar Bar;
            public Label Value;
            public bool Updating;
        }

        readonly TrayApp _app;
        readonly float _s;
        readonly int _w;
        readonly FlowLayoutPanel _root;
        readonly Label _title;
        readonly ComboBox _monitorBox;
        readonly List<Row> _rows = new List<Row>();
        readonly ToolTip _tips = new ToolTip();
        readonly FlowLayoutPanel _presets;
        sealed class GroupUi
        {
            public ChoiceGroup Group;
            public FlowLayoutPanel Panel;
            public readonly Dictionary<uint, Button> Buttons = new Dictionary<uint, Button>();
        }
        readonly List<GroupUi> _groups = new List<GroupUi>();
        Label _hdrLabel;
        Button _hdrButton;
        readonly Label _inputsLabel;
        readonly FlowLayoutPanel _inputs;
        readonly FlowLayoutPanel _saveRow;
        readonly TextBox _saveName;
        readonly Label _status;
        bool _fillingMonitors;

        public DateTime HiddenAt = DateTime.MinValue;

        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

        public Flyout(TrayApp app)
        {
            _app = app;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            KeyPreview = true;
            BackColor = Theme.Border;
            Font = new Font("Segoe UI", 9.75f);
            using (var g = CreateGraphics()) _s = g.DpiX / 96f;
            _w = S(320);

            _root = new FlowLayoutPanel();
            _root.FlowDirection = FlowDirection.TopDown;
            _root.WrapContents = false;
            _root.AutoSize = true;
            _root.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _root.BackColor = Theme.Bg;
            _root.ForeColor = Theme.Fg;
            _root.Padding = new Padding(S(14), S(10), S(14), S(10));
            _root.Location = new Point(1, 1);
            Controls.Add(_root);

            _title = new Label();
            _title.AutoSize = false;
            _title.Size = new Size(_w, S(26));
            _title.TextAlign = ContentAlignment.MiddleLeft;
            _title.Font = new Font("Segoe UI Semibold", 10.5f);
            _title.Margin = new Padding(0, 0, 0, S(4));
            _root.Controls.Add(_title);

            _monitorBox = new ComboBox();
            _monitorBox.DropDownStyle = ComboBoxStyle.DropDownList;
            _monitorBox.FlatStyle = FlatStyle.Flat;
            _monitorBox.BackColor = Theme.Button;
            _monitorBox.ForeColor = Theme.Fg;
            _monitorBox.Width = _w;
            _monitorBox.Visible = false;
            _monitorBox.Margin = new Padding(0, 0, 0, S(6));
            _monitorBox.SelectedIndexChanged += delegate
            {
                if (_fillingMonitors || _monitorBox.SelectedIndex < 0) return;
                _app.SelectedMonitor = _monitorBox.SelectedIndex;
                _title.Text = (string)_monitorBox.SelectedItem;
                ReloadValues();
            };
            _root.Controls.Add(_monitorBox);

            AddRow("Spilgtums", Ddc.Brightness);
            AddRow("Kontrasts", Ddc.Contrast);
            AddRow("Skaļums", Ddc.Volume);

            foreach (var g in ChoiceGroup.All)
            {
                var label = MakeLabel(g.Title, Theme.Dim);
                label.Margin = new Padding(0, S(8), 0, S(4));
                _root.Controls.Add(label);
                var panel = new FlowLayoutPanel();
                panel.AutoSize = true;
                panel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                panel.WrapContents = true;
                panel.MaximumSize = new Size(_w, 0);
                panel.MinimumSize = new Size(_w, 0);
                panel.Margin = Padding.Empty;
                _root.Controls.Add(panel);
                var ui = new GroupUi();
                ui.Group = g;
                ui.Panel = panel;
                _groups.Add(ui);
            }

            _hdrLabel = MakeLabel("HDR (Windows)", Theme.Dim);
            _hdrLabel.Margin = new Padding(0, S(8), 0, S(4));
            _root.Controls.Add(_hdrLabel);
            _hdrButton = MakeButton("HDR");
            _hdrButton.Click += delegate { _app.ToggleHdr(); };
            _root.Controls.Add(_hdrButton);

            _inputsLabel = MakeLabel("Ievade  (caur USB)", Theme.Dim);
            _inputsLabel.Margin = new Padding(0, S(8), 0, S(4));
            _root.Controls.Add(_inputsLabel);
            _inputs = new FlowLayoutPanel();
            _inputs.AutoSize = true;
            _inputs.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _inputs.WrapContents = true;
            _inputs.MaximumSize = new Size(_w, 0);
            _inputs.MinimumSize = new Size(_w, 0);
            _inputs.Margin = Padding.Empty;
            _root.Controls.Add(_inputs);

            var presetsLabel = MakeLabel("Preseti  (labais klikšķis — dzēst)", Theme.Dim);
            presetsLabel.Margin = new Padding(0, S(8), 0, S(4));
            _root.Controls.Add(presetsLabel);

            _presets = new FlowLayoutPanel();
            _presets.AutoSize = true;
            _presets.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            _presets.WrapContents = true;
            _presets.MaximumSize = new Size(_w, 0);
            _presets.MinimumSize = new Size(_w, 0);
            _presets.Margin = Padding.Empty;
            _root.Controls.Add(_presets);

            _saveRow = new FlowLayoutPanel();
            _saveRow.AutoSize = true;
            _saveRow.WrapContents = false;
            _saveRow.Margin = new Padding(0, S(2), 0, 0);
            _saveRow.Visible = false;
            _saveName = new TextBox();
            _saveName.Width = _w - S(100);
            _saveName.BackColor = Theme.Button;
            _saveName.ForeColor = Theme.Fg;
            _saveName.BorderStyle = BorderStyle.FixedSingle;
            _saveName.Margin = new Padding(0, 0, S(6), 0);
            _saveName.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitSave(); }
            };
            _saveRow.Controls.Add(_saveName);
            var ok = MakeButton("Saglabāt");
            ok.Click += delegate { CommitSave(); };
            _saveRow.Controls.Add(ok);
            _root.Controls.Add(_saveRow);

            _status = MakeLabel("", Theme.Dim);
            _status.AutoSize = false;
            _status.Size = new Size(_w, S(36));
            _status.Margin = new Padding(0, S(6), 0, 0);
            _root.Controls.Add(_status);

            var footer = new FlowLayoutPanel();
            footer.AutoSize = true;
            footer.WrapContents = false;
            footer.Margin = Padding.Empty;
            footer.Controls.Add(MakeLink("Papildu…", delegate { _app.OpenAdvanced(); }));
            footer.Controls.Add(MakeLink("Iestatījumi", delegate { Hide(); _app.OpenSettingsFile(); }));
            _root.Controls.Add(footer);

            RebuildPresets();
        }

        int S(int px) { return (int)Math.Round(px * _s); }

        static Label MakeLabel(string text, Color color)
        {
            var l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.ForeColor = color;
            return l;
        }

        Button MakeButton(string text)
        {
            var b = new Button();
            b.Text = text;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Theme.ButtonHover;
            b.BackColor = Theme.Button;
            b.ForeColor = Theme.Fg;
            b.AutoSize = true;
            b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            b.Padding = new Padding(S(6), S(2), S(6), S(2));
            b.Margin = new Padding(0, 0, S(6), S(6));
            b.UseVisualStyleBackColor = false;
            b.TabStop = false;
            return b;
        }

        LinkLabel MakeLink(string text, Action click)
        {
            var l = new LinkLabel();
            l.Text = text;
            l.AutoSize = true;
            l.LinkColor = Theme.Dim;
            l.ActiveLinkColor = Theme.Accent;
            l.LinkBehavior = LinkBehavior.HoverUnderline;
            l.TabStop = false; // citādi nejauša atstarpe/Enter atver logu
            l.Margin = new Padding(0, 0, S(14), 0);
            l.LinkClicked += delegate { click(); };
            return l;
        }

        void AddRow(string label, byte code)
        {
            var table = new TableLayoutPanel();
            table.ColumnCount = 3;
            table.RowCount = 1;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(82)));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(38)));
            table.Size = new Size(_w, S(34));
            table.Margin = Padding.Empty;
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); // rinda aizpilda visu tabulas augstumu

            var name = MakeLabel(label, Theme.Fg);
            name.AutoSize = false;
            name.Dock = DockStyle.Fill;
            name.TextAlign = ContentAlignment.MiddleLeft;

            var row = new Row();
            row.Code = code;
            row.Bar = new TrackBar();
            row.Bar.TickStyle = TickStyle.None;
            row.Bar.AutoSize = true;                          // dabiskais augstums...
            row.Bar.Anchor = AnchorStyles.Left | AnchorStyles.Right; // ...un bez Top/Bottom šūnā tiek centrēts vertikāli
            row.Bar.Margin = Padding.Empty;
            row.Bar.BackColor = Theme.Bg;
            row.Bar.Minimum = 0;
            row.Bar.Maximum = 100;
            row.Bar.SmallChange = 1;
            row.Bar.LargeChange = 10;
            row.Bar.Enabled = false;

            row.Value = MakeLabel("–", Theme.Fg);
            row.Value.AutoSize = false;
            row.Value.Dock = DockStyle.Fill;
            row.Value.TextAlign = ContentAlignment.MiddleRight;

            row.Bar.ValueChanged += delegate
            {
                row.Value.Text = row.Bar.Value.ToString();
                if (!row.Updating) _app.SetValue(_app.SelectedMonitor, row.Code, (uint)row.Bar.Value);
            };

            // Dubultklikšķis atgriež noklusēto vērtību. Atiestata tikai pēc peles atlaišanas,
            // lai Windows slīdnis pēc tam to vairs nepabīda (klikšķis uz sliedes pārvieto pirkstiņu).
            DateTime lastDown = DateTime.MinValue;
            Point lastPoint = Point.Empty;
            bool resetOnUp = false;
            row.Bar.MouseDown += delegate (object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                var size = SystemInformation.DoubleClickSize;
                bool quick = (DateTime.Now - lastDown).TotalMilliseconds <= SystemInformation.DoubleClickTime;
                bool near = Math.Abs(e.X - lastPoint.X) <= size.Width && Math.Abs(e.Y - lastPoint.Y) <= size.Height;
                if (e.Clicks >= 2 || (quick && near)) { resetOnUp = true; lastDown = DateTime.MinValue; }
                else { lastDown = DateTime.Now; lastPoint = e.Location; }
            };
            row.Bar.MouseUp += delegate
            {
                if (!resetOnUp) return;
                resetOnUp = false;
                uint def;
                if (row.Bar.Enabled && _app.Settings.TryGetDefault(row.Code, out def))
                    row.Bar.Value = (int)Math.Min(def, (uint)row.Bar.Maximum);
            };
            uint tipDefault;
            if (_app.Settings.TryGetDefault(code, out tipDefault))
                _tips.SetToolTip(row.Bar, "Dubultklikšķis: noklusētā vērtība (" + tipDefault + ")");

            FitTrackBar(row.Bar);
            table.Height = Math.Max(S(34), row.Bar.Height + S(4));
            table.Controls.Add(name, 0, 0);
            table.Controls.Add(row.Bar, 1, 0);
            table.Controls.Add(row.Value, 2, 0);
            _root.Controls.Add(table);
            _rows.Add(row);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref RECT r);

        /// <summary>
        /// Windows slīdnis rezervē vietu iedaļām arī ar TickStyle.None, tāpēc redzamā daļa ir kontroles augšā.
        /// Apgriež kontroles augstumu simetriski ap "pirkstiņu", lai to var centrēt rindā kopā ar tekstu.
        /// </summary>
        static void FitTrackBar(TrackBar bar)
        {
            var h = bar.Handle; // izveido rokturi, lai varētu jautāt pirkstiņa stāvokli
            var thumb = new RECT();
            SendMessage(h, 0x0419 /*TBM_GETTHUMBRECT*/, IntPtr.Zero, ref thumb);
            if (thumb.Bottom <= thumb.Top) return;
            bar.AutoSize = false;
            bar.Height = thumb.Bottom + thumb.Top; // tikpat vietas zem pirkstiņa, cik virs tā
        }

        public void SetMonitors(List<string> names, int selected)
        {
            _fillingMonitors = true;
            _monitorBox.Items.Clear();
            foreach (var n in names) _monitorBox.Items.Add(n);
            if (names.Count > 0) _monitorBox.SelectedIndex = Math.Min(selected, names.Count - 1);
            _monitorBox.Visible = names.Count > 1;
            _fillingMonitors = false;
            _title.Text = names.Count == 0 ? "Monitors nav atrasts" : names[Math.Min(selected, names.Count - 1)];
            RebuildInputs();
            FitSize();
        }

        void RebuildGroups()
        {
            foreach (var g in _groups)
            {
                var ui = g;
                ui.Panel.SuspendLayout();
                foreach (Control c in ui.Panel.Controls) c.Dispose();
                ui.Panel.Controls.Clear();
                ui.Buttons.Clear();
                foreach (var ch in _app.Settings.Choices(ui.Group))
                {
                    string n = ch.Key; uint v = ch.Value;
                    var b = MakeButton(n);
                    b.Click += delegate { Highlight(ui, v); _app.SetChoice(ui.Group, n, v); };
                    ui.Panel.Controls.Add(b);
                    ui.Buttons[v] = b;
                }
                ui.Panel.ResumeLayout();
            }
        }

        /// <summary>Aktīvā izvēle ar akcenta krāsu.</summary>
        static void Highlight(GroupUi ui, uint current)
        {
            foreach (var kv in ui.Buttons)
                kv.Value.ForeColor = kv.Key == current ? Theme.Accent : Theme.Fg;
        }

        void RebuildInputs()
        {
            _inputs.SuspendLayout();
            foreach (Control c in _inputs.Controls) c.Dispose();
            _inputs.Controls.Clear();
            if (_app.UsbAvailable)
            {
                foreach (var inp in _app.Settings.Inputs())
                {
                    string n = inp.Key; uint v = inp.Value;
                    var b = MakeButton(n);
                    b.Click += delegate { _app.SwitchInput(n, v); };
                    _inputs.Controls.Add(b);
                }
            }
            _inputs.Visible = _inputsLabel.Visible = _app.UsbAvailable;
            _inputs.ResumeLayout();
        }

        public void RebuildPresets()
        {
            RebuildGroups();
            RebuildInputs();
            _presets.SuspendLayout();
            foreach (Control c in _presets.Controls) c.Dispose();
            _presets.Controls.Clear();
            foreach (var name in _app.Settings.PresetNames())
            {
                string n = name;
                var b = MakeButton(n);
                b.Click += delegate { _app.ApplyPreset(n); };
                var menu = new ContextMenuStrip();
                menu.Items.Add("Dzēst presetu \"" + n + "\"", null, delegate { _app.DeletePreset(n); });
                menu.Items.Add("Pārrakstīt ar pašreizējām vērtībām", null, delegate { _app.SavePreset(n); });
                b.ContextMenuStrip = menu;
                _presets.Controls.Add(b);
            }
            var add = MakeButton("+ Saglabāt");
            add.ForeColor = Theme.Accent;
            add.Click += delegate
            {
                _saveRow.Visible = !_saveRow.Visible;
                if (_saveRow.Visible) { _saveName.Text = ""; _saveName.Focus(); }
                FitSize();
            };
            _presets.Controls.Add(add);
            _presets.ResumeLayout();
            FitSize();
        }

        void CommitSave()
        {
            var name = _saveName.Text.Trim();
            if (name.Length == 0) return;
            _saveRow.Visible = false;
            _app.SavePreset(name);
            FitSize();
        }

        void FitSize()
        {
            int bottom = Visible ? Bottom : 0;
            _root.PerformLayout();
            var p = _root.GetPreferredSize(Size.Empty);
            ClientSize = new Size(p.Width + 2, p.Height + 2);
            if (Visible && bottom > 0) Top = bottom - Height; // pieaugot paliek piestiprināts pie apakšas
        }

        public void ShowNearCursor()
        {
            FitSize();
            var cursor = Cursor.Position;
            var screen = Screen.FromPoint(cursor);
            var wa = screen.WorkingArea;
            int gap = S(10);
            int x = Math.Max(wa.Left + gap, Math.Min(cursor.X - Width / 2, wa.Right - Width - gap));
            int y = wa.Top > screen.Bounds.Top ? wa.Top + gap : wa.Bottom - Height - gap; // uzdevumjosla augšā vai apakšā
            if (wa.Left > screen.Bounds.Left) x = wa.Left + gap;                           // pa kreisi
            else if (wa.Right < screen.Bounds.Right) x = wa.Right - Width - gap;           // pa labi
            Location = new Point(x, y);
            _saveRow.Visible = false;
            ActiveControl = null;
            Show();
            Activate();
            SetForegroundWindow(Handle);
            ReloadValues();
        }

        void UpdateHdr()
        {
            var st = _app.HdrState();
            bool avail = st == Hdr.State.On || st == Hdr.State.Off;
            _hdrLabel.Visible = _hdrButton.Visible = avail;
            _hdrButton.Text = st == Hdr.State.On ? "Ieslēgts" : "Izslēgts";
            _hdrButton.ForeColor = st == Hdr.State.On ? Theme.Accent : Theme.Fg;
        }

        public void ReloadValues()
        {
            UpdateHdr();
            if (_app.MonitorNames.Count == 0)
            {
                _status.Text = "Neviens monitors neatbalsta DDC/CI. Monitora izvēlnē ieslēdz DDC/CI.";
                foreach (var r in _rows) r.Bar.Enabled = false;
                return;
            }
            _status.Text = "Nolasa…";
            int failed = 0;
            var codes = new List<byte>();
            foreach (var r in _rows) codes.Add(r.Code);
            int sliderCount = codes.Count;
            foreach (var g in _groups) codes.Add(g.Group.Code);
            _app.ReadValues(_app.SelectedMonitor, codes,
                delegate (byte code, bool ok, uint cur, uint max)
                {
                    bool isGroup = false;
                    foreach (var g in _groups) if (g.Group.Code == code) { isGroup = true; if (ok) Highlight(g, cur); }
                    if (isGroup) return;
                    if (!ok) failed++;
                    ExternalUpdate(code, cur, max, ok);
                },
                delegate
                {
                    _status.Text = failed == 0 ? ""
                        : failed == sliderCount ? "Monitors neatbild. Pārbaudi, vai monitora izvēlnē ir ieslēgts DDC/CI."
                        : "Daļu vērtību monitors neatbalsta.";
                    // bultiņas / ritenītis uzreiz maina spilgtumu
                    if (Visible && _rows[0].Bar.Enabled && !_saveName.Focused) _rows[0].Bar.Focus();
                });
        }

        public void ExternalUpdate(byte code, uint cur, uint max) { ExternalUpdate(code, cur, max, true); }

        void ExternalUpdate(byte code, uint cur, uint max, bool ok)
        {
            foreach (var r in _rows)
            {
                if (r.Code != code) continue;
                r.Updating = true;
                r.Bar.Enabled = ok;
                if (ok)
                {
                    r.Bar.Maximum = max > 0 && max <= 10000 ? (int)max : 100;
                    r.Bar.Value = (int)Math.Min(cur, (uint)r.Bar.Maximum);
                    r.Value.Text = r.Bar.Value.ToString();
                }
                else r.Value.Text = "–";
                r.Updating = false;
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Hide();
            HiddenAt = DateTime.Now;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Hide();
            base.OnKeyDown(e);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                cp.ExStyle |= 0x80;       // WS_EX_TOOLWINDOW — nerādās Alt+Tab
                return cp;
            }
        }
    }

    /// <summary>Īss paziņojums ekrāna apakšā (karstajiem taustiņiem). Nekad nezog fokusu.</summary>
    sealed class Osd : Form
    {
        readonly Timer _timer = new Timer();
        string _text = "";
        int _value = -1, _max = 100;
        readonly float _s;

        public Osd()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            Font = new Font("Segoe UI", 11f);
            DoubleBuffered = true;
            using (var g = CreateGraphics()) _s = g.DpiX / 96f;
            Size = new Size((int)(260 * _s), (int)(64 * _s));
            _timer.Interval = 1300;
            _timer.Tick += delegate { _timer.Stop(); Hide(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x8 | 0x20; // NOACTIVATE | TOOLWINDOW | TOPMOST | TRANSPARENT
                return cp;
            }
        }

        public void ShowValue(string label, int value, int max) { Display(label, value, max); }
        public void ShowText(string text) { Display(text, -1, 100); }

        void Display(string text, int value, int max)
        {
            _text = text; _value = value; _max = Math.Max(1, max);
            Height = (int)((value >= 0 ? 64 : 44) * _s);
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Bottom - Height - (int)(80 * _s));
            if (!Visible) Show();
            Invalidate();
            _timer.Stop();
            _timer.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var border = new Pen(Theme.Border)) g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            int pad = (int)(14 * _s);
            var textRect = new Rectangle(pad, (int)(8 * _s), Width - 2 * pad, (int)(26 * _s));
            TextRenderer.DrawText(g, _text, Font, textRect, Theme.Fg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            if (_value < 0) return;
            TextRenderer.DrawText(g, _value.ToString(), Font, textRect, Theme.Fg, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            var bar = new Rectangle(pad, (int)(42 * _s), Width - 2 * pad, (int)(6 * _s));
            using (var b = new SolidBrush(Theme.Button)) g.FillRectangle(b, bar);
            bar.Width = bar.Width * _value / _max;
            using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, bar);
        }
    }
}
