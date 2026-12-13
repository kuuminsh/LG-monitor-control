using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MonCtl
{
    /// <summary>
    /// Vienkāršs key=value fails %APPDATA%\MonCtl\settings.ini.
    /// Komentāri un rindu secība tiek saglabāti, lai failu var droši labot ar roku.
    /// </summary>
    public sealed class Settings
    {
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonCtl");
        public static readonly string FilePath = Path.Combine(Dir, "settings.ini");

        const string Defaults =
@"# MonCtl iestatījumi. Rindas ar # ir komentāri. Pēc labošanas: tekne > Pārlādēt iestatījumus.

# Kurš monitors (0 = pirmais)
monitor=0

# Spilgtuma solis karstajiem taustiņiem
step=10

# Karstie taustiņi: Ctrl / Alt / Shift / Win + taustiņš (PageUp, F9, B, 1 ...). Tukšs = izslēgts.
hotkey.brightnessUp=Ctrl+Alt+PageUp
hotkey.brightnessDown=Ctrl+Alt+PageDown
hotkey.flyout=Ctrl+Alt+M
hotkey.monitorOff=
# Presetu taustiņi: hotkey.preset.<nosaukums>=...
hotkey.preset.Diena=Ctrl+Alt+1
hotkey.preset.Nakts=Ctrl+Alt+2

# Ievades (pārslēgšana caur USB kabeli, LG komanda F4, vērtība hex).
# Zināmās LG vērtības: D0=DP1, D1=DP2, D2=USB-C/DP3, 90=HDMI1, 91=HDMI2
# Karstie taustiņi: hotkey.input.<nosaukums>=Ctrl+Alt+F1
input.DisplayPort=D0
input.HDMI 1=90
input.HDMI 2=91

# Kurus VCP kodus (hex) saglabā, spiežot '+ Saglabāt' (10=spilgtums, 12=kontrasts, 62=skaļums, 87=asums)
presetCodes=10,12

# Preseti: preset.<nosaukums>=kods:vērtība,kods:vērtība  (kods hex, vērtība decimāla)
preset.Diena=10:100,12:70
preset.Nakts=10:25,12:60
";

        readonly List<string> _lines;

        Settings(List<string> lines) { _lines = lines; }

        public static Settings Load()
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    Directory.CreateDirectory(Dir);
                    File.WriteAllText(FilePath, Defaults, new UTF8Encoding(false));
                }
                return new Settings(new List<string>(File.ReadAllLines(FilePath, Encoding.UTF8)));
            }
            catch
            {
                return new Settings(new List<string>(Defaults.Replace("\r", "").Split('\n')));
            }
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllLines(FilePath, _lines, new UTF8Encoding(false));
        }

        static bool Split(string line, out string key, out string value)
        {
            key = value = null;
            var t = line.Trim();
            if (t.Length == 0 || t[0] == '#') return false;
            int eq = t.IndexOf('=');
            if (eq <= 0) return false;
            key = t.Substring(0, eq).Trim();
            value = t.Substring(eq + 1).Trim();
            return true;
        }

        int Find(string key)
        {
            for (int i = 0; i < _lines.Count; i++)
            {
                string k, v;
                if (Split(_lines[i], out k, out v) && string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        public string Get(string key, string fallback)
        {
            int i = Find(key);
            if (i < 0) return fallback;
            string k, v;
            Split(_lines[i], out k, out v);
            return v;
        }

        public int GetInt(string key, int fallback)
        {
            int v;
            return int.TryParse(Get(key, ""), out v) ? v : fallback;
        }

        public void Set(string key, string value)
        {
            int i = Find(key);
            if (i >= 0) _lines[i] = key + "=" + value;
            else _lines.Add(key + "=" + value);
        }

        public void Remove(string key)
        {
            int i = Find(key);
            if (i >= 0) _lines.RemoveAt(i);
        }

        /// <summary>Visi (atslēga, vērtība) pāri, kuru atslēga sākas ar prefix; atslēga bez prefiksa.</summary>
        public List<KeyValuePair<string, string>> WithPrefix(string prefix)
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (var line in _lines)
            {
                string k, v;
                if (Split(line, out k, out v) && k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && k.Length > prefix.Length)
                    list.Add(new KeyValuePair<string, string>(k.Substring(prefix.Length), v));
            }
            return list;
        }

        public List<string> PresetNames()
        {
            var names = new List<string>();
            foreach (var kv in WithPrefix("preset.")) names.Add(kv.Key);
            return names;
        }

        /// <summary>"10:80,12:70" -> [(0x10,80),(0x12,70)]. Bloķētie kodi tiek izmesti.</summary>
        public static List<KeyValuePair<byte, uint>> ParsePreset(string value)
        {
            var list = new List<KeyValuePair<byte, uint>>();
            foreach (var part in (value ?? "").Split(','))
            {
                var p = part.Split(':');
                if (p.Length != 2) continue;
                byte code; uint v;
                if (TryParseCode(p[0], out code) && uint.TryParse(p[1].Trim(), out v) && !Ddc.IsBlocked(code))
                    list.Add(new KeyValuePair<byte, uint>(code, v));
            }
            return list;
        }

        /// <summary>
        /// Ievades LG komandai 0xF4 (caur USB). Ja ini failā nav nevienas input.* rindas,
        /// tiek lietotas noklusētās.
        /// </summary>
        public List<KeyValuePair<string, uint>> Inputs()
        {
            var list = new List<KeyValuePair<string, uint>>();
            foreach (var kv in WithPrefix("input."))
            {
                uint v;
                var s = kv.Value.Trim().ToLowerInvariant();
                if (s.StartsWith("0x")) s = s.Substring(2);
                if (uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out v) && v <= 0xFFFF)
                    list.Add(new KeyValuePair<string, uint>(kv.Key, v));
            }
            if (list.Count == 0)
            {
                list.Add(new KeyValuePair<string, uint>("DisplayPort", 0xD0));
                list.Add(new KeyValuePair<string, uint>("HDMI 1", 0x90));
                list.Add(new KeyValuePair<string, uint>("HDMI 2", 0x91));
            }
            return list;
        }

        public List<byte> PresetCodes()
        {
            var list = new List<byte>();
            foreach (var part in Get("presetCodes", "10,12").Split(','))
            {
                byte c;
                if (TryParseCode(part, out c) && !Ddc.IsBlocked(c) && !list.Contains(c)) list.Add(c);
            }
            return list;
        }

        /// <summary>VCP kods vienmēr hex: "10", "0x10", "10h".</summary>
        public static bool TryParseCode(string s, out byte code)
        {
            s = (s ?? "").Trim().ToLowerInvariant();
            if (s.StartsWith("0x")) s = s.Substring(2);
            if (s.EndsWith("h")) s = s.Substring(0, s.Length - 1);
            return byte.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out code);
        }
    }
}
