using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace MonCtl
{
    /// <summary>Visu VCP kodu apskate un manuāla lasīšana/rakstīšana.</summary>
    sealed class AdvancedForm : Form
    {
        readonly TrayApp _app;
        readonly ComboBox _monitor;
        readonly ListView _list;
        readonly TextBox _code, _value;
        readonly Label _status;
        readonly Button _scan, _known;
        readonly Dictionary<byte, ListViewItem> _items = new Dictionary<byte, ListViewItem>();
        bool _busy;

        static readonly byte[] KnownCodes =
        {
            0x10, 0x12, 0x14, 0x16, 0x18, 0x1A, 0x60, 0x62, 0x6C, 0x6E, 0x70, 0x87, 0x8D,
            0xAC, 0xAE, 0xB6, 0xC0, 0xC6, 0xC8, 0xC9, 0xCA, 0xCC, 0xD6, 0xDC, 0xDF
        };

        public AdvancedForm(TrayApp app)
        {
            _app = app;
            Text = "MonCtl — VCP kodi";
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Font;
            float s;
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            Size = new Size((int)(620 * s), (int)(640 * s));
            MinimumSize = new Size((int)(480 * s), (int)(360 * s));
            StartPosition = FormStartPosition.CenterScreen;
            Icon = Icons.Tray();

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6), WrapContents = false };
            _monitor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = (int)(200 * s) };
            foreach (var n in app.MonitorNames) _monitor.Items.Add(n);
            if (_monitor.Items.Count > 0) _monitor.SelectedIndex = Math.Min(app.SelectedMonitor, _monitor.Items.Count - 1);
            _monitor.SelectedIndexChanged += delegate { _list.Items.Clear(); _items.Clear(); };
            _known = new Button { Text = "Nolasīt zināmos", AutoSize = true };
            _known.Click += delegate { Read(KnownCodes); };
            _scan = new Button { Text = "Skenēt visus 0x00–0xFF (~15 s)", AutoSize = true };
            _scan.Click += delegate
            {
                var all = new List<byte>();
                for (int c = 0; c <= 0xFF; c++) if (!Ddc.IsBlocked((byte)c)) all.Add((byte)c);
                Read(all);
            };
            top.Controls.Add(_monitor);
            top.Controls.Add(_known);
            top.Controls.Add(_scan);

            _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, GridLines = true };
            _list.Columns.Add("Kods", (int)(60 * s));
            _list.Columns.Add("Nosaukums", (int)(220 * s));
            _list.Columns.Add("Vērtība", (int)(90 * s));
            _list.Columns.Add("Max", (int)(90 * s));
            _list.Columns.Add("Hex", (int)(90 * s));
            _list.SelectedIndexChanged += delegate
            {
                if (_list.SelectedItems.Count == 0) return;
                var it = _list.SelectedItems[0];
                _code.Text = it.Text.Substring(2);
                _value.Text = it.SubItems[2].Text;
            };

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6), WrapContents = true };
            bottom.Controls.Add(new Label { Text = "Kods (hex):", AutoSize = true, Margin = new Padding(3, 8, 3, 3) });
            _code = new TextBox { Width = (int)(50 * s) };
            bottom.Controls.Add(_code);
            bottom.Controls.Add(new Label { Text = "Vērtība:", AutoSize = true, Margin = new Padding(9, 8, 3, 3) });
            _value = new TextBox { Width = (int)(70 * s) };
            bottom.Controls.Add(_value);
            var read = new Button { Text = "Lasīt", AutoSize = true };
            read.Click += delegate { byte c; if (ParseCode(out c)) Read(new[] { c }); };
            bottom.Controls.Add(read);
            var write = new Button { Text = "Rakstīt", AutoSize = true };
            write.Click += delegate { Write(); };
            bottom.Controls.Add(write);
            _status = new Label { AutoSize = true, Margin = new Padding(9, 8, 3, 3), ForeColor = Color.DimGray };
            bottom.Controls.Add(_status);

            var note = new Label
            {
                Dock = DockStyle.Bottom, AutoSize = false, Height = (int)(34 * s), Padding = new Padding(8, 0, 8, 0),
                ForeColor = Color.DimGray, TextAlign = ContentAlignment.MiddleLeft,
                Text = "Rūpnīcas atiestatīšanas kodi (0x00–0x0A) ir bloķēti. LG monitori atbild arī uz kodiem, kurus neatbalsta, " +
                       "tāpēc ne katra vērtība sarakstā ir jēgpilna. Ražotāja kodi (0xE0–0xFF) — uz savu atbildību."
            };

            Controls.Add(_list);
            Controls.Add(top);
            Controls.Add(note);
            Controls.Add(bottom);
        }

        bool ParseCode(out byte code)
        {
            if (Settings.TryParseCode(_code.Text, out code)) return true;
            _status.Text = "Nepareizs kods (hex, piem. 10)";
            return false;
        }

        void SetBusy(bool busy)
        {
            _busy = busy;
            _scan.Enabled = _known.Enabled = !busy;
        }

        void Read(IList<byte> codes)
        {
            if (_busy || _monitor.SelectedIndex < 0) return;
            SetBusy(true);
            int done = 0, found = 0, total = codes.Count;
            _status.Text = "Nolasa…";
            _app.ReadValues(_monitor.SelectedIndex, codes,
                delegate (byte code, bool ok, uint cur, uint max)
                {
                    done++;
                    if (ok) { found++; Upsert(code, cur, max); }
                    else if (total == 1) _status.Text = "0x" + code.ToString("X2") + " — monitors neatbild";
                    if (total > 1) _status.Text = "Nolasa… " + done + "/" + total;
                },
                delegate
                {
                    SetBusy(false);
                    if (total > 1) _status.Text = "Atbildēja " + found + " no " + total + " kodiem";
                });
        }

        void Upsert(byte code, uint cur, uint max)
        {
            ListViewItem it;
            if (!_items.TryGetValue(code, out it))
            {
                it = new ListViewItem("0x" + code.ToString("X2"));
                it.SubItems.Add(Ddc.NameOf(code));
                it.SubItems.Add("");
                it.SubItems.Add("");
                it.SubItems.Add("");
                _items[code] = it;
                // sakārtots pēc koda
                int pos = 0;
                while (pos < _list.Items.Count && _list.Items[pos].Text.CompareTo(it.Text) < 0) pos++;
                _list.Items.Insert(pos, it);
            }
            it.SubItems[2].Text = cur.ToString();
            it.SubItems[3].Text = max.ToString();
            it.SubItems[4].Text = "0x" + cur.ToString("X");
        }

        void Write()
        {
            byte code;
            if (!ParseCode(out code) || _monitor.SelectedIndex < 0) return;
            uint value;
            var v = _value.Text.Trim();
            bool parsed = v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? uint.TryParse(v.Substring(2), NumberStyles.HexNumber, null, out value)
                : uint.TryParse(v, out value);
            if (!parsed || value > 0xFFFF) { _status.Text = "Nepareiza vērtība (0–65535 vai 0x..)"; return; }

            if (Ddc.IsBlocked(code))
            {
                MessageBox.Show(this, "Kods 0x" + code.ToString("X2") + " ir atiestatīšanas komanda un šeit ir bloķēts.", "MonCtl",
                    MessageBoxButtons.OK, MessageBoxIcon.Stop);
                return;
            }
            if (Ddc.IsRisky(code) && MessageBox.Show(this,
                    "Kods 0x" + code.ToString("X2") + " (" + Ddc.NameOf(code) + ") var izslēgt ekrānu, pārslēgt ievadi vai darīt ko " +
                    "ražotāja specifisku.\n\nRakstīt vērtību " + value + "?", "MonCtl",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            _status.Text = "Raksta…";
            _app.WriteAndVerify(_monitor.SelectedIndex, code, value, delegate (bool ok, uint cur, uint max)
            {
                if (!ok) { _status.Text = "Neizdevās"; return; }
                Upsert(code, cur, max);
                _status.Text = "Uzrakstīts " + value + ", monitors tagad saka " + cur;
            });
        }
    }
}
