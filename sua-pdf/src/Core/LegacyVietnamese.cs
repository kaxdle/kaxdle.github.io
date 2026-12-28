using System;
using System.Collections.Generic;
using System.Text;

namespace SuaPdf.Core
{
    /// <summary>
    /// Vietnamese fonts from before Unicode (TCVN3 ".VnTime", VNI "VNI-Times"). Their letters sit at
    /// Latin-1 codes, so such a file says "Sè tiÒn" where the page shows "Số tiền". This translates
    /// both ways, which lets the user read and type ordinary Vietnamese.
    /// </summary>
    internal sealed class LegacyVietnamese
    {
        private const string Tcvn3Pairs =
            "¡Ă¢Â£Ê¤Ô¥Ơ¦Ư§Đ¨ă©âªê«ô¬ơ\u00ADư®đµà¶ả·ã¸á¹ạ»ằ¼ẳ½ẵ¾ắÆặÇầÈẩÉẫÊấËậÌèÎẻÏẽÐéÑẹÒềÓểÔễÕếÖệ×ìØỉÜĩÝíÞịßòáỏâõãóäọåồæổçỗèốéộêờëởìỡíớîợïùñủòũóúôụõừöử÷ữøứùựúỳûỷüỹýýþỵ";

        // VNI letters that are one glyph, then marks drawn as a separate glyph after the letter.
        private const string VniLetters = "ììííæỉóĩòịôơöưñđîỵ";
        private static readonly string[] VniMarks =
        {
            "ù\u0301", "ø\u0300", "û\u0309", "õ\u0303", "ï\u0323", "â\u0302", "á\u0302\u0301", "à\u0302\u0300", "å\u0302\u0309", "ã\u0302\u0303", "ä\u0302\u0323",
            "ê\u0306", "é\u0306\u0301", "è\u0306\u0300", "ú\u0306\u0309", "ü\u0306\u0303", "ë\u0306\u0323"
        };

        private static readonly LegacyVietnamese Tcvn3 = new LegacyVietnamese(false, false), Tcvn3Capitals = new LegacyVietnamese(false, true), Vni = new LegacyVietnamese(true, false);

        private readonly Dictionary<char, string> decode = new Dictionary<char, string>();
        private readonly Dictionary<string, string> encode = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly bool capitals;

        /// <summary>One letter may need two glyphs (base and mark).</summary>
        public readonly bool UsesMarks;

        private LegacyVietnamese(bool vni, bool capitals)
        {
            UsesMarks = vni;
            this.capitals = capitals;
            if (!vni)
            {
                for (int i = 0; i < Tcvn3Pairs.Length; i += 2) decode[Tcvn3Pairs[i]] = Tcvn3Pairs[i + 1].ToString();
                return;
            }
            for (int i = 0; i < VniLetters.Length; i += 2)
            {
                AddVni(VniLetters[i], VniLetters[i + 1].ToString());
                AddVni(char.ToUpperInvariant(VniLetters[i]), VniLetters.Substring(i + 1, 1).ToUpperInvariant());
            }
            foreach (string m in VniMarks)
            {
                string mark = m.Substring(1).Normalize(NormalizationForm.FormC);
                char lower = m[0], upper = char.ToUpperInvariant(lower);
                decode[lower] = decode[upper] = mark;
                encode[mark] = lower.ToString();
            }
        }

        private void AddVni(char raw, string text)
        {
            decode[raw] = text;
            encode[text] = raw.ToString();
        }

        /// <summary>Null for ordinary fonts.</summary>
        public static LegacyVietnamese For(string fontName)
        {
            if (fontName.StartsWith("VNI-", StringComparison.OrdinalIgnoreCase) || fontName.StartsWith("VNI ", StringComparison.OrdinalIgnoreCase)) return Vni;
            if (!fontName.StartsWith(".Vn", StringComparison.OrdinalIgnoreCase)) return null;
            string n = fontName;
            int cut = n.IndexOfAny(new[] { ',', '-', ' ' });
            if (cut > 0) n = n.Substring(0, cut);
            n = n.Replace("Bold", "").Replace("Italic", "");
            return n.EndsWith("H", StringComparison.Ordinal) ? Tcvn3Capitals : Tcvn3;
        }

        public string Decode(string t)
        {
            string r;
            if (t.Length != 1) return t;
            if (!decode.TryGetValue(t[0], out r)) r = t;
            return capitals ? r.ToUpperInvariant() : r;
        }

        /// <summary>The one or two characters a VNI font uses for a letter; null when it has none.</summary>
        public string Encode(string letter)
        {
            string raw;
            if (encode.TryGetValue(letter, out raw)) return raw;
            if (letter.Length == 1 && letter[0] < 127) return letter;
            string d = letter.Normalize(NormalizationForm.FormD);
            // The horn belongs to the letter glyph, everything else to the mark glyph.
            string body = d.Substring(0, 1), marks = "";
            for (int i = 1; i < d.Length; i++)
                if (d[i] == '\u031B') body = (body + d[i]).Normalize(NormalizationForm.FormC);
                else marks += d[i];
            string b = body, m;
            if (body[0] > 126 && !encode.TryGetValue(body, out b)) return null;
            if (marks.Length == 0 || !encode.TryGetValue(marks.Normalize(NormalizationForm.FormC), out m)) return null;
            return b + (char.IsUpper(body[0]) ? m.ToUpperInvariant() : m);
        }
    }
}
