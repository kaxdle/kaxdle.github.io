using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace SuaPdf.Core
{
    /// <summary>Static font tables loaded from the embedded fontdata.txt (see tools/gen_fontdata.py).</summary>
    public static class FontData
    {
        public static readonly Dictionary<string, string> Glyphs = new Dictionary<string, string>(StringComparer.Ordinal);
        public static readonly Dictionary<string, string> Zapf = new Dictionary<string, string>(StringComparer.Ordinal);
        public static readonly Dictionary<string, string[]> Encodings = new Dictionary<string, string[]>(StringComparer.Ordinal);
        public static readonly Dictionary<string, Dictionary<string, int>> Widths = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        public static readonly List<string> CffStandard = new List<string>();
        public static readonly List<string> MacGlyphs = new List<string>();

        static FontData()
        {
            Assembly asm = typeof(FontData).Assembly;
            string res = null;
            foreach (string n in asm.GetManifestResourceNames())
                if (n.EndsWith("fontdata.txt", StringComparison.Ordinal)) res = n;
            if (res == null) throw new InvalidOperationException("Thiếu dữ liệu font trong chương trình");
            using (StreamReader r = new StreamReader(asm.GetManifestResourceStream(res), Encoding.ASCII))
            {
                string line, section = "";
                string[] enc = null;
                Dictionary<string, int> widths = null;
                while ((line = r.ReadLine()) != null)
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    if (line[0] == '[')
                    {
                        section = line.Substring(1, line.Length - 2);
                        if (section.StartsWith("enc ", StringComparison.Ordinal))
                        {
                            Encodings[section.Substring(4)] = enc = new string[256];
                            section = "enc";
                        }
                        else if (section.StartsWith("widths ", StringComparison.Ordinal))
                        {
                            Widths[section.Substring(7)] = widths = new Dictionary<string, int>(StringComparer.Ordinal);
                            section = "widths";
                        }
                        continue;
                    }
                    int sp = line.IndexOf(' ');
                    switch (section)
                    {
                        case "glyphs":
                            Glyphs[line.Substring(0, sp)] = FromHex(line.Substring(sp + 1));
                            break;
                        case "zapf":
                            Zapf[line.Substring(0, sp)] = FromHex(line.Substring(sp + 1));
                            break;
                        case "enc":
                            enc[int.Parse(line.Substring(0, sp), CultureInfo.InvariantCulture)] = line.Substring(sp + 1);
                            break;
                        case "widths":
                            widths[line.Substring(0, sp)] = int.Parse(line.Substring(sp + 1), CultureInfo.InvariantCulture);
                            break;
                        case "cffstd":
                            CffStandard.Add(line);
                            break;
                        case "macglyphs":
                            MacGlyphs.Add(line);
                            break;
                    }
                }
            }
        }

        private static string FromHex(string s)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string h in s.Split(' ')) sb.Append(char.ConvertFromUtf32(int.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
            return sb.ToString();
        }

        /// <summary>Unicode text for a glyph name following the Adobe naming rules; null when unknown.</summary>
        public static string NameToUnicode(string name, bool zapf)
        {
            if (string.IsNullOrEmpty(name) || name == ".notdef") return null;
            string u;
            if (zapf && Zapf.TryGetValue(name, out u)) return u;
            if (Glyphs.TryGetValue(name, out u)) return u;
            int dot = name.IndexOf('.');
            if (dot > 0) return NameToUnicode(name.Substring(0, dot), zapf);
            if (name.IndexOf('_') > 0)
            {
                StringBuilder sb = new StringBuilder();
                foreach (string part in name.Split('_'))
                {
                    string p = NameToUnicode(part, zapf);
                    if (p == null) return null;
                    sb.Append(p);
                }
                return sb.ToString();
            }
            int v;
            if (name.StartsWith("uni", StringComparison.Ordinal) && name.Length >= 7 && (name.Length - 3) % 4 == 0)
            {
                StringBuilder sb = new StringBuilder();
                for (int i = 3; i < name.Length; i += 4)
                {
                    if (!int.TryParse(name.Substring(i, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out v) || (v >= 0xD800 && v <= 0xDFFF)) return null;
                    sb.Append((char)v);
                }
                return sb.ToString();
            }
            if (name[0] == 'u' && name.Length >= 5 && name.Length <= 7
                && int.TryParse(name.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out v)
                && v <= 0x10FFFF && !(v >= 0xD800 && v <= 0xDFFF)) return char.ConvertFromUtf32(v);
            return null;
        }
    }
}
