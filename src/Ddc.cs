using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace MonCtl
{
    /// <summary>Viens fizisks monitors, ko Windows ļauj vadīt caur DDC/CI.</summary>
    public sealed class PhysMon
    {
        public IntPtr Handle;
        public string Name;
        public string Device;
        public int Index;
        public override string ToString() { return (Index + 1) + ": " + Name; }
    }

    /// <summary>
    /// Plāns slānis virs Windows Monitor Configuration API (dxva2.dll).
    /// Viss notiek lokāli pa monitora kabeli (I²C). Nekāda tīkla.
    /// </summary>
    public static class Ddc
    {
        public const byte Brightness = 0x10;
        public const byte Contrast = 0x12;
        public const byte Volume = 0x62;
        public const byte Sharpness = 0x87;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr lprcMonitor, IntPtr data);

        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc cb, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);
        [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);
        [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count, [Out] PHYSICAL_MONITOR[] arr);
        [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitor(IntPtr hPhysicalMonitor);
        [DllImport("dxva2.dll")] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, out uint type, out uint current, out uint maximum);
        [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr h, byte code, uint value);

        public static List<PhysMon> Enumerate()
        {
            var result = new List<PhysMon>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate (IntPtr hMon, IntPtr hdc, IntPtr rc, IntPtr data)
            {
                var info = new MONITORINFOEX();
                info.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
                GetMonitorInfo(hMon, ref info);

                uint n;
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out n) || n == 0) return true;
                var arr = new PHYSICAL_MONITOR[n];
                if (!GetPhysicalMonitorsFromHMONITOR(hMon, n, arr)) return true;
                foreach (var pm in arr)
                {
                    var name = (pm.szPhysicalMonitorDescription ?? "").Trim();
                    if (name.Length == 0 || name == "Generic PnP Monitor") name = "Monitors";
                    result.Add(new PhysMon { Handle = pm.hPhysicalMonitor, Name = name, Device = info.szDevice, Index = result.Count });
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }

        public static void Release(IEnumerable<PhysMon> monitors)
        {
            if (monitors == null) return;
            foreach (var m in monitors) DestroyPhysicalMonitor(m.Handle);
        }

        /// <summary>Nolasa VCP vērtību. DDC/CI mēdz būt kaprīzs, tāpēc pāris mēģinājumi.</summary>
        public static bool TryGet(PhysMon m, byte code, out uint current, out uint maximum)
        {
            current = maximum = 0;
            if (m == null) return false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint type;
                if (GetVCPFeatureAndVCPFeatureReply(m.Handle, code, out type, out current, out maximum)) return true;
                Thread.Sleep(40);
            }
            return false;
        }

        public static bool TrySet(PhysMon m, byte code, uint value)
        {
            if (m == null || IsBlocked(code)) return false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (SetVCPFeature(m.Handle, code, value)) return true;
                Thread.Sleep(40);
            }
            return false;
        }

        /// <summary>
        /// Rūpnīcas atiestatīšanas u.c. neatgriezeniskas komandas (0x00–0x0A, izņemot 0x02).
        /// Šī aplikācija tās nekad nesūta.
        /// </summary>
        public static bool IsBlocked(byte code)
        {
            return code <= 0x0A && code != 0x02;
        }

        /// <summary>Kodi, kuru rakstīšana var darīt kaut ko negaidītu: barošana, ievade, OSD, ražotāja kodi.</summary>
        public static bool IsRisky(byte code)
        {
            return code >= 0xE0 || code == 0xD6 || code == 0x60 || code == 0xCA || code == 0xCC || code == 0xB0;
        }

        static readonly Dictionary<byte, string> Names = new Dictionary<byte, string>
        {
            { 0x02, "New control value" }, { 0x0B, "Krāsu temp. solis" }, { 0x0C, "Krāsu temperatūra" },
            { 0x0E, "Clock" }, { 0x10, "Spilgtums" }, { 0x12, "Kontrasts" }, { 0x14, "Krāsu preset" },
            { 0x16, "Sarkanais (gain)" }, { 0x18, "Zaļais (gain)" }, { 0x1A, "Zilais (gain)" },
            { 0x1E, "Auto setup" }, { 0x20, "H pozīcija" }, { 0x30, "V pozīcija" }, { 0x3E, "Clock phase" },
            { 0x52, "Active control" }, { 0x60, "Ievades avots" }, { 0x62, "Skaļums" },
            { 0x6C, "Sarkanais (black level)" }, { 0x6E, "Zaļais (black level)" }, { 0x70, "Zilais (black level)" },
            { 0x87, "Asums" }, { 0x8D, "Audio mute" }, { 0xAC, "H frekvence" }, { 0xAE, "V frekvence" },
            { 0xB0, "Saglabāt/atjaunot iestat." }, { 0xB6, "Ekrāna tehnoloģija" }, { 0xC0, "Darba stundas" },
            { 0xC6, "App enable key" }, { 0xC8, "Kontroliera tips" }, { 0xC9, "Firmware versija" },
            { 0xCA, "OSD" }, { 0xCC, "OSD valoda" }, { 0xD6, "Barošanas režīms" }, { 0xDC, "Attēla režīms" },
            { 0xDF, "VCP versija" },
        };

        public static string NameOf(byte code)
        {
            string n;
            if (Names.TryGetValue(code, out n)) return n;
            if (code >= 0xE0) return "Ražotāja kods";
            return "";
        }
    }

    /// <summary>
    /// Viens fona pavediens visai DDC komunikācijai, lai UI nekad neiesalst.
    /// PostLatest() ar to pašu atslēgu aizvieto vēl neizpildīto darbu —
    /// velkot slīdni, monitoram aiziet tikai pēdējā vērtība.
    /// </summary>
    public sealed class DdcWorker : IDisposable
    {
        readonly object _lock = new object();
        readonly Queue<Action> _queue = new Queue<Action>();
        readonly Dictionary<string, Action> _latest = new Dictionary<string, Action>();
        readonly List<string> _latestOrder = new List<string>();
        readonly AutoResetEvent _signal = new AutoResetEvent(false);
        volatile bool _stop;

        public DdcWorker()
        {
            var t = new Thread(Loop);
            t.IsBackground = true;
            t.Name = "DDC";
            t.Start();
        }

        public void Post(Action work)
        {
            lock (_lock) _queue.Enqueue(work);
            _signal.Set();
        }

        public void PostLatest(string key, Action work)
        {
            lock (_lock)
            {
                if (!_latest.ContainsKey(key)) _latestOrder.Add(key);
                _latest[key] = work;
            }
            _signal.Set();
        }

        void Loop()
        {
            while (!_stop)
            {
                Action next = null;
                lock (_lock)
                {
                    if (_latestOrder.Count > 0)
                    {
                        var key = _latestOrder[0];
                        _latestOrder.RemoveAt(0);
                        next = _latest[key];
                        _latest.Remove(key);
                    }
                    else if (_queue.Count > 0)
                    {
                        next = _queue.Dequeue();
                    }
                }
                if (next == null) { _signal.WaitOne(); continue; }
                try { next(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }
        }

        public void Dispose()
        {
            _stop = true;
            _signal.Set();
        }
    }
}
