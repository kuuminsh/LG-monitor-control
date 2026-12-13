using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MonCtl
{
    /// <summary>Aplikācijas "smadzenes": ikona teknē, karstie taustiņi, DDC darbi.</summary>
    sealed class TrayApp : ApplicationContext
    {
        internal Settings Settings;
        readonly DdcWorker _worker = new DdcWorker();
        readonly Control _sync;
        readonly NotifyIcon _tray;
        readonly Flyout _flyout;
        readonly Osd _osd;
        readonly HotkeyWindow _hotkeys;
        readonly Dictionary<int, Action> _hotkeyActions = new Dictionary<int, Action>();
        AdvancedForm _advanced;

        // Tikai DDC pavedienā:
        volatile List<PhysMon> _monitors = new List<PhysMon>();
        readonly Dictionary<string, uint[]> _cache = new Dictionary<string, uint[]>();
        int _pendingStep;
        LgUsb _usb; // LG USB tilts (tikai DDC pavedienā)

        // Tikai UI pavedienā:
        List<string> _monitorNames = new List<string>();
        bool _usbAvailable;

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "MonCtl";

        public TrayApp(bool showFlyoutOnStart)
        {
            Settings = Settings.Load();

            _sync = new Control();
            _sync.CreateControl();
            var forceHandle = _sync.Handle;

            _osd = new Osd();
            _flyout = new Flyout(this);

            _tray = new NotifyIcon();
            _tray.Icon = Icons.Tray();
            _tray.Text = "MonCtl";
            _tray.ContextMenuStrip = new ContextMenuStrip();
            _tray.ContextMenuStrip.Renderer = new LeftArrowRenderer();
            _tray.ContextMenuStrip.Opening += delegate { BuildMenu(_tray.ContextMenuStrip); };
            _tray.MouseClick += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ToggleFlyout(); };
            _tray.Visible = true;

            _hotkeys = new HotkeyWindow();
            _hotkeys.Pressed += delegate (int id) { Action a; if (_hotkeyActions.TryGetValue(id, out a)) a(); };
            RegisterHotkeys();

            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            SystemEvents.PowerModeChanged += OnPowerChanged;

            RefreshMonitors(showFlyoutOnStart ? (Action)ShowFlyout : null);
        }

        // ---------- palīgi ----------

        void UI(Action a)
        {
            if (!_sync.IsDisposed) _sync.BeginInvoke(a);
        }

        PhysMon Mon(int index)
        {
            var list = _monitors;
            return index >= 0 && index < list.Count ? list[index] : null;
        }

        public List<string> MonitorNames { get { return _monitorNames; } }
        public bool UsbAvailable { get { return _usbAvailable; } }

        public int SelectedMonitor
        {
            get { return Math.Max(0, Math.Min(Settings.GetInt("monitor", 0), Math.Max(0, _monitorNames.Count - 1))); }
            set { Settings.Set("monitor", value.ToString()); Settings.Save(); }
        }

        bool CachedGet(int mon, PhysMon m, byte code, out uint cur, out uint max)
        {
            uint[] c;
            if (_cache.TryGetValue(mon + ":" + code, out c)) { cur = c[0]; max = c[1]; return true; }
            if (!Ddc.TryGet(m, code, out cur, out max)) return false;
            _cache[mon + ":" + code] = new[] { cur, max };
            return true;
        }

        void Remember(int mon, byte code, uint value)
        {
            uint[] c;
            uint max = _cache.TryGetValue(mon + ":" + code, out c) ? c[1] : Math.Max(value, 100u);
            _cache[mon + ":" + code] = new[] { value, max };
        }

        // ---------- monitori ----------

        public void RefreshMonitors(Action then)
        {
            _worker.Post(delegate
            {
                var old = _monitors;
                var found = Ddc.Enumerate();
                _monitors = found;
                Ddc.Release(old);
                _cache.Clear();
                var names = new List<string>();
                foreach (var m in found) names.Add(m.Name);
                if (_usb != null) { _usb.Dispose(); _usb = null; }
                try { _usb = LgUsb.Open(); } catch { _usb = null; }
                bool usb = _usb != null;
                UI(delegate
                {
                    _usbAvailable = usb;
                    _monitorNames = names;
                    _flyout.SetMonitors(names, SelectedMonitor);
                    if (then != null) then();
                });
            });
        }

        DateTime _lastReacquire = DateTime.MinValue;

        /// <summary>
        /// Tikai DDC pavedienā. Pēc signāla pārstartēšanas (Adaptive-Sync, Dual-Mode, ievades maiņa)
        /// Windows monitora rokturis var kļūt nederīgs, lai gan DisplaySettingsChanged nenotiek.
        /// Tad monitorus atrod no jauna (ne biežāk kā reizi 3 s).
        /// </summary>
        bool Reacquire()
        {
            if ((DateTime.UtcNow - _lastReacquire).TotalSeconds < 3) return false;
            _lastReacquire = DateTime.UtcNow;
            var old = _monitors;
            var found = Ddc.Enumerate();
            _monitors = found;
            Ddc.Release(old);
            _cache.Clear();
            var names = new List<string>();
            foreach (var m in found) names.Add(m.Name);
            UI(delegate { _monitorNames = names; });
            return true;
        }

        /// <summary>Izpilda DDC darbību; ja neizdodas, vienreiz atrod monitoru no jauna un mēģina vēlreiz.</summary>
        bool WithMonitor(int mon, Func<PhysMon, bool> op)
        {
            var m = Mon(mon);
            if (m != null && op(m)) return true;
            if (!Reacquire()) return false;
            m = Mon(mon);
            return m != null && op(m);
        }

        void OnDisplayChanged(object sender, EventArgs e) { RefreshMonitors(null); }

        void OnPowerChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) RefreshMonitors(null);
        }

        /// <summary>Nolasa kodus tieši no monitora (ne no kešatmiņas). Rezultāti atnāk UI pavedienā.</summary>
        public void ReadValues(int mon, IList<byte> codes, Action<byte, bool, uint, uint> onValue, Action done)
        {
            var list = new List<byte>(codes);
            _worker.Post(delegate
            {
                foreach (var code in list)
                {
                    uint cur = 0, max = 0;
                    byte k = code;
                    bool ok = WithMonitor(mon, delegate (PhysMon m) { return Ddc.TryGet(m, k, out cur, out max); });
                    if (ok) _cache[mon + ":" + code] = new[] { cur, max };
                    byte c = code; uint cu = cur, mx = max;
                    UI(delegate { onValue(c, ok, cu, mx); });
                }
                if (done != null) UI(done);
            });
        }

        /// <summary>Slīdnim: ja lietotājs velk ātrāk nekā monitors spēj, aiziet tikai pēdējā vērtība.</summary>
        public void SetValue(int mon, byte code, uint value)
        {
            _worker.PostLatest(mon + ":" + code, delegate
            {
                if (WithMonitor(mon, delegate (PhysMon m) { return Ddc.TrySet(m, code, value); })) Remember(mon, code, value);
            });
        }

        /// <summary>Uzraksta vērtību un uzreiz to nolasa atpakaļ (papildu logam).</summary>
        public void WriteAndVerify(int mon, byte code, uint value, Action<bool, uint, uint> result)
        {
            _worker.Post(delegate
            {
                bool ok = WithMonitor(mon, delegate (PhysMon m) { return Ddc.TrySet(m, code, value); });
                Thread.Sleep(100);
                uint cur = 0, max = 0;
                if (ok) ok = WithMonitor(mon, delegate (PhysMon m) { return Ddc.TryGet(m, code, out cur, out max); });
                if (ok) _cache[mon + ":" + code] = new[] { cur, max };
                UI(delegate { result(ok, cur, max); });
            });
        }

        void StepBrightness(int delta)
        {
            Interlocked.Add(ref _pendingStep, delta);
            int mon = SelectedMonitor;
            _worker.PostLatest("step", delegate
            {
                int d = Interlocked.Exchange(ref _pendingStep, 0);
                if (d == 0) return;
                uint cur = 0, max = 0;
                if (!WithMonitor(mon, delegate (PhysMon pm) { return CachedGet(mon, pm, Ddc.Brightness, out cur, out max); }))
                {
                    UI(delegate { _osd.ShowText("Monitors neatbild (DDC/CI)"); });
                    return;
                }
                int nv = Math.Max(0, Math.Min((int)max, (int)cur + d));
                if (WithMonitor(mon, delegate (PhysMon pm) { return Ddc.TrySet(pm, Ddc.Brightness, (uint)nv); })) _cache[mon + ":" + Ddc.Brightness] = new[] { (uint)nv, max };
                UI(delegate
                {
                    _osd.ShowValue("Spilgtums", nv, (int)max);
                    _flyout.ExternalUpdate(Ddc.Brightness, (uint)nv, max);
                });
            });
        }

        // ---------- ievade (caur USB) ----------

        public void SwitchInput(string name, uint value)
        {
            _worker.PostLatest("input", delegate
            {
                bool ok = false;
                for (int attempt = 0; attempt < 2 && !ok; attempt++)
                {
                    if (_usb == null) { try { _usb = LgUsb.Open(); } catch { _usb = null; } }
                    if (_usb == null) break;
                    try { ok = _usb.TrySetLg(0xF4, value); }
                    catch (IOException) { _usb.Dispose(); _usb = null; } // USB atvienots/pārslēgts — mēģināt atvērt no jauna
                }
                UI(delegate { _osd.ShowText(ok ? "Ievade: " + name : "Ievadi neizdevās pārslēgt (USB)"); });
            });
        }

        // ---------- Game Mode ----------

        public void SetChoice(ChoiceGroup group, string name, uint value)
        {
            int mon = SelectedMonitor;
            _worker.PostLatest("choice:" + group.Code, delegate
            {
                bool ok = WithMonitor(mon, delegate (PhysMon m) { return Ddc.TrySet(m, group.Code, value); });
                if (ok) Remember(mon, group.Code, value);
                UI(delegate
                {
                    _osd.ShowText(ok ? group.Title + ": " + name : group.Title + " neizdevās pārslēgt");
                    if (_flyout.Visible) _flyout.ReloadValues(); // režīms maina arī krāsas/asumu
                });
            });
        }

        // ---------- preseti ----------

        public void ApplyPreset(string name)
        {
            var values = Settings.ParsePreset(Settings.Get("preset." + name, ""));
            if (values.Count == 0) return;
            int mon = SelectedMonitor;
            _worker.Post(delegate
            {
                bool allOk = true;
                foreach (var kv in values)
                {
                    var item = kv;
                    if (WithMonitor(mon, delegate (PhysMon m) { return Ddc.TrySet(m, item.Key, item.Value); })) Remember(mon, kv.Key, kv.Value);
                    else allOk = false;
                }
                UI(delegate
                {
                    _osd.ShowText(allOk ? name : name + " (daļēji neizdevās)");
                    if (_flyout.Visible) _flyout.ReloadValues();
                });
            });
        }

        public void SavePreset(string name)
        {
            name = (name ?? "").Replace("=", "").Replace(",", "").Trim();
            if (name.Length == 0) return;
            var codes = Settings.PresetCodes();
            int mon = SelectedMonitor;
            _worker.Post(delegate
            {
                var parts = new List<string>();
                foreach (var code in codes)
                {
                    uint cur = 0, max = 0;
                    byte k = code;
                    if (WithMonitor(mon, delegate (PhysMon m) { return Ddc.TryGet(m, k, out cur, out max); }))
                        parts.Add(code.ToString("X2") + ":" + cur);
                }
                UI(delegate
                {
                    if (parts.Count == 0) { _osd.ShowText("Neizdevās nolasīt vērtības"); return; }
                    Settings.Set("preset." + name, string.Join(",", parts.ToArray()));
                    Settings.Save();
                    _flyout.RebuildPresets();
                    _osd.ShowText("Saglabāts: " + name);
                });
            });
        }

        public void DeletePreset(string name)
        {
            Settings.Remove("preset." + name);
            Settings.Save();
            _flyout.RebuildPresets();
        }

        // ---------- karstie taustiņi ----------

        void RegisterHotkeys()
        {
            _hotkeys.UnregisterAll();
            _hotkeyActions.Clear();
            var failed = new List<string>();
            int step = Math.Max(1, Settings.GetInt("step", 10));

            foreach (var kv in Settings.WithPrefix("hotkey."))
            {
                if (kv.Value.Length == 0) continue;
                Action action = null;
                string key = kv.Key;
                if (key.Equals("brightnessUp", StringComparison.OrdinalIgnoreCase)) action = delegate { StepBrightness(step); };
                else if (key.Equals("brightnessDown", StringComparison.OrdinalIgnoreCase)) action = delegate { StepBrightness(-step); };
                else if (key.Equals("flyout", StringComparison.OrdinalIgnoreCase)) action = ShowFlyout;
                else if (key.Equals("monitorOff", StringComparison.OrdinalIgnoreCase)) action = MonitorsOff;
                else if (key.Equals("hdr", StringComparison.OrdinalIgnoreCase)) action = ToggleHdr;
                else if (key.IndexOf('.') > 0 && ChoiceGroup.Find(key.Substring(0, key.IndexOf('.'))) != null)
                {
                    var group = ChoiceGroup.Find(key.Substring(0, key.IndexOf('.')));
                    string choice = key.Substring(key.IndexOf('.') + 1);
                    foreach (var ch in Settings.Choices(group))
                    {
                        if (!ch.Key.Equals(choice, StringComparison.OrdinalIgnoreCase)) continue;
                        string n = ch.Key; uint v = ch.Value;
                        action = delegate { SetChoice(group, n, v); };
                    }
                }
                else if (key.StartsWith("input.", StringComparison.OrdinalIgnoreCase))
                {
                    string inName = key.Substring(6);
                    foreach (var inp in Settings.Inputs())
                    {
                        if (!inp.Key.Equals(inName, StringComparison.OrdinalIgnoreCase)) continue;
                        string n = inp.Key; uint v = inp.Value;
                        action = delegate { SwitchInput(n, v); };
                    }
                }
                else if (key.StartsWith("preset.", StringComparison.OrdinalIgnoreCase))
                {
                    string preset = key.Substring(7);
                    action = delegate { ApplyPreset(preset); };
                }
                if (action == null) continue;

                int id = _hotkeys.Register(kv.Value);
                if (id < 0) failed.Add(kv.Value);
                else _hotkeyActions[id] = action;
            }

            if (failed.Count > 0)
                _tray.ShowBalloonTip(4000, "MonCtl", "Neizdevās reģistrēt: " + string.Join(", ", failed.ToArray()) +
                    "\n(aizņemts vai nepareizs pieraksts)", ToolTipIcon.Warning);
        }

        [DllImport("user32.dll")] static extern IntPtr PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        /// <summary>Izslēdz ekrānus caur Windows (kā pēc dīkstāves), nevis caur DDC. Pamostas no peles/klaviatūras.</summary>
        // ---------- Windows HDR ----------

        volatile bool _hdrBusy;

        public Hdr.State HdrState()
        {
            var list = _monitors;
            int m = SelectedMonitor;
            return m < list.Count ? Hdr.Get(list[m].Device) : Hdr.State.Unknown;
        }

        public void ToggleHdr()
        {
            var list = _monitors;
            int m = SelectedMonitor;
            if (m >= list.Count || _hdrBusy) return;
            string dev = list[m].Device;
            var st = Hdr.Get(dev);
            if (st != Hdr.State.On && st != Hdr.State.Off) { _osd.ShowText("HDR šim displejam nav pieejams"); return; }
            bool on = st != Hdr.State.On;
            _hdrBusy = true;
            _osd.ShowText(on ? "Ieslēdz HDR…" : "Izslēdz HDR…");
            var th = new Thread(delegate ()
            {
                string msg;
                try { Hdr.Switch(dev, on, out msg); }
                catch (Exception ex) { msg = "HDR kļūda: " + ex.Message; }
                UI(delegate
                {
                    _hdrBusy = false;
                    _osd.ShowText(msg);
                    if (_flyout.Visible) _flyout.ReloadValues();
                });
            });
            th.IsBackground = true;
            th.Start();
        }

        void MonitorsOff()
        {
            PostMessage(new IntPtr(0xFFFF), 0x0112 /*WM_SYSCOMMAND*/, new IntPtr(0xF170) /*SC_MONITORPOWER*/, new IntPtr(2));
        }

        // ---------- UI ----------

        void ToggleFlyout()
        {
            if (_flyout.Visible) { _flyout.Hide(); return; }
            // klikšķis uz ikonas pirms tam aizver logu (Deactivate) — neatvērt to uzreiz atkal
            if ((DateTime.Now - _flyout.HiddenAt).TotalMilliseconds < 300) return;
            ShowFlyout();
        }

        void ShowFlyout() { _flyout.ShowNearCursor(); }

        public void OpenAdvanced()
        {
            _flyout.Hide();
            if (_advanced == null || _advanced.IsDisposed) _advanced = new AdvancedForm(this);
            _advanced.Show();
            _advanced.WindowState = FormWindowState.Normal;
            _advanced.Activate();
        }

        public void OpenSettingsFile()
        {
            Settings.Save();
            try { Process.Start("notepad.exe", "\"" + Settings.FilePath + "\""); } catch { }
        }

        void ReloadSettings()
        {
            Settings = Settings.Load();
            RegisterHotkeys();
            _flyout.SetMonitors(_monitorNames, SelectedMonitor);
            _flyout.RebuildPresets();
            _osd.ShowText("Iestatījumi pārlādēti");
        }

        static bool AutostartEnabled
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(RunName) != null;
            }
        }

        static void SetAutostart(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\" --tray");
                else k.DeleteValue(RunName, false);
            }
        }

        readonly List<Action> _menuChecks = new List<Action>();

        void RefreshMenuChecks()
        {
            foreach (var a in _menuChecks) a();
        }

        bool Known(int mon, byte code, out uint value)
        {
            uint[] c;
            lock (_cache)
            {
                if (_cache.TryGetValue(mon + ":" + code, out c)) { value = c[0]; return true; }
            }
            value = 0;
            return false;
        }

        void BuildMenu(ContextMenuStrip menu)
        {
            menu.Items.Clear();
            menu.Items.Add("Atvērt", null, delegate { ShowFlyout(); }).Font = new Font(menu.Font, FontStyle.Bold);

            int mon = SelectedMonitor;
            _menuChecks.Clear();
            var readCodes = new List<byte>();

            var presets = new ToolStripMenuItem("Preseti");
            foreach (var name in Settings.PresetNames())
            {
                string n = name;
                var item = (ToolStripMenuItem)presets.DropDownItems.Add(n, null, delegate { ApplyPreset(n); });
                var values = Settings.ParsePreset(Settings.Get("preset." + n, ""));
                foreach (var kv in values) if (!readCodes.Contains(kv.Key)) readCodes.Add(kv.Key);
                _menuChecks.Add(delegate
                {
                    bool all = values.Count > 0;
                    foreach (var kv in values) { uint v; if (!Known(mon, kv.Key, out v) || v != kv.Value) all = false; }
                    item.Checked = all;
                });
            }
            presets.Enabled = presets.DropDownItems.Count > 0;
            menu.Items.Add(presets);
            foreach (var g in ChoiceGroup.All)
            {
                var group = g;
                var sub = new ToolStripMenuItem(group.Title);
                foreach (var ch in Settings.Choices(group))
                {
                    string n = ch.Key; uint v = ch.Value;
                    var item = (ToolStripMenuItem)sub.DropDownItems.Add(n, null, delegate { SetChoice(group, n, v); });
                    _menuChecks.Add(delegate { uint cur; item.Checked = Known(mon, group.Code, out cur) && cur == v; });
                }
                menu.Items.Add(sub);
                if (!readCodes.Contains(group.Code)) readCodes.Add(group.Code);
            }

            var inputs = new ToolStripMenuItem("Ievade");
            foreach (var inp in Settings.Inputs())
            {
                string n = inp.Key; uint v = inp.Value;
                inputs.DropDownItems.Add(n, null, delegate { SwitchInput(n, v); });
            }
            inputs.Enabled = _usbAvailable;
            if (!_usbAvailable) inputs.ToolTipText = "Vajag monitora USB kabeli (LG HID I2C)";
            menu.Items.Add(inputs);
            var hdrState = HdrState();
            var hdr = new ToolStripMenuItem("HDR (Windows)", null, delegate { ToggleHdr(); });
            hdr.Checked = hdrState == Hdr.State.On;
            hdr.Enabled = hdrState == Hdr.State.On || hdrState == Hdr.State.Off;
            menu.Items.Add(hdr);
            menu.Items.Add("Izslēgt ekrānus", null, delegate { MonitorsOff(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Papildu (VCP kodi)…", null, delegate { OpenAdvanced(); });
            menu.Items.Add("Atvērt iestatījumu failu", null, delegate { OpenSettingsFile(); });
            menu.Items.Add("Pārlādēt iestatījumus", null, delegate { ReloadSettings(); });
            menu.Items.Add("Meklēt monitorus no jauna", null, delegate { RefreshMonitors(delegate { _osd.ShowText("Monitori: " + _monitorNames.Count); }); });
            var auto = new ToolStripMenuItem("Palaist kopā ar Windows");
            auto.Checked = AutostartEnabled;
            auto.Click += delegate { SetAutostart(!auto.Checked); };
            menu.Items.Add(auto);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Iziet", null, delegate { Quit(); });

            // Atzīmes: uzreiz no zināmajām vērtībām, tad no svaigi nolasītām (OSD varēja tās mainīt)
            RefreshMenuChecks();
            if (_monitorNames.Count > 0)
                ReadValues(mon, readCodes, delegate { }, delegate { if (menu.Visible) RefreshMenuChecks(); });

            // Tekne ir ekrāna labajā malā: apakšizvēlnes atveram pa kreisi
            foreach (ToolStripItem item in menu.Items)
            {
                var mi = item as ToolStripMenuItem;
                if (mi != null && mi.HasDropDownItems) mi.DropDownDirection = ToolStripDropDownDirection.Left;
            }
        }

        void Quit()
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            SystemEvents.PowerModeChanged -= OnPowerChanged;
            _hotkeys.UnregisterAll();
            _hotkeys.DestroyHandle();
            _tray.Visible = false;
            _tray.Dispose();
            var mons = _monitors;
            _monitors = new List<PhysMon>();
            _worker.Post(delegate { Ddc.Release(mons); if (_usb != null) _usb.Dispose(); });
            _worker.Dispose();
            ExitThread();
        }
    }

    /// <summary>Neredzams logs, kas saņem WM_HOTKEY.</summary>
    sealed class HotkeyWindow : NativeWindow
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public event Action<int> Pressed;
        readonly List<int> _ids = new List<int>();
        int _next = 1;

        public HotkeyWindow() { CreateHandle(new CreateParams()); }

        /// <summary>"Ctrl+Alt+PageUp" -> id, vai -1, ja neizdevās.</summary>
        public int Register(string combo)
        {
            uint mods = 0, vk = 0;
            foreach (var raw in combo.Split('+'))
            {
                var p = raw.Trim();
                if (p.Length == 0) continue;
                switch (p.ToLowerInvariant())
                {
                    case "ctrl": case "control": mods |= 2; break;
                    case "alt": mods |= 1; break;
                    case "shift": mods |= 4; break;
                    case "win": mods |= 8; break;
                    default:
                        if (p.Length == 1 && char.IsDigit(p[0])) p = "D" + p;
                        try
                        {
                            var k = (Keys)Enum.Parse(typeof(Keys), p, true);
                            if (char.IsDigit(p[0])) return -1; // "123" — skaitlis, nevis taustiņš
                            vk = (uint)k;
                        }
                        catch { return -1; }
                        break;
                }
            }
            if (vk == 0) return -1;
            int id = _next++;
            if (!RegisterHotKey(Handle, id, mods, vk)) return -1;
            _ids.Add(id);
            return id;
        }

        public void UnregisterAll()
        {
            foreach (var id in _ids) UnregisterHotKey(Handle, id);
            _ids.Clear();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && Pressed != null) Pressed(m.WParam.ToInt32());
            base.WndProc(ref m);
        }
    }

    static class Icons
    {
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        /// <summary>Ikona tiek uzzīmēta kodā: monitora kontūra ar "sauli".</summary>
        public static Icon Tray()
        {
            int sz = SystemInformation.SmallIconSize.Width;
            if (sz < 16) sz = 16;
            float s = sz / 32f;
            using (var bmp = new Bitmap(sz, sz))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var pen = new Pen(Color.White, 2.6f * s))
                {
                    g.DrawRectangle(pen, 2.5f * s, 4.5f * s, 27f * s, 18f * s);
                    g.DrawLine(pen, 16 * s, 23 * s, 16 * s, 27.5f * s);
                    g.DrawLine(pen, 9 * s, 28.5f * s, 23 * s, 28.5f * s);
                }
                using (var b = new SolidBrush(Color.FromArgb(255, 196, 60)))
                    g.FillEllipse(b, 11 * s, 8.5f * s, 10 * s, 10 * s);
                IntPtr h = bmp.GetHicon();
                var icon = (Icon)Icon.FromHandle(h).Clone();
                DestroyIcon(h);
                return icon;
            }
        }
    }

    /// <summary>
    /// Teknes izvēlne atveras ekrāna labajā malā un apakšizvēlnes pa kreisi,
    /// tāpēc arī bultiņu zīmējam rindas kreisajā pusē (tukšajā ikonu joslā), vērstu pa kreisi.
    /// </summary>
    sealed class LeftArrowRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            var mi = e.Item as ToolStripMenuItem;
            if (mi != null && mi.HasDropDownItems && mi.DropDownDirection == ToolStripDropDownDirection.Left)
            {
                var r = e.ArrowRectangle;
                int margin = mi.Height; // ikonu josla ir aptuveni rindas augstuma platumā
                e.ArrowRectangle = new Rectangle(Math.Max(0, (margin - r.Width) / 2), r.Top, r.Width, r.Height);
                e.Direction = ArrowDirection.Left;
            }
            base.OnRenderArrow(e);
        }
    }
}
