using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MonCtl
{
    /// <summary>
    /// Windows HDR (Advanced Color) pārslēgšana caur DisplayConfig API un kalibrācijas līkņu (vcgt)
    /// ielāde no displeja krāsu profila. HDR režīmā Windows videokartes līknes neizmanto, tāpēc pēc
    /// atgriešanās SDR tās ielādējam no jauna.
    /// </summary>
    public static class Hdr
    {
        public enum State { Unknown, NotSupported, Off, On }

        // ---------- DisplayConfig ----------

        [StructLayout(LayoutKind.Sequential)]
        struct LUID { public uint Low; public int High; }

        [StructLayout(LayoutKind.Sequential)]
        struct PATH_SOURCE { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }

        [StructLayout(LayoutKind.Sequential)]
        struct PATH_TARGET
        {
            public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology;
            public uint rotation; public uint scaling; public uint refreshNum; public uint refreshDen;
            public uint scanLineOrdering; public int targetAvailable; public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PATH_INFO { public PATH_SOURCE source; public PATH_TARGET target; public uint flags; }

        [StructLayout(LayoutKind.Sequential, Size = 64)]
        struct MODE_INFO { public uint infoType; public uint id; public LUID adapterId; }

        [StructLayout(LayoutKind.Sequential)]
        struct HEADER { public uint type; public uint size; public LUID adapterId; public uint id; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SOURCE_NAME
        {
            public HEADER header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct COLOR_INFO { public HEADER header; public uint value; public uint colorEncoding; public uint bitsPerColorChannel; }

        [StructLayout(LayoutKind.Sequential)]
        struct COLOR_STATE { public HEADER header; public uint value; }

        const uint QDC_ONLY_ACTIVE_PATHS = 2;
        const uint GET_SOURCE_NAME = 1, GET_ADVANCED_COLOR_INFO = 9, SET_ADVANCED_COLOR_STATE = 10;

        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] PATH_INFO[] paths, ref uint numModes, [Out] MODE_INFO[] modes, IntPtr topology);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref SOURCE_NAME info);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref COLOR_INFO info);
        [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(ref COLOR_STATE info);

        /// <summary>Atrod aktīvo ceļu, kura avots ir dotais GDI displejs (piem. \\.\DISPLAY1).</summary>
        static bool FindTarget(string gdiDevice, out LUID adapter, out uint targetId)
        {
            adapter = new LUID(); targetId = 0;
            uint np, nm;
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out np, out nm) != 0) return false;
            var paths = new PATH_INFO[np];
            var modes = new MODE_INFO[nm];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return false;
            for (int i = 0; i < np; i++)
            {
                var sn = new SOURCE_NAME();
                sn.header.type = GET_SOURCE_NAME;
                sn.header.size = (uint)Marshal.SizeOf(typeof(SOURCE_NAME));
                sn.header.adapterId = paths[i].source.adapterId;
                sn.header.id = paths[i].source.id;
                if (DisplayConfigGetDeviceInfo(ref sn) != 0) continue;
                if (!string.Equals(sn.viewGdiDeviceName, gdiDevice, StringComparison.OrdinalIgnoreCase)) continue;
                adapter = paths[i].target.adapterId;
                targetId = paths[i].target.id;
                return true;
            }
            return false;
        }

        public static State Get(string gdiDevice)
        {
            LUID a; uint t;
            if (!FindTarget(gdiDevice, out a, out t)) return State.Unknown;
            var ci = new COLOR_INFO();
            ci.header.type = GET_ADVANCED_COLOR_INFO;
            ci.header.size = (uint)Marshal.SizeOf(typeof(COLOR_INFO));
            ci.header.adapterId = a;
            ci.header.id = t;
            if (DisplayConfigGetDeviceInfo(ref ci) != 0) return State.Unknown;
            if ((ci.value & 1) == 0 || (ci.value & 8) != 0) return State.NotSupported; // nav atbalsta / piespiedu kārtā izslēgts
            return (ci.value & 2) != 0 ? State.On : State.Off;
        }

        public static bool Set(string gdiDevice, bool on)
        {
            LUID a; uint t;
            if (!FindTarget(gdiDevice, out a, out t)) return false;
            var cs = new COLOR_STATE();
            cs.header.type = SET_ADVANCED_COLOR_STATE;
            cs.header.size = (uint)Marshal.SizeOf(typeof(COLOR_STATE));
            cs.header.adapterId = a;
            cs.header.id = t;
            cs.value = on ? 1u : 0u;
            return DisplayConfigSetDeviceInfo(ref cs) == 0;
        }

        /// <summary>
        /// Ieslēdz/izslēdz HDR un pagaida, līdz Windows to pabeidz. Pēc atgriešanās SDR ielādē kalibrāciju.
        /// Bloķē (līdz ~6 s) — saukt no fona pavediena.
        /// </summary>
        public static bool Switch(string gdiDevice, bool on, out string message)
        {
            if (!Set(gdiDevice, on)) { message = "Windows nepieņēma HDR pārslēgšanu"; return false; }
            var want = on ? State.On : State.Off;
            for (int i = 0; i < 30 && Get(gdiDevice) != want; i++) Thread.Sleep(200);
            if (on) { message = "HDR ieslēgts"; return true; }
            Thread.Sleep(1500); // displeja režīma maiņa; pēc tās līknes tiek atiestatītas
            string cal = LoadCalibration(gdiDevice);
            message = "HDR izslēgts" + (cal != null ? " · " + cal : "");
            return true;
        }

        // ---------- kalibrācija (vcgt) ----------

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateDC(string driver, string device, string output, IntPtr init);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool GetICMProfile(IntPtr dc, ref uint size, StringBuilder name);
        [DllImport("gdi32.dll")] static extern bool SetDeviceGammaRamp(IntPtr dc, ushort[] ramp);

        /// <summary>Ielādē displeja noklusētā krāsu profila kalibrācijas līknes. Atgriež īsu aprakstu vai null.</summary>
        public static string LoadCalibration(string gdiDevice)
        {
            IntPtr dc = CreateDC(null, gdiDevice, null, IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            try
            {
                uint size = 520;
                var sb = new StringBuilder((int)size);
                if (!GetICMProfile(dc, ref size, sb)) return null;
                string path = sb.ToString();
                ushort[] ramp = ReadVcgt(path);
                bool calibrated = ramp != null;
                if (ramp == null) ramp = LinearRamp(); // profils bez līknēm — lineāras
                bool ok = false;
                for (int i = 0; i < 5 && !(ok = SetDeviceGammaRamp(dc, ramp)); i++) Thread.Sleep(400);
                if (!ok) return "kalibrāciju neizdevās ielādēt";
                return calibrated ? "kalibrācija: " + Path.GetFileNameWithoutExtension(path) : null;
            }
            finally { DeleteDC(dc); }
        }

        static ushort[] LinearRamp()
        {
            var r = new ushort[768];
            for (int c = 0; c < 3; c++) for (int i = 0; i < 256; i++) r[c * 256 + i] = (ushort)(i * 257);
            return r;
        }

        static uint U32(byte[] b, int o) { return (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]); }
        static int U16(byte[] b, int o) { return b[o] << 8 | b[o + 1]; }
        static double S15(byte[] b, int o) { return (int)U32(b, o) / 65536.0; }

        /// <summary>Nolasa ICC profila vcgt tagu kā 3×256 gamma rampu (vai null, ja tā nav).</summary>
        public static ushort[] ReadVcgt(string path)
        {
            byte[] b;
            try { b = File.ReadAllBytes(path); } catch { return null; }
            if (b.Length < 132) return null;
            uint count = U32(b, 128);
            for (int i = 0; i < count && 132 + 12 * i + 12 <= b.Length; i++)
            {
                int p = 132 + 12 * i;
                if (Encoding.ASCII.GetString(b, p, 4) != "vcgt") continue;
                int off = (int)U32(b, p + 4);
                if (off + 12 > b.Length) return null;
                uint kind = U32(b, off + 8);
                var ramp = new ushort[768];
                if (kind == 0) // tabula
                {
                    int ch = U16(b, off + 12), n = U16(b, off + 14), esz = U16(b, off + 16);
                    int data = off + 18;
                    if ((ch != 1 && ch != 3) || n < 2 || (esz != 1 && esz != 2) || data + ch * n * esz > b.Length) return null;
                    for (int c = 0; c < 3; c++)
                    {
                        int src = ch == 1 ? 0 : c;
                        for (int k = 0; k < 256; k++)
                        {
                            double pos = k * (n - 1) / 255.0;
                            int j = (int)pos; int j2 = Math.Min(j + 1, n - 1); double f = pos - j;
                            double v1 = Entry(b, data, src, n, esz, j), v2 = Entry(b, data, src, n, esz, j2);
                            ramp[c * 256 + k] = (ushort)Math.Round(v1 + (v2 - v1) * f);
                        }
                    }
                    return ramp;
                }
                if (kind == 1) // formula: gamma, min, max katram kanālam
                {
                    for (int c = 0; c < 3; c++)
                    {
                        double g = S15(b, off + 12 + c * 12), mn = S15(b, off + 16 + c * 12), mx = S15(b, off + 20 + c * 12);
                        for (int k = 0; k < 256; k++)
                            ramp[c * 256 + k] = (ushort)Math.Round(65535 * Math.Max(0, Math.Min(1, mn + (mx - mn) * Math.Pow(k / 255.0, g))));
                    }
                    return ramp;
                }
                return null;
            }
            return null;
        }

        static double Entry(byte[] b, int data, int ch, int n, int esz, int k)
        {
            int o = data + (ch * n + k) * esz;
            return esz == 1 ? b[o] * 257.0 : U16(b, o);
        }
    }
}
