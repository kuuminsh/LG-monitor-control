using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace MonCtl
{
    /// <summary>
    /// DDC/CI caur LG monitora USB "HID I2C" tiltu (VID 043E, vendor usage page 0xFF00).
    /// Tās pašas MCCS komandas, kas pa video kabeli, bet ar vienu priekšrocību: var sūtīt arī
    /// ar avota adresi 0x50 (LG īpašās komandas, piem. ievades pārslēgšana), ko Windows
    /// dxva2 API pa kabeli neļauj.
    ///
    /// Rāmis (64 baiti, Windows priekšā liek report ID 00):
    ///   08 seq 55 op len 00 kind 37 &lt;ddc&gt;
    ///   op=03/kind=03 — I²C rakstīšana, op=04/kind=0B — I²C nolasīšana (len = gaidāmo baitu skaits)
    ///   ddc = src (80|n) &lt;n baiti&gt; chk,  chk = 6E ^ visi iepriekšējie baiti
    /// Atbilde: len seq 55 status &lt;I²C dati: 6E (80|n) ... chk&gt;
    /// Tilts reizēm atdod sabojātus datus, tāpēc katra atbilde tiek pārbaudīta ar kontrolsummu.
    /// </summary>
    public sealed class LgUsb : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest;
        }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, out HIDP_CAPS caps);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, int index, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int required, IntPtr info);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

        const byte Tag = 0x55;
        const int ReportSize = 65;

        readonly FileStream _stream;
        public readonly string Path;
        byte _seq;

        LgUsb(string path, FileStream stream) { Path = path; _stream = stream; }

        /// <summary>Atrod un atver pirmo LG HID I2C tiltu. null, ja tāda nav.</summary>
        public static LgUsb Open()
        {
            Guid g;
            HidD_GetHidGuid(out g);
            IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12 /*PRESENT|INTERFACEDEVICE*/);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return null;
            try
            {
                for (int i = 0; ; i++)
                {
                    var d = new SP_DEVICE_INTERFACE_DATA();
                    d.cbSize = Marshal.SizeOf(d);
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) return null;
                    int required;
                    SetupDiGetDeviceInterfaceDetail(set, ref d, IntPtr.Zero, 0, out required, IntPtr.Zero);
                    IntPtr buf = Marshal.AllocHGlobal(required);
                    string path;
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref d, buf, required, out required, IntPtr.Zero)) continue;
                        path = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                    }
                    finally { Marshal.FreeHGlobal(buf); }

                    if (path.IndexOf("vid_043e", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000 /*OVERLAPPED*/, IntPtr.Zero);
                    if (h.IsInvalid) continue;
                    if (!IsBridge(h)) { h.Dispose(); continue; }
                    return new LgUsb(path, new FileStream(h, FileAccess.ReadWrite, ReportSize, true));
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        /// <summary>Tikai vendor 0xFF00 / 0x0001 ar 64+1 baitu atskaitēm (nevis, piem., LG apgaismojuma HID).</summary>
        static bool IsBridge(SafeFileHandle h)
        {
            IntPtr pp;
            if (!HidD_GetPreparsedData(h, out pp)) return false;
            try
            {
                HIDP_CAPS caps;
                HidP_GetCaps(pp, out caps);
                return caps.UsagePage == 0xFF00 && caps.Usage == 0x0001 &&
                       caps.OutputReportByteLength == ReportSize && caps.InputReportByteLength == ReportSize;
            }
            finally { HidD_FreePreparsedData(pp); }
        }

        public void Dispose() { _stream.Dispose(); }

        // ---------- zemais līmenis ----------

        static byte[] DdcBody(byte src, byte[] cmd)
        {
            var b = new byte[cmd.Length + 3];
            b[0] = src;
            b[1] = (byte)(0x80 | cmd.Length);
            Array.Copy(cmd, 0, b, 2, cmd.Length);
            byte x = 0x6E;
            for (int i = 0; i < b.Length - 1; i++) x ^= b[i];
            b[b.Length - 1] = x;
            return b;
        }

        byte NextSeq()
        {
            _seq++;
            if (_seq == 0) _seq = 1;
            return _seq;
        }

        void Send(byte seq, byte op, byte len, byte kind, byte[] body)
        {
            var pkt = new byte[ReportSize]; // [0] = report ID 0
            pkt[1] = 0x08; pkt[2] = seq; pkt[3] = Tag; pkt[4] = op; pkt[5] = len; pkt[6] = 0x00; pkt[7] = kind; pkt[8] = 0x37;
            Array.Copy(body, 0, pkt, 9, body.Length);
            _stream.Write(pkt, 0, ReportSize);
        }

        // Viena lasīšana vienmēr "gaida rindā": ja tā beidzas ar noilgumu, to izmanto nākamreiz,
        // nevis pamet (citādi tā aprītu nākamo atbildi).
        IAsyncResult _pending;
        byte[] _pendingBuf;

        /// <summary>Gaida atbildi ar konkrēto seq; citas (vecas vai svešas) izlaiž.</summary>
        byte[] Receive(byte seq, int timeoutMs)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                if (_pending == null)
                {
                    _pendingBuf = new byte[ReportSize];
                    _pending = _stream.BeginRead(_pendingBuf, 0, ReportSize, null, null);
                }
                int left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (left <= 0 || !_pending.AsyncWaitHandle.WaitOne(Math.Max(left, 0))) return null;
                int n = _stream.EndRead(_pending);
                var buf = _pendingBuf;
                _pending = null;
                if (n < 8) continue;
                var data = new byte[n - 1];
                Array.Copy(buf, 1, data, 0, n - 1);
                if (data[1] == seq && data[2] == Tag) return data;
            }
        }

        /// <summary>
        /// I²C rakstīšana, tad nolasīšanas pieprasījums. Tilts atbild tikai uz nolasīšanu
        /// (rakstīšanai atsevišķa apstiprinājuma nav), un status=00 nozīmē, ka I²C darījums notika.
        /// ddcReply=true — atbildei jābūt derīgai DDC ziņai ar pareizu kontrolsummu.
        /// </summary>
        byte[] Transact(byte[] body, byte replyLen, bool ddcReply)
        {
            Send(NextSeq(), 0x03, (byte)body.Length, 0x03, body);
            Thread.Sleep(50);
            byte s2 = NextSeq();
            Send(s2, 0x04, replyLen, 0x0B, body);
            var d = Receive(s2, 500);
            if (d == null || d.Length < 7 || d[3] != 0x00) return null;
            if (!ddcReply) return d;
            if (d[4] != 0x6E) return null;
            int len = d[5] & 0x7F;
            if (6 + len >= d.Length) return null;
            byte x = 0x6E ^ 0x50;
            for (int k = 5; k <= 6 + len; k++) x ^= d[k];
            return x == 0 ? d : null;
        }

        // ---------- MCCS komandas ----------

        public bool TryGet(byte code, out uint current, out uint maximum)
        {
            current = maximum = 0;
            var body = DdcBody(0x51, new byte[] { 0x01, code });
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var d = Transact(body, 0x0B, true);
                if (d != null && d[6] == 0x02 && d[8] == code)
                {
                    if (d[7] != 0x00) return false; // monitors saka: neatbalstīts
                    maximum = (uint)((d[10] << 8) | d[11]);
                    current = (uint)((d[12] << 8) | d[13]);
                    return true;
                }
                Thread.Sleep(60);
            }
            return false;
        }

        /// <summary>Standarta Set VCP (avots 0x51).</summary>
        public bool TrySet(byte code, uint value)
        {
            if (Ddc.IsBlocked(code)) return false;
            return Write(0x51, code, value);
        }

        /// <summary>LG īpašā komanda (avots 0x50). Nolasīt šādā veidā monitors neļauj.</summary>
        public bool TrySetLg(byte code, uint value)
        {
            if (Ddc.IsBlocked(code)) return false;
            return Write(0x50, code, value);
        }

        bool Write(byte src, byte code, uint value)
        {
            var body = DdcBody(src, new byte[] { 0x03, code, (byte)(value >> 8), (byte)value });
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (Transact(body, src == 0x50 ? (byte)0x26 : (byte)0x0B, false) != null) return true;
                Thread.Sleep(60);
            }
            return false;
        }

        /// <summary>MCCS capabilities virkne (pa 32 baitu gabaliem).</summary>
        public string Capabilities()
        {
            var sb = new StringBuilder();
            int offset = 0, failures = 0;
            while (offset < 4096 && failures < 40)
            {
                var body = DdcBody(0x51, new byte[] { 0xF3, (byte)(offset >> 8), (byte)offset });
                var d = Transact(body, 0x26, true);
                if (d == null || d[6] != 0xE3 || ((d[7] << 8) | d[8]) != offset) { failures++; Thread.Sleep(60); continue; }
                int n = (d[5] & 0x7F) - 3;
                if (n <= 0) break;
                for (int k = 0; k < n; k++) if (d[9 + k] != 0) sb.Append((char)d[9 + k]);
                offset += n;
            }
            return sb.ToString();
        }
    }
}
