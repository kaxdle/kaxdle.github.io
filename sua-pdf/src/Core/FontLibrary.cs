using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SuaPdf.Core
{
    /// <summary>One face of a font installed on this computer.</summary>
    public sealed class FontFace
    {
        public string Path;
        public int Index;
        public string Family, SubFamily, FullName, PostScriptName;
        public bool Bold, Italic, Fixed, Serif;
        public int Weight;
        private TrueTypeFont font, small;
        private Dictionary<char, double> widths;

        /// <summary>The whole font. Null when the file has become unreadable.</summary>
        public TrueTypeFont Font
        {
            get { return font ?? (font = TrueTypeFont.Parse(File.ReadAllBytes(Path), Index)); }
        }

        /// <summary>Character map and widths only, which is much faster to read than everything.</summary>
        private TrueTypeFont Small
        {
            get
            {
                try
                {
                    if (small == null) small = font ?? FontLibrary.ReadTables(Path, Index, "cmap", "head", "hhea", "hmtx", "maxp");
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
                return small;
            }
        }

        /// <summary>True when the font can show every character.</summary>
        public bool Has(string text)
        {
            if (Small == null) return false;
            bool legacy = LegacyVietnamese.For(PostScriptName ?? Family) != null;
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsWhiteSpace(text[i])) continue;
                if (legacy && text[i] > 126) return false;
                int cp = char.IsSurrogatePair(text, i) ? char.ConvertToUtf32(text, i++) : text[i];
                if (small.GidFromUnicode(cp) == 0) return false;
            }
            return true;
        }

        /// <summary>Width of a character in em; NaN when the font does not have it.</summary>
        public double WidthOf(char c)
        {
            double w;
            if (widths == null) widths = new Dictionary<char, double>();
            if (widths.TryGetValue(c, out w)) return w;
            int g = Small == null ? 0 : small.GidFromUnicode(c);
            widths[c] = w = g == 0 ? double.NaN : small.Advance(g) / 1000;
            return w;
        }

        public override string ToString() { return FullName ?? Family; }
    }

    /// <summary>
    /// Installed TrueType fonts, found by reading the font folders. Used when the font inside the PDF
    /// has no glyph for a character the user typed. The folders are read in the background, which can take
    /// seconds while a virus scanner looks at every file; only who asks for a font before that has to wait.
    /// </summary>
    public sealed class FontLibrary
    {
        /// <summary>Open replacements and classic PDF names that look the same as a common Windows font.</summary>
        private static readonly string[][] Aliases =
        {
            new[] { "arial", "helvetica", "liberationsans", "nimbussansl", "nimbussans", "arimo", "helveticaneue" },
            new[] { "timesnewroman", "times", "liberationserif", "nimbusromno9l", "nimbusroman", "tinos", "timesroman" },
            new[] { "couriernew", "courier", "liberationmono", "nimbusmonol", "nimbusmonops", "cousine" },
            new[] { "calibri", "carlito" },
            new[] { "cambria", "caladea" }
        };

        /// <summary>
        /// Text fonts to choose a stand-in from. Decorative fonts are left out on purpose: one of them
        /// could have similar widths and still look like something else entirely.
        /// </summary>
        private static readonly string[] TextFonts =
        {
            "Arial", "Times New Roman", "Calibri", "Cambria", "Segoe UI", "Tahoma", "Verdana", "Georgia", "Courier New", "Consolas",
            "Arial Narrow", "Candara", "Constantia", "Corbel", "Palatino Linotype", "Microsoft Sans Serif", "Trebuchet MS", "Franklin Gothic Medium",
            "Lucida Sans Unicode", "Lucida Console", "Century Gothic", "Garamond", "Book Antiqua", "Bookman Old Style", "Gill Sans MT",
            "Liberation Sans", "Liberation Serif", "Liberation Mono", "Carlito", "Caladea", "Noto Sans", "Noto Serif", "Open Sans", "Roboto", "Inter",
            "DejaVu Sans", "DejaVu Serif", "DejaVu Sans Mono"
        };

        /// <summary>Frequent characters whose widths together tell typefaces apart.</summary>
        private const string Probe = "aeionrtsuhlcmdgpvyAEHNTCSVLKBMGPDR0125.,-";

        private static readonly string[] SansFallback = { "Arial", "Liberation Sans", "Segoe UI", "Tahoma", "DejaVu Sans" };
        private static readonly string[] SerifFallback = { "Times New Roman", "Liberation Serif", "Cambria", "DejaVu Serif" };
        private static readonly string[] FixedFallback = { "Courier New", "Liberation Mono", "Consolas", "DejaVu Sans Mono" };
        private static readonly string[] SymbolFallback = { "Segoe UI Symbol", "Segoe UI", "Microsoft YaHei", "Yu Gothic", "MS Gothic", "Malgun Gothic", "SimSun", "DejaVu Sans" };

        /// <summary>What the folders contain.</summary>
        private sealed class Found
        {
            public readonly List<FontFace> Faces = new List<FontFace>();
            public readonly Dictionary<string, FontFace> ByName = new Dictionary<string, FontFace>(StringComparer.Ordinal);
            public readonly SortedDictionary<string, List<FontFace>> Families = new SortedDictionary<string, List<FontFace>>(StringComparer.CurrentCultureIgnoreCase);

            public void Add(FontFace f)
            {
                Faces.Add(f);
                List<FontFace> family;
                if (!Families.TryGetValue(f.Family, out family)) Families[f.Family] = family = new List<FontFace>();
                family.Add(f);
                foreach (string name in new[] { f.PostScriptName, f.FullName, f.Family + f.SubFamily })
                {
                    string k = Key(name);
                    if (k.Length > 0 && !ByName.ContainsKey(k)) ByName[k] = f;
                }
            }
        }

        private readonly Task<Found> reading;

        public static string[] DefaultFolders
        {
            get
            {
                if (Path.DirectorySeparatorChar == '/') return new[] { "/usr/share/fonts" };
                return new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.Fonts),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Fonts")
                };
            }
        }

        public FontLibrary(params string[] folders)
        {
            reading = Task.Factory.StartNew(delegate { return Read(folders); }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        /// <summary>Over when all fonts are known.</summary>
        public Task Reading { get { return reading; } }

        public bool IsReady { get { return reading.IsCompleted; } }
        public IEnumerable<string> Families { get { return reading.Result.Families.Keys; } }

        private static Found Read(string[] folders)
        {
            List<string> files = new List<string>();
            foreach (string dir in folders)
            {
                string[] all;
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    all = Directory.GetFiles(dir, "*", Path.DirectorySeparatorChar == '/' ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }
                Array.Sort(all, StringComparer.OrdinalIgnoreCase);
                files.AddRange(Array.FindAll(all, f => f.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase)));
            }

            // Most of the time goes into waiting for the disk and the virus scanner, so several files are opened at once.
            List<FontFace>[] faces = new List<FontFace>[files.Count];
            int next = -1;
            ThreadStart work = delegate
            {
                for (int i; (i = Interlocked.Increment(ref next)) < faces.Length;) faces[i] = ReadFile(files[i]);
            };
            List<Thread> helpers = new List<Thread>();
            for (int i = Math.Min(4, Environment.ProcessorCount); i > 1; i--)
            {
                Thread t = new Thread(work) { IsBackground = true, Name = "Fonts" };
                t.Start();
                helpers.Add(t);
            }
            work();
            foreach (Thread t in helpers) t.Join();

            Found found = new Found();
            foreach (List<FontFace> list in faces) list.ForEach(found.Add);
            return found;
        }

        private static List<FontFace> ReadFile(string path)
        {
            List<FontFace> r = new List<FontFace>();
            try
            {
                using (FileStream s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    byte[] head = ReadAt(s, 0, 12);
                    int count = head == null ? 0 : Math.Min(TrueTypeFont.FaceCount(head), 64);
                    for (int i = 0; i < count; i++)
                    {
                        FontFace f = Describe(path, i, ReadTables(s, i, "name", "OS/2", "head", "post", "maxp"));
                        if (f != null) r.Add(f);
                    }
                }
            }
            catch (Exception)
            {
                // One damaged or locked file must not take all the others with it.
            }
            return r;
        }

        private static byte[] ReadAt(Stream s, long pos, int n)
        {
            if (n <= 0 || pos < 0 || pos + n > s.Length) return null;
            byte[] b = new byte[n];
            s.Position = pos;
            int got = 0;
            while (got < n)
            {
                int r = s.Read(b, got, n - got);
                if (r <= 0) return null;
                got += r;
            }
            return b;
        }

        private static long Be32(byte[] b, int p) { return ((long)b[p] << 24) | ((long)b[p + 1] << 16) | ((long)b[p + 2] << 8) | b[p + 3]; }

        internal static TrueTypeFont ReadTables(string path, int index, params string[] tags)
        {
            using (FileStream s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) return ReadTables(s, index, tags);
        }

        /// <summary>
        /// Reads a few small tables instead of the whole file: they are repacked as a tiny font for the
        /// normal parser. Null when the face has no TrueType outlines.
        /// </summary>
        private static TrueTypeFont ReadTables(Stream s, int index, params string[] tags)
        {
            byte[] head = ReadAt(s, 0, 12), entry = null;
            if (head == null) return null;
            if (TrueTypeFont.FaceCount(head) > 1 && (entry = ReadAt(s, 12 + index * 4, 4)) == null) return null;
            long off = entry == null ? 0 : Be32(entry, 0);
            byte[] dir = ReadAt(s, off, 12);
            if (dir == null) return null;
            int n = (dir[4] << 8) | dir[5];
            byte[] rec = ReadAt(s, off + 12, n * 16);
            if (rec == null) return null;
            List<KeyValuePair<string, byte[]>> t = new List<KeyValuePair<string, byte[]>>();
            bool glyf = false;
            for (int i = 0; i < n; i++)
            {
                string tag = PdfLexer.Latin1(rec, i * 16, 4);
                if (tag == "glyf") glyf = true;
                if (Array.IndexOf(tags, tag) < 0) continue;
                byte[] b = ReadAt(s, Be32(rec, i * 16 + 8), (int)Math.Min(Be32(rec, i * 16 + 12), tag == "post" ? 32 : 1 << 22));
                if (b != null) t.Add(new KeyValuePair<string, byte[]>(tag, b));
            }
            return glyf ? TrueTypeFont.Parse(TrueTypeFont.Pack(t), 0) : null;
        }

        private static FontFace Describe(string path, int index, TrueTypeFont f)
        {
            // Fonts whose licence forbids embedding or subsetting must not end up in the document.
            if (f == null || string.IsNullOrEmpty(f.Family) || (f.EmbeddingFlags & 0x000F) == 2 || (f.EmbeddingFlags & 0x0300) != 0) return null;

            return new FontFace
            {
                Path = path,
                Index = index,
                Family = f.Family,
                SubFamily = f.SubFamily,
                FullName = f.FullName,
                PostScriptName = f.PostScriptName,
                Bold = f.IsBold,
                Italic = f.IsItalic,
                Weight = f.Weight,
                Fixed = f.IsFixedPitch,
                Serif = f.Serif ?? PdfFont.HasSerifName(f.Family) ?? false
            };
        }

        /// <summary>Folds the many spellings of a font name: "TimesNewRomanPS-BoldMT", "Times New Roman,Bold" ...</summary>
        internal static string Key(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char c in name)
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            string k = sb.ToString();
            if (k.EndsWith("identityh", StringComparison.Ordinal)) k = k.Substring(0, k.Length - 9);
            if (k.EndsWith("mt", StringComparison.Ordinal) && k.Length > 4) k = k.Substring(0, k.Length - 2);
            k = k.Replace("newromanps", "newroman").Replace("couriernewps", "couriernew");
            if (k.EndsWith("regular", StringComparison.Ordinal) && k.Length > 9) k = k.Substring(0, k.Length - 7);
            return k;
        }

        /// <summary>Name of the typeface without its style.</summary>
        internal static string BaseKey(string name)
        {
            string k = Key(name);
            foreach (string w in new[] { "bolditalic", "boldoblique", "semibold", "demibold", "bold", "italic", "oblique", "regular", "roman", "mediital", "reguital", "medi", "regu" })
                if (k.EndsWith(w, StringComparison.Ordinal) && k.Length > w.Length + 2 && k != "timesnewroman") k = k.Substring(0, k.Length - w.Length);
            return k;
        }

        public FontFace Find(string family, bool bold, bool italic)
        {
            List<FontFace> list;
            if (family == null || !reading.Result.Families.TryGetValue(family, out list)) return null;
            FontFace best = null;
            int bestScore = int.MaxValue;
            foreach (FontFace f in list)
            {
                int score = (f.Italic == italic ? 0 : 1000) + Math.Abs(f.Weight - (bold ? 700 : 400));
                if (score >= bestScore) continue;
                best = f;
                bestScore = score;
            }
            return best;
        }

        /// <summary>
        /// The installed font that is, or is drawn to match, the font used in the document; null when
        /// there is none. Programs rename fonts ("CIDFont+F1"), so the letter widths count as well.
        /// </summary>
        public FontFace FindSame(PdfFont font)
        {
            int n;
            FontFace f = FindNamed(font);
            if (f != null) return f;
            if (font.Fixed) return null;
            foreach (FontFace c in Candidates(font))
                if (c.Bold == font.Bold && c.Italic == font.Italic && Difference(font, c, out n) < 0.003 && n >= 10) return c;
            return null;
        }

        /// <summary>False for a font that only looks the same, like Arial instead of Helvetica.</summary>
        public static bool IsCalled(FontFace f, PdfFont font)
        {
            return BaseKey(f.Family) == BaseKey(font.Name) || Key(f.PostScriptName) == Key(font.Name) || Key(f.FullName) == Key(font.Name);
        }

        private FontFace FindNamed(PdfFont font)
        {
            FontFace f;
            if (reading.Result.ByName.TryGetValue(Key(font.Name), out f)) return f;
            string b = BaseKey(font.Name);
            foreach (string[] group in Aliases)
            {
                if (Array.IndexOf(group, b) < 0) continue;
                foreach (string name in group)
                    foreach (string family in Families)
                        if (Key(family) == name)
                        {
                            f = Find(family, font.Bold, font.Italic);
                            if (f != null && f.Italic == font.Italic && f.Bold == font.Bold) return f;
                        }
            }
            return null;
        }

        private IEnumerable<FontFace> Candidates(PdfFont font)
        {
            // Another weight of the same family beats everything else.
            string b = BaseKey(font.Name);
            foreach (string family in Families)
                if (b.Length > 3 && Key(family) == b) yield return Find(family, font.Bold, font.Italic);
            foreach (string family in TextFonts)
            {
                FontFace f = Find(family, font.Bold, font.Italic);
                if (f != null) yield return f;
            }
        }

        /// <summary>Average difference in letter width, in em. <paramref name="compared"/> tells how many letters both fonts have.</summary>
        private static double Difference(PdfFont font, FontFace f, out int compared)
        {
            double sum = 0;
            compared = 0;
            foreach (char c in Probe)
            {
                double a = font.WidthOf(c), b = double.IsNaN(a) ? a : f.WidthOf(c);
                if (double.IsNaN(b)) continue;
                sum += Math.Abs(a - b);
                compared++;
            }
            return compared == 0 ? 0 : sum / compared;
        }

        /// <summary>Best installed font with a similar look that has every character; null when nothing fits.</summary>
        public FontFace FindSimilar(PdfFont font, string text)
        {
            FontFace same = FindSame(font);
            if (same != null && same.Has(text)) return same;
            string b = BaseKey(font.Name);
            FontFace best = null;
            double least = double.MaxValue;
            foreach (FontFace f in Candidates(font))
            {
                if (!f.Has(text)) continue;
                int n;
                double d = Difference(font, f, out n);
                // With few letters to compare, what the file says about the font weighs more.
                if (n < 6) d *= 0.3;
                if (f.Serif != font.Serif) d += 0.08;
                if (f.Fixed != font.Fixed) d += 0.15;
                if (f.Bold != font.Bold) d += 0.05;
                if (f.Italic != font.Italic) d += 0.05;
                if (Key(f.Family) == b) d -= 0.05;
                if (d >= least) continue;
                least = d;
                best = f;
            }
            return best ?? FindGeneric(font.Fixed, font.Serif, font.Bold, font.Italic, text);
        }

        /// <summary>The installed bold, italic or plain counterpart of a font of the document.</summary>
        public FontFace FindVariant(PdfFont font, bool bold, bool italic, string text)
        {
            FontFace same = FindSame(font), near = same == null || !same.Has(text) ? FindSimilar(font, text) : same;
            FontFace f = near == null ? null : Find(near.Family, bold, italic);
            return f != null && f.Bold == bold && f.Italic == italic && f.Has(text) ? f : FindGeneric(font.Fixed, font.Serif, bold, italic, text);
        }

        public FontFace FindGeneric(bool fixedPitch, bool serif, bool bold, bool italic, string text)
        {
            string[] first = fixedPitch ? FixedFallback : serif ? SerifFallback : SansFallback;
            foreach (string[] list in new[] { first, SansFallback, SymbolFallback })
                foreach (string name in list)
                {
                    FontFace f = Find(name, bold, italic);
                    if (f != null && f.Has(text)) return f;
                }
            foreach (FontFace f in reading.Result.Faces)
                if (f.Bold == bold && f.Italic == italic && f.Has(text)) return f;
            foreach (FontFace f in reading.Result.Faces)
                if (f.Has(text)) return f;
            return null;
        }
    }
}
