using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;

namespace MonCtl
{
    static class Program
    {
        /// <summary>MonCtl.exe — ikona teknē. "--tray" = startēt bez loga (autostartam).</summary>
        [STAThread]
        static void Main(string[] args)
        {
            bool created;
            using (var mutex = new Mutex(true, "MonCtl.SingleInstance", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                bool quiet = args.Length > 0 && args[0].Equals("--tray", StringComparison.OrdinalIgnoreCase);
                Application.Run(new TrayApp(!quiet));
            }
        }
    }

    /// <summary>MonCtlCli.exe — komandrinda skriptiem un AutoHotkey u.c.</summary>
    static class Cli
    {
        static int Main(string[] argv)
        {
            var args = new List<string>(argv);
            int mon = 0;
            bool force = args.Remove("--force");
            int mi = args.IndexOf("--mon");
            if (mi >= 0 && mi + 1 < args.Count) { int.TryParse(args[mi + 1], out mon); mon--; args.RemoveRange(mi, 2); }

            if (args.Count == 0) { Usage(); return 1; }

            string first = args[0].ToLowerInvariant();
            if (first == "usb" || first == "input") return UsbCommand(args, force);

            var monitors = Ddc.Enumerate();
            try
            {
                string cmd = args[0].ToLowerInvariant();
                if (cmd == "list")
                {
                    if (monitors.Count == 0) Console.WriteLine("DDC/CI monitori nav atrasti.");
                    foreach (var m in monitors)
                    {
                        uint cur, max;
                        string b = Ddc.TryGet(m, Ddc.Brightness, out cur, out max) ? cur + "/" + max : "neatbild";
                        Console.WriteLine((m.Index + 1) + "  " + m.Name + "  " + m.Device + "  spilgtums " + b);
                    }
                    return 0;
                }

                if (mon < 0 || mon >= monitors.Count) { Console.Error.WriteLine("Monitors nr. " + (mon + 1) + " nav atrasts."); return 2; }
                var mtr = monitors[mon];

                if (cmd == "hdr")
                {
                    var st = Hdr.Get(mtr.Device);
                    string arg = args.Count > 1 ? args[1].ToLowerInvariant() : "";
                    if (arg == "calibrate")
                    {
                        string cal = Hdr.LoadCalibration(mtr.Device);
                        Console.WriteLine(cal ?? "Profilam nav kalibrācijas līkņu — ielādētas lineāras.");
                        return 0;
                    }
                    if (arg == "")
                    {
                        Console.WriteLine("HDR: " + (st == Hdr.State.On ? "ieslēgts" : st == Hdr.State.Off ? "izslēgts" :
                            st == Hdr.State.NotSupported ? "netiek atbalstīts" : "nezināms") + "  (" + mtr.Device + ")");
                        return 0;
                    }
                    if (st == Hdr.State.NotSupported || st == Hdr.State.Unknown) { Console.Error.WriteLine("Šim displejam HDR nav pieejams."); return 2; }
                    bool on = arg == "on" ? true : arg == "off" ? false : st != Hdr.State.On;
                    if (arg != "on" && arg != "off" && arg != "toggle") { Usage(); return 1; }
                    string msg;
                    bool done = Hdr.Switch(mtr.Device, on, out msg);
                    Console.WriteLine(msg);
                    return done ? 0 : 3;
                }

                if (cmd == "preset")
                {
                    if (args.Count < 2) { Usage(); return 1; }
                    var values = Settings.ParsePreset(Settings.Load().Get("preset." + args[1], ""));
                    if (values.Count == 0) { Console.Error.WriteLine("Preset '" + args[1] + "' nav atrasts."); return 2; }
                    bool ok = true;
                    foreach (var kv in values) ok &= Ddc.TrySet(mtr, kv.Key, kv.Value);
                    return ok ? 0 : 3;
                }

                var group = ChoiceGroup.Find(cmd);
                if (group != null)
                {
                    var choices = Settings.Load().Choices(group);
                    if (args.Count < 2)
                    {
                        uint cur, max;
                        string now = Ddc.TryGet(mtr, group.Code, out cur, out max) ? cur.ToString() : "neatbild";
                        foreach (var ch in choices) if (now == ch.Value.ToString()) now += " (" + ch.Key + ")";
                        Console.WriteLine(group.Title + " — pašreizējais: " + now);
                        foreach (var ch in choices) Console.WriteLine("  " + ch.Key + " = " + ch.Value);
                        return 0;
                    }
                    string want = string.Join(" ", args.GetRange(1, args.Count - 1).ToArray());
                    foreach (var ch in choices)
                    {
                        if (!ch.Key.Equals(want, StringComparison.OrdinalIgnoreCase) &&
                            !ch.Key.Replace(" ", "").Equals(want.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)) continue;
                        if (!Ddc.TrySet(mtr, group.Code, ch.Value)) { Console.Error.WriteLine("Neizdevās."); return 3; }
                        Console.WriteLine(group.Title + ": " + ch.Key);
                        return 0;
                    }
                    Console.Error.WriteLine("Nezināma vērtība '" + want + "'. Pieejamās: MonCtlCli " + group.Key);
                    return 1;
                }

                if (cmd == "watch")
                {
                    // Tikai lasīšana: atrod kodus, uz kuriem monitors atbild, un ziņo par katru izmaiņu.
                    // Noder, lai noskaidrotu, kurš kods atbilst kuram OSD iestatījumam.
                    int seconds = 300;
                    if (args.Count > 1) int.TryParse(args[1], out seconds);
                    Console.WriteLine("Meklē kodus, uz kuriem monitors atbild (~15 s)...");
                    var codes = new List<byte>();
                    var last = new Dictionary<byte, uint>();
                    for (int c = 0; c <= 0xFF; c++)
                    {
                        uint cur, max;
                        if (Ddc.IsBlocked((byte)c) || !Ddc.TryGet(mtr, (byte)c, out cur, out max)) continue;
                        codes.Add((byte)c);
                        last[(byte)c] = cur;
                    }
                    Console.WriteLine(codes.Count + " kodi. Novēro " + seconds + " s — maini iestatījumus monitora OSD.");
                    var end = DateTime.Now.AddSeconds(seconds);
                    while (DateTime.Now < end)
                    {
                        int failsInRow = 0;
                        foreach (var vc in codes)
                        {
                            uint cur, max;
                            if (!Ddc.TryGet(mtr, vc, out cur, out max))
                            {
                                // Pēc signāla pārstartēšanas (piem. Adaptive-Sync, Dual-Mode) vecais rokturis vairs nestrādā.
                                if (++failsInRow < 3) continue;
                                Console.WriteLine(string.Format("{0:HH:mm:ss}  monitors neatbild — meklē no jauna", DateTime.Now));
                                Ddc.Release(monitors);
                                Thread.Sleep(1000);
                                monitors = Ddc.Enumerate();
                                mtr = mon < monitors.Count ? monitors[mon] : null;
                                break;
                            }
                            failsInRow = 0;
                            if (cur == last[vc]) continue;
                            Console.WriteLine(string.Format("{0:HH:mm:ss}  0x{1:X2}  {2} -> {3}   (0x{4:X} -> 0x{5:X})  {6}",
                                DateTime.Now, vc, last[vc], cur, last[vc], cur, Ddc.NameOf(vc)));
                            last[vc] = cur;
                        }
                    }
                    return 0;
                }

                if (cmd == "dump")
                {
                    for (int c = 0; c <= 0xFF; c++)
                    {
                        if (Ddc.IsBlocked((byte)c)) continue;
                        uint cur, max;
                        if (Ddc.TryGet(mtr, (byte)c, out cur, out max))
                            Console.WriteLine(string.Format("0x{0:X2}  {1,6}  max {2,6}  {3}", c, cur, max, Ddc.NameOf((byte)c)));
                    }
                    return 0;
                }

                byte code;
                int valueArg;
                switch (cmd)
                {
                    case "brightness": code = Ddc.Brightness; valueArg = 1; break;
                    case "contrast": code = Ddc.Contrast; valueArg = 1; break;
                    case "volume": code = Ddc.Volume; valueArg = 1; break;
                    case "get":
                    case "set":
                        if (args.Count < 2 || !Settings.TryParseCode(args[1], out code)) { Usage(); return 1; }
                        valueArg = 2;
                        if (cmd == "get") args.RemoveRange(2, args.Count - 2);
                        else if (args.Count < 3) { Usage(); return 1; }
                        break;
                    default: Usage(); return 1;
                }

                uint current, maximum;
                if (args.Count <= valueArg)
                {
                    if (!Ddc.TryGet(mtr, code, out current, out maximum)) { Console.Error.WriteLine("Monitors neatbild."); return 3; }
                    Console.WriteLine(current + " " + maximum);
                    return 0;
                }

                if (Ddc.IsBlocked(code)) { Console.Error.WriteLine("Kods 0x" + code.ToString("X2") + " ir bloķēts (atiestatīšana)."); return 4; }
                if (Ddc.IsRisky(code) && !force) { Console.Error.WriteLine("Kods 0x" + code.ToString("X2") + " ir riskants — pievieno --force."); return 4; }

                string v = args[valueArg];
                long target;
                if (v.StartsWith("+") || v.StartsWith("-"))
                {
                    if (!Ddc.TryGet(mtr, code, out current, out maximum)) { Console.Error.WriteLine("Monitors neatbild."); return 3; }
                    target = Math.Max(0, Math.Min((long)maximum, (long)current + long.Parse(v)));
                }
                else if (!long.TryParse(v, out target) || target < 0 || target > 0xFFFF) { Console.Error.WriteLine("Nepareiza vērtība."); return 1; }

                if (!Ddc.TrySet(mtr, code, (uint)target)) { Console.Error.WriteLine("Neizdevās."); return 3; }
                Console.WriteLine(target);
                return 0;
            }
            finally { Ddc.Release(monitors); }
        }

        /// <summary>Komandas caur LG USB HID I2C tiltu.</summary>
        static int UsbCommand(List<string> args, bool force)
        {
            using (var usb = LgUsb.Open())
            {
                if (usb == null) { Console.Error.WriteLine("LG USB tilts (HID I2C) nav atrasts. Vai monitora USB kabelis ir pieslēgts?"); return 2; }

                if (args[0].ToLowerInvariant() == "input")
                {
                    var inputs = Settings.Load().Inputs();
                    if (args.Count < 2)
                    {
                        foreach (var kv in inputs) Console.WriteLine(kv.Key + "  (0x" + kv.Value.ToString("X2") + ")");
                        return 0;
                    }
                    string want = string.Join(" ", args.GetRange(1, args.Count - 1).ToArray());
                    foreach (var kv in inputs)
                    {
                        if (!kv.Key.Equals(want, StringComparison.OrdinalIgnoreCase) &&
                            !kv.Key.Replace(" ", "").Equals(want.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)) continue;
                        if (!usb.TrySetLg(0xF4, kv.Value)) { Console.Error.WriteLine("Neizdevās."); return 3; }
                        Console.WriteLine("Ievade: " + kv.Key);
                        return 0;
                    }
                    Console.Error.WriteLine("Nezināma ievade '" + want + "'. Pieejamās: MonCtlCli input");
                    return 1;
                }

                string sub = args.Count > 1 ? args[1].ToLowerInvariant() : "";
                byte code;
                uint cur, max;
                if (sub == "caps") { Console.WriteLine(usb.Capabilities()); return 0; }
                if (sub == "get" && args.Count >= 3 && Settings.TryParseCode(args[2], out code))
                {
                    if (!usb.TryGet(code, out cur, out max)) { Console.Error.WriteLine("Monitors neatbild."); return 3; }
                    Console.WriteLine(cur + " " + max);
                    return 0;
                }
                if ((sub == "set" || sub == "setlg") && args.Count >= 4 && Settings.TryParseCode(args[2], out code))
                {
                    uint value;
                    var v = args[3].Trim();
                    bool parsed = v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                        ? uint.TryParse(v.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out value)
                        : uint.TryParse(v, out value);
                    if (!parsed || value > 0xFFFF) { Console.Error.WriteLine("Nepareiza vērtība."); return 1; }
                    if (Ddc.IsBlocked(code)) { Console.Error.WriteLine("Kods 0x" + code.ToString("X2") + " ir bloķēts (atiestatīšana)."); return 4; }
                    if ((sub == "setlg" || Ddc.IsRisky(code)) && !force) { Console.Error.WriteLine("Riskanta komanda — pievieno --force."); return 4; }
                    bool ok = sub == "setlg" ? usb.TrySetLg(code, value) : usb.TrySet(code, value);
                    if (!ok) { Console.Error.WriteLine("Neizdevās."); return 3; }
                    Console.WriteLine(value);
                    return 0;
                }
                Usage();
                return 1;
            }
        }

        static void Usage()
        {
            Console.WriteLine(@"MonCtlCli — monitora vadība caur DDC/CI

  MonCtlCli list                      monitoru saraksts
  MonCtlCli brightness [v|+n|-n]      spilgtums (bez vērtības — nolasa)
  MonCtlCli contrast   [v|+n|-n]
  MonCtlCli volume     [v|+n|-n]
  MonCtlCli preset <nosaukums>        preset no settings.ini
  MonCtlCli gamemode [nosaukums]      LG Game Mode (bez nosaukuma — pašreizējais)
  MonCtlCli colortemp [nosaukums]     Color temp: Custom, Warm, Medium, Cool
  MonCtlCli hdr [on|off|toggle]       Windows HDR (bez argumenta — stāvoklis); pēc izslēgšanas ielādē kalibrāciju
  MonCtlCli hdr calibrate             ielādē displeja profila kalibrācijas līknes (vcgt)
  MonCtlCli get <kods>                jebkurš VCP kods (hex)
  MonCtlCli set <kods> <vērtība>      riskantiem kodiem vajag --force
  MonCtlCli dump                      visi kodi, uz kuriem monitors atbild
  MonCtlCli watch [sekundes]          rāda kodus, kas mainās (maini OSD iestatījumus)

  Caur monitora USB kabeli (LG HID I2C tilts):
  MonCtlCli input                     ievades no settings.ini
  MonCtlCli input <nosaukums>         pārslēgt ievadi (piem. ""HDMI 1"")
  MonCtlCli usb caps                  monitora capabilities virkne
  MonCtlCli usb get <kods>
  MonCtlCli usb set <kods> <vērt.>    standarta (avots 0x51)
  MonCtlCli usb setlg <kods> <vērt.>  LG īpašā (avots 0x50), vajag --force

  --mon N   monitors nr. N (no 1), tikai DDC pa kabeli");
        }
    }
}
