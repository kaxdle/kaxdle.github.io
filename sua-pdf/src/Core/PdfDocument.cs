using System;
using System.Collections.Generic;

namespace SuaPdf.Core
{
    public sealed class PdfPage
    {
        public readonly int Num;
        public readonly int Index;
        private readonly PdfDocument doc;
        private readonly PdfDict inherited;

        internal PdfPage(PdfDocument doc, int num, int index, PdfDict inherited)
        {
            this.doc = doc;
            Num = num;
            Index = index;
            this.inherited = inherited;
        }

        public PdfDict Dict { get { return doc.GetObj(Num) as PdfDict ?? new PdfDict(); } }

        /// <summary>Page attribute, looking at the page tree parents when the page itself has none.</summary>
        public PdfObj Attr(string key)
        {
            PdfDict d = Dict;
            return doc.Resolve(d.Has(key) ? d[key] : inherited[key]);
        }

        public PdfDict Resources { get { return Attr("Resources") as PdfDict ?? new PdfDict(); } }

        public int Rotate
        {
            get
            {
                PdfNum n = Attr("Rotate") as PdfNum;
                int r = n == null ? 0 : (int)Math.Round(n.Value / 90) * 90;
                return ((r % 360) + 360) % 360;
            }
        }

        /// <summary>Visible area in page space, before /Rotate.</summary>
        public RectD Box
        {
            get
            {
                RectD media, crop;
                if (!ToRect(Attr("MediaBox"), out media)) media = new RectD(0, 0, 612, 792);
                if (!ToRect(Attr("CropBox"), out crop)) return media;
                RectD r = crop.Intersect(media);
                return r.IsEmpty || r.Width < 1e-3 || r.Height < 1e-3 ? media : r;
            }
        }

        private bool ToRect(PdfObj o, out RectD r)
        {
            r = new RectD();
            PdfArray a = o as PdfArray;
            if (a == null || a.Count < 4) return false;
            double[] v = new double[4];
            for (int i = 0; i < 4; i++)
            {
                PdfNum n = doc.Resolve(a[i]) as PdfNum;
                if (n == null) return false;
                v[i] = n.Value;
            }
            r = new RectD(v[0], v[1], v[2], v[3]);
            return r.Width > 1e-3 && r.Height > 1e-3;
        }

        /// <summary>Size in points as displayed (after /Rotate).</summary>
        public void DisplaySize(out double w, out double h)
        {
            RectD b = Box;
            bool side = Rotate == 90 || Rotate == 270;
            w = side ? b.Height : b.Width;
            h = side ? b.Width : b.Height;
        }

        /// <summary>Page space to display space: origin top left, y down, one unit per point.</summary>
        public Matrix ToDisplay
        {
            get
            {
                RectD b = Box;
                switch (Rotate)
                {
                    case 90: return new Matrix(0, 1, 1, 0, -b.Y0, -b.X0);
                    case 180: return new Matrix(-1, 0, 0, 1, b.X1, -b.Y0);
                    case 270: return new Matrix(0, -1, -1, 0, b.Y1, b.X1);
                }
                return new Matrix(1, 0, 0, -1, -b.X0, b.Y1);
            }
        }
    }

    /// <summary>Objects replaced by one user action, with the values needed to undo and redo it.</summary>
    public sealed class ChangeSet
    {
        internal readonly Dictionary<int, PdfObj> Before = new Dictionary<int, PdfObj>();
        internal readonly Dictionary<int, PdfObj> After = new Dictionary<int, PdfObj>();
        public bool IsEmpty { get { return After.Count == 0; } }
        public bool Touches(int num) { return After.ContainsKey(num); }
    }

    public sealed class PdfDocument
    {
        private struct XEntry
        {
            public int Type; // 0 free, 1 plain object, 2 inside an object stream
            public int Pos;  // byte offset, or number of the object stream
            public int Sub;  // generation, or index in the object stream
        }

        public readonly byte[] Data;
        public readonly List<PdfPage> Pages = new List<PdfPage>();
        public PdfDict Trailer { get; private set; }
        public PdfCrypto Crypto { get; private set; }
        public bool UsesObjectStreams { get; private set; }
        public bool WasRepaired { get; private set; }
        public string Version { get; private set; }

        private readonly Dictionary<int, XEntry> xref = new Dictionary<int, XEntry>();
        private readonly Dictionary<int, PdfObj> cache = new Dictionary<int, PdfObj>();
        private readonly Dictionary<int, PdfObj> changed = new Dictionary<int, PdfObj>();
        private readonly HashSet<int> loading = new HashSet<int>();
        private readonly Dictionary<int, PdfObj[]> objStreams = new Dictionary<int, PdfObj[]>();
        private readonly Dictionary<int, int[]> objStreamNums = new Dictionary<int, int[]>();
        private readonly string password;
        private int nextNum = 1;
        private int header;
        private int cryptDictNum;
        private ChangeSet tx;
        private Dictionary<int, int> positions;
        private bool opened;

        private PdfDocument(byte[] data, string password)
        {
            Data = data;
            this.password = password;
        }

        public static PdfDocument Load(byte[] data) { return Load(data, null); }

        public static PdfDocument Load(byte[] data, string password)
        {
            PdfDocument d = new PdfDocument(data, password);
            d.Open();
            return d;
        }

        // ---------------------------------------------------------------- structure

        private void Open()
        {
            header = Math.Max(0, IndexOf(Data, "%PDF-", 0, Math.Min(Data.Length, 4096)));
            Version = "1.4";
            if (header + 8 <= Data.Length && Data[header] == '%')
            {
                string v = PdfLexer.Latin1(Data, header + 5, 3);
                if (v.Length == 3 && v[1] == '.' && char.IsDigit(v[0]) && char.IsDigit(v[2])) Version = v;
            }

            bool ok = false;
            try
            {
                ok = ReadXrefChain();
                if (ok)
                {
                    InitCrypto();
                    ok = BuildPages();
                }
            }
            catch (PdfPasswordException)
            {
                throw;
            }
            catch (Exception e)
            {
                if (e is OutOfMemoryException) throw;
                ok = false;
            }
            if (!ok)
            {
                Rebuild();
                opened = true;
                if (!BuildPages()) throw new PdfException("Không tìm thấy trang nào. File không phải PDF hoặc đã hỏng nặng.");
            }

            opened = true;

            PdfName cat = Get(Root, "Version") as PdfName;
            if (cat != null && string.CompareOrdinal(cat.Value, Version) > 0 && cat.Value.Length == 3) Version = cat.Value;
        }

        public PdfDict Root { get { return Resolve(Trailer["Root"]) as PdfDict ?? new PdfDict(); } }

        internal static int IndexOf(byte[] b, string s, int from, int to)
        {
            byte c0 = (byte)s[0];
            for (int i = from; i + s.Length <= to; i++)
            {
                if (b[i] != c0) continue;
                int k = 1;
                while (k < s.Length && b[i + k] == s[k]) k++;
                if (k == s.Length) return i;
            }
            return -1;
        }

        private static int LastIndexOf(byte[] b, string s, int from)
        {
            for (int i = Math.Min(from, b.Length - s.Length); i >= 0; i--)
            {
                int k = 0;
                while (k < s.Length && b[i + k] == s[k]) k++;
                if (k == s.Length) return i;
            }
            return -1;
        }

        private bool ReadXrefChain()
        {
            int sx = LastIndexOf(Data, "startxref", Data.Length);
            if (sx < 0) return false;
            PdfLexer lx = new PdfLexer(Data, sx + 9, Data.Length);
            if (lx.Next() != Tok.Num) return false;
            double pos = lx.Num;
            HashSet<int> seen = new HashSet<int>();
            while (pos >= 0 && pos + header < Data.Length)
            {
                int p = (int)pos + header;
                if (!seen.Add(p)) break;
                PdfDict t = ReadXrefSection(p);
                if (t == null) return false;
                if (Trailer == null) Trailer = t;
                PdfNum prev = t["Prev"] as PdfNum;
                if (prev == null) break;
                pos = prev.Value;
            }
            if (Trailer == null || !(Trailer["Root"] is PdfRef)) return false;
            foreach (int n in xref.Keys)
                if (n >= nextNum) nextNum = n + 1;
            // The catalog may sit in an encrypted object stream, so it is only looked at later.
            return true;
        }

        private PdfDict ReadXrefSection(int pos)
        {
            PdfLexer lx = new PdfLexer(Data, pos, Data.Length);
            lx.Next();
            if (!lx.IsKeyword("xref")) return lx.Type == Tok.Num ? ReadXrefStream(pos) : null;

            List<int> free = new List<int>();
            while (true)
            {
                lx.Next();
                if (lx.IsKeyword("trailer")) break;
                if (lx.Type != Tok.Num) return null;
                int first = (int)lx.Num;
                if (lx.Next() != Tok.Num) return null;
                int count = (int)lx.Num;
                for (int i = 0; i < count; i++)
                {
                    if (lx.Next() != Tok.Num)
                    {
                        if (lx.IsKeyword("trailer"))
                        {
                            lx.Pos = lx.Start;
                            break;
                        }
                        return null;
                    }
                    double off = lx.Num;
                    if (lx.Next() != Tok.Num) return null;
                    int gen = (int)lx.Num;
                    lx.Next();
                    // Some writers number the first section from 1 although it starts with the free list head.
                    if (i == 0 && first == 1 && off == 0 && gen == 65535 && lx.IsKeyword("f")) first = 0;
                    int num = first + i;
                    if (lx.IsKeyword("n"))
                    {
                        if (!xref.ContainsKey(num) && off > 0 && off + header < Data.Length)
                            xref[num] = new XEntry { Type = 1, Pos = (int)off + header, Sub = gen };
                    }
                    else if (lx.IsKeyword("f")) free.Add(num);
                    else return null;
                }
            }
            lx.Next();
            PdfDict t = lx.ParseObject(true) as PdfDict;
            if (t == null) return null;
            PdfNum hybrid = t["XRefStm"] as PdfNum;
            if (hybrid != null && hybrid.Value > 0 && hybrid.Value + header < Data.Length) ReadXrefStream((int)hybrid.Value + header);
            foreach (int n in free)
                if (!xref.ContainsKey(n)) xref[n] = new XEntry();
            return t;
        }

        private PdfDict ReadXrefStream(int pos)
        {
            int num, gen;
            PdfStream s = ParseIndirect(pos, out num, out gen, false) as PdfStream;
            if (s == null) return null;
            PdfArray w = s.Dict["W"] as PdfArray;
            if (w == null || w.Count < 3) return null;
            int[] ws = new int[3];
            for (int i = 0; i < 3; i++) ws[i] = ((PdfNum)w[i]).Int;
            PdfArray index = s.Dict["Index"] as PdfArray ?? PdfArray.Of(0, GetInt(s.Dict, "Size", 0));
            byte[] d = Decode(s);
            int row = ws[0] + ws[1] + ws[2], p = 0;
            if (row <= 0) return null;
            for (int k = 0; k + 1 < index.Count; k += 2)
            {
                int first = ((PdfNum)index[k]).Int, count = ((PdfNum)index[k + 1]).Int;
                for (int i = 0; i < count && p + row <= d.Length; i++, p += row)
                {
                    long type = ws[0] == 0 ? 1 : Field(d, p, ws[0]);
                    long a = Field(d, p + ws[0], ws[1]), b = Field(d, p + ws[0] + ws[1], ws[2]);
                    int n = first + i;
                    if (xref.ContainsKey(n)) continue;
                    if (type == 1 && a + header < Data.Length) xref[n] = new XEntry { Type = 1, Pos = (int)a + header, Sub = (int)b };
                    else if (type == 2)
                    {
                        xref[n] = new XEntry { Type = 2, Pos = (int)a, Sub = (int)b };
                        UsesObjectStreams = true;
                    }
                    else if (type == 0) xref[n] = new XEntry();
                }
            }
            return s.Dict;
        }

        private static long Field(byte[] d, int p, int n)
        {
            long v = 0;
            for (int i = 0; i < n; i++) v = (v << 8) | d[p + i];
            return v;
        }

        /// <summary>
        /// Every "n g obj" in the file as { number, generation, position, end }, in file order.
        /// The keyword "trailer" is reported with number -1.
        /// </summary>
        private IEnumerable<int[]> FindObjects()
        {
            byte[] b = Data;
            for (int i = 3; i + 3 <= b.Length; i++)
            {
                if (b[i] == 't' && i + 7 <= b.Length && b[i + 1] == 'r' && IndexOf(b, "trailer", i, i + 7) == i)
                {
                    yield return new[] { -1, 0, i, i + 7 };
                    continue;
                }
                if (b[i] != 'o' || b[i + 1] != 'b' || b[i + 2] != 'j') continue;
                if (i + 3 < b.Length && PdfLexer.IsRegular(b[i + 3])) continue;
                int p = i - 1;
                while (p >= 0 && PdfLexer.IsWhite(b[p])) p--;
                int ge = p + 1;
                while (p >= 0 && b[p] >= '0' && b[p] <= '9') p--;
                int gs = p + 1;
                if (gs == ge || p < 0 || !PdfLexer.IsWhite(b[p])) continue;
                while (p >= 0 && PdfLexer.IsWhite(b[p])) p--;
                int ne = p + 1;
                while (p >= 0 && b[p] >= '0' && b[p] <= '9' && ne - p < 11) p--;
                int ns = p + 1;
                if (ns == ne) continue;
                long num = 0;
                for (int k = ns; k < ne; k++) num = num * 10 + (b[k] - '0');
                int gen = 0;
                for (int k = gs; k < ge && k < gs + 5; k++) gen = gen * 10 + (b[k] - '0');
                if (num > 0 && num <= 8388607 * 4L) yield return new[] { (int)num, gen, ns, i + 3 };
            }
        }

        /// <summary>Recovers a damaged file by looking for every object in it.</summary>
        private void Rebuild()
        {
            WasRepaired = true;
            xref.Clear();
            cache.Clear();
            objStreams.Clear();
            objStreamNums.Clear();
            loading.Clear();
            Crypto = null;
            Trailer = null;
            List<int> containers = new List<int>();
            PdfDict best = null;
            foreach (int[] o in FindObjects())
            {
                bool trailer = o[0] < 0;
                if (!trailer)
                {
                    xref[o[0]] = new XEntry { Type = 1, Pos = o[2], Sub = o[1] };
                    int stop = IndexOf(Data, "stream", o[3], Math.Min(Data.Length, o[3] + 397));
                    if (stop < 0) continue;
                    if (IndexOf(Data, "/ObjStm", o[3], stop) >= 0) containers.Add(o[0]);
                    else trailer = IndexOf(Data, "/XRef", o[3], stop) >= 0;
                }
                if (!trailer) continue;
                PdfLexer lx = new PdfLexer(Data, o[3], Data.Length);
                try
                {
                    lx.Next();
                    PdfDict t = lx.ParseObject(true) as PdfDict;
                    if (t != null && t["Root"] is PdfRef) best = Merge(best, t);
                }
                catch (PdfException)
                {
                }
            }
            foreach (int n in xref.Keys)
                if (n >= nextNum) nextNum = n + 1;

            Trailer = best ?? new PdfDict();
            InitCrypto();
            foreach (int c in containers)
            {
                int[] nums;
                PdfObj[] objs = LoadObjectStream(c, out nums);
                if (objs == null) continue;
                UsesObjectStreams = true;
                for (int i = 0; i < nums.Length; i++)
                {
                    XEntry e;
                    if (xref.TryGetValue(nums[i], out e) && e.Type == 1 && e.Pos > xref[c].Pos) continue;
                    xref[nums[i]] = new XEntry { Type = 2, Pos = c, Sub = i };
                    if (nums[i] >= nextNum) nextNum = nums[i] + 1;
                }
            }
            if (Root.Has("Pages")) return;
            foreach (int n in new List<int>(xref.Keys))
            {
                PdfDict d = null;
                try
                {
                    d = GetObj(n) as PdfDict;
                }
                catch (PdfException)
                {
                }
                if (d != null && GetName(d, "Type") == "Catalog" && d.Has("Pages"))
                {
                    PdfDict t = Trailer.Clone();
                    t["Root"] = new PdfRef(n, 0);
                    Trailer = t;
                }
            }
        }

        private static PdfDict Merge(PdfDict older, PdfDict newer)
        {
            if (older == null) return newer;
            PdfDict d = older.Clone();
            foreach (KeyValuePair<string, PdfObj> kv in newer.Map) d[kv.Key] = kv.Value;
            return d;
        }

        private void InitCrypto()
        {
            PdfObj e = Trailer["Encrypt"];
            if (e == null || e is PdfNull) return;
            PdfRef r = e as PdfRef;
            if (r != null) cryptDictNum = r.Num;
            PdfDict enc = Resolve(e) as PdfDict;
            if (enc == null) return;
            PdfArray id = Get(Trailer, "ID") as PdfArray;
            PdfStr id0 = id == null ? null : Resolve(id[0]) as PdfStr;
            Crypto = new PdfCrypto(this, enc, id0 == null ? new byte[0] : id0.Bytes, password);
            // Anything parsed before the key was known still holds encrypted strings.
            cache.Clear();
            if (r != null) cache[r.Num] = enc;
        }

        private bool BuildPages()
        {
            Pages.Clear();
            PdfRef root = Root["Pages"] as PdfRef;
            if (root == null) return false;
            Walk(root, new PdfDict(), new HashSet<int>(), 0);
            return Pages.Count > 0;
        }

        private void Walk(PdfRef node, PdfDict inherited, HashSet<int> seen, int depth)
        {
            if (depth > 100 || !seen.Add(node.Num)) return;
            PdfDict d = Resolve(node) as PdfDict;
            if (d == null) return;
            PdfArray kids = Get(d, "Kids") as PdfArray;
            if (kids == null || GetName(d, "Type") == "Page")
            {
                Pages.Add(new PdfPage(this, node.Num, Pages.Count, inherited));
                return;
            }
            PdfDict inh = inherited.Clone();
            foreach (string k in new[] { "Resources", "MediaBox", "CropBox", "Rotate" })
                if (d.Has(k)) inh[k] = d[k];
            foreach (PdfObj k in kids.Items)
            {
                PdfRef r = k as PdfRef;
                if (r != null) Walk(r, inh, seen, depth + 1);
            }
        }

        // ---------------------------------------------------------------- objects

        public PdfObj Resolve(PdfObj o)
        {
            for (int i = 0; i < 32; i++)
            {
                PdfRef r = o as PdfRef;
                if (r == null) return o is PdfNull ? null : o;
                o = GetObj(r.Num);
            }
            return null;
        }

        public PdfObj GetObj(int num)
        {
            PdfObj o;
            if (changed.TryGetValue(num, out o)) return o;
            if (cache.TryGetValue(num, out o)) return o;
            XEntry e;
            if (!xref.TryGetValue(num, out e) || e.Type == 0) return null;
            if (!loading.Add(num)) return null;
            try
            {
                if (e.Type == 2)
                {
                    int[] nums;
                    PdfObj[] objs = LoadObjectStream(e.Pos, out nums);
                    if (objs != null)
                    {
                        if (e.Sub < nums.Length && nums[e.Sub] == num) o = objs[e.Sub];
                        else
                        {
                            int k = Array.IndexOf(nums, num);
                            if (k >= 0) o = objs[k];
                        }
                    }
                }
                else
                {
                    int n, g;
                    o = ParseIndirect(e.Pos, out n, out g, true);
                    if (n != num)
                    {
                        if (!opened) throw new PdfException("Bảng xref trỏ sai đối tượng " + num);
                        int pos = PositionOf(num);
                        o = pos < 0 ? null : ParseIndirect(pos, out n, out g, true);
                    }
                }
            }
            catch (PdfException)
            {
                // While opening, this leads to a repair. Later, one unreadable object must not stop the user from saving.
                if (!opened) throw;
                o = null;
            }
            finally
            {
                loading.Remove(num);
            }
            cache[num] = o;
            return o;
        }

        /// <summary>Where an object really is when the cross-reference table gets it wrong; -1 when nowhere.</summary>
        private int PositionOf(int num)
        {
            if (positions == null)
            {
                positions = new Dictionary<int, int>();
                foreach (int[] o in FindObjects()) positions[o[0]] = o[2];
            }
            int p;
            return positions.TryGetValue(num, out p) ? p : -1;
        }

        private PdfObj[] LoadObjectStream(int num, out int[] nums)
        {
            PdfObj[] objs;
            if (objStreams.TryGetValue(num, out objs))
            {
                nums = objStreamNums[num];
                return objs;
            }
            nums = null;
            XEntry e;
            if (!xref.TryGetValue(num, out e) || e.Type != 1) return null;
            PdfStream s = GetObj(num) as PdfStream;
            if (s == null) return null;
            byte[] d = Decode(s);
            int n = GetInt(s.Dict, "N", 0), first = GetInt(s.Dict, "First", 0);
            PdfLexer lx = new PdfLexer(d);
            List<int> ids = new List<int>(), offs = new List<int>();
            for (int i = 0; i < n; i++)
            {
                if (lx.Next() != Tok.Num) break;
                int id = (int)lx.Num;
                if (lx.Next() != Tok.Num) break;
                ids.Add(id);
                offs.Add((int)lx.Num);
            }
            objs = new PdfObj[ids.Count];
            for (int i = 0; i < objs.Length; i++)
            {
                lx.Pos = Math.Min(d.Length, first + offs[i]);
                lx.Next();
                objs[i] = lx.ParseObject(true);
            }
            nums = ids.ToArray();
            objStreams[num] = objs;
            objStreamNums[num] = nums;
            return objs;
        }

        private PdfObj ParseIndirect(int pos, out int num, out int gen, bool decrypt)
        {
            PdfLexer lx = new PdfLexer(Data, pos, Data.Length);
            num = gen = -1;
            if (lx.Next() != Tok.Num) return null;
            int n = (int)lx.Num;
            if (lx.Next() != Tok.Num) return null;
            int g = (int)lx.Num;
            lx.Next();
            if (!lx.IsKeyword("obj")) return null;
            num = n;
            gen = g;
            lx.Next();
            PdfObj o = lx.ParseObject(true);
            PdfDict d = o as PdfDict;
            bool crypt = decrypt && Crypto != null && n != cryptDictNum;
            if (d != null)
            {
                int save = lx.Pos;
                lx.Next();
                if (lx.IsKeyword("stream"))
                {
                    int s = lx.Pos;
                    if (s < Data.Length && Data[s] == ' ' && s + 1 < Data.Length && (Data[s + 1] == 13 || Data[s + 1] == 10)) s++;
                    if (s < Data.Length && Data[s] == 13) s++;
                    if (s < Data.Length && Data[s] == 10) s++;
                    int len = StreamLength(d, s);
                    if (crypt) d = (PdfDict)DecryptStrings(d, n, g);
                    bool plain = !crypt || GetName(d, "Type") == "XRef" || HasIdentityCrypt(d)
                        || (GetName(d, "Type") == "Metadata" && !Crypto.EncryptMetadata);
                    return new PdfStream(d, Data, s, len, plain ? 0 : n, plain ? 0 : g);
                }
                lx.Pos = save;
            }
            return crypt ? DecryptStrings(o, n, g) : o;
        }

        private bool HasIdentityCrypt(PdfDict d)
        {
            PdfObj f = Get(d, "Filter");
            PdfArray a = f as PdfArray;
            PdfName first = (a != null ? Resolve(a[0]) : f) as PdfName;
            return first != null && first.Value == "Crypt";
        }

        private int StreamLength(PdfDict d, int start)
        {
            PdfNum n = Resolve(d["Length"]) as PdfNum;
            if (n != null && n.Value >= 0 && start + n.Value <= Data.Length)
            {
                int end = start + (int)n.Value, p = end;
                while (p < Data.Length && p < end + 4 && PdfLexer.IsWhite(Data[p])) p++;
                if (IndexOf(Data, "endstream", p, Math.Min(Data.Length, p + 9)) == p) return end - start;
            }
            int e = IndexOf(Data, "endstream", start, Data.Length);
            if (e < 0) e = IndexOf(Data, "endobj", start, Data.Length);
            if (e < 0) return Data.Length - start;
            if (e > start && Data[e - 1] == 10) e--;
            if (e > start && Data[e - 1] == 13) e--;
            return e - start;
        }

        private PdfObj DecryptStrings(PdfObj o, int num, int gen)
        {
            PdfStr s = o as PdfStr;
            if (s != null) return new PdfStr(Crypto.DecryptString(s.Bytes, num, gen), s.Hex);
            PdfArray a = o as PdfArray;
            if (a != null)
            {
                PdfArray r = new PdfArray();
                foreach (PdfObj i in a.Items) r.Items.Add(DecryptStrings(i, num, gen));
                return r;
            }
            PdfDict d = o as PdfDict;
            if (d != null)
            {
                PdfDict r = new PdfDict();
                foreach (KeyValuePair<string, PdfObj> kv in d.Map) r[kv.Key] = DecryptStrings(kv.Value, num, gen);
                return r;
            }
            return o;
        }

        // ---------------------------------------------------------------- typed access

        public PdfObj Get(PdfDict d, string key) { return Resolve(d[key]); }
        public PdfDict GetDict(PdfDict d, string key)
        {
            PdfObj o = Resolve(d[key]);
            PdfStream s = o as PdfStream;
            return s != null ? s.Dict : o as PdfDict;
        }

        public PdfArray GetArray(PdfDict d, string key) { return Resolve(d[key]) as PdfArray; }

        public string GetName(PdfDict d, string key)
        {
            PdfName n = Resolve(d[key]) as PdfName;
            return n == null ? null : n.Value;
        }

        public double GetNum(PdfDict d, string key, double def)
        {
            PdfNum n = Resolve(d[key]) as PdfNum;
            return n == null ? def : n.Value;
        }

        public int GetInt(PdfDict d, string key, int def)
        {
            PdfNum n = Resolve(d[key]) as PdfNum;
            return n == null ? def : n.Int;
        }

        public byte[] GetBytes(PdfDict d, string key)
        {
            PdfStr s = Resolve(d[key]) as PdfStr;
            return s == null ? null : s.Bytes;
        }

        public double[] GetNums(PdfDict d, string key, int count)
        {
            PdfArray a = GetArray(d, key);
            if (a == null || a.Count < count) return null;
            double[] v = new double[count];
            for (int i = 0; i < count; i++)
            {
                PdfNum n = Resolve(a[i]) as PdfNum;
                if (n == null) return null;
                v[i] = n.Value;
            }
            return v;
        }

        /// <summary>Encoded stream bytes, decrypted.</summary>
        public byte[] RawBytes(PdfStream s)
        {
            if (s.CryptNum != 0 && Crypto != null) return Crypto.DecryptStream(s.Buf, s.Off, s.Len, s.CryptNum, s.CryptGen);
            if (s.Off == 0 && s.Len == s.Buf.Length) return s.Buf;
            byte[] r = new byte[s.Len];
            Buffer.BlockCopy(s.Buf, s.Off, r, 0, s.Len);
            return r;
        }

        /// <summary>Fully decoded stream; image codecs are not handled here and raise an error.</summary>
        public byte[] Decode(PdfStream s)
        {
            byte[] d = RawBytes(s);
            PdfObj f = Resolve(s.Dict["Filter"] ?? s.Dict["F"]);
            if (f == null || f is PdfStr || f is PdfDict) return d;
            PdfObj p = Resolve(s.Dict["DecodeParms"] ?? s.Dict["DP"]);
            PdfArray fa = f as PdfArray, pa = p as PdfArray;
            if (fa == null) return Filters.Decode(((PdfName)f).Value, d, p as PdfDict, this);
            for (int i = 0; i < fa.Count; i++)
            {
                PdfName n = Resolve(fa[i]) as PdfName;
                if (n == null) continue;
                PdfDict parm = pa != null ? Resolve(pa[i]) as PdfDict : fa.Count == 1 ? p as PdfDict : null;
                d = Filters.Decode(n.Value, d, parm, this);
            }
            return d;
        }

        // ---------------------------------------------------------------- editing

        public bool IsModified { get { return changed.Count > 0; } }
        internal int ChangeCount { get { return changed.Count; } }
        public int MaxNum { get { return nextNum - 1; } }

        /// <summary>Reserves a number. Numbers are never handed out twice, so undo cannot cause clashes.</summary>
        public int NewNum() { return nextNum++; }

        public PdfRef Add(PdfObj o)
        {
            int n = NewNum();
            Set(n, o);
            return new PdfRef(n, 0);
        }

        public void Set(int num, PdfObj o)
        {
            if (tx != null)
            {
                if (!tx.Before.ContainsKey(num))
                {
                    PdfObj old;
                    tx.Before[num] = changed.TryGetValue(num, out old) ? old : null;
                }
                tx.After[num] = o;
            }
            changed[num] = o;
        }

        public void Begin()
        {
            if (tx != null) throw new InvalidOperationException("Đang có thay đổi dở dang");
            tx = new ChangeSet();
        }

        public ChangeSet Commit()
        {
            ChangeSet r = tx;
            tx = null;
            return r;
        }

        public void Rollback()
        {
            if (tx == null) return;
            ChangeSet r = tx;
            tx = null;
            Undo(r);
        }

        public bool InTransaction { get { return tx != null; } }

        public void Undo(ChangeSet c)
        {
            foreach (KeyValuePair<int, PdfObj> kv in c.Before)
            {
                if (kv.Value == null) changed.Remove(kv.Key);
                else changed[kv.Key] = kv.Value;
            }
        }

        public void Redo(ChangeSet c)
        {
            foreach (KeyValuePair<int, PdfObj> kv in c.After) changed[kv.Key] = kv.Value;
        }

        /// <summary>True when the document carries a digital signature that any edit will invalidate.</summary>
        public bool IsSigned
        {
            get
            {
                PdfDict form = GetDict(Root, "AcroForm");
                if (form == null) return false;
                PdfArray fields = GetArray(form, "Fields");
                return fields != null && HasSignature(fields, 0, new HashSet<PdfObj>());
            }
        }

        private bool HasSignature(PdfArray fields, int depth, HashSet<PdfObj> seen)
        {
            if (depth > 20) return false;
            foreach (PdfObj f in fields.Items)
            {
                PdfDict d = Resolve(f) as PdfDict;
                if (d == null || !seen.Add(d)) continue;
                if (GetName(d, "FT") == "Sig" && Get(d, "V") is PdfDict) return true;
                PdfArray kids = GetArray(d, "Kids");
                if (kids != null && HasSignature(kids, depth + 1, seen)) return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- fonts

        /// <summary>Parsed fonts by font dictionary; a replaced dictionary is a new key.</summary>
        private readonly Dictionary<PdfDict, PdfFont> fonts = new Dictionary<PdfDict, PdfFont>();

        public PdfFont FontFor(PdfDict d)
        {
            PdfFont f;
            if (!fonts.TryGetValue(d, out f)) fonts[d] = f = new PdfFont(this, d);
            return f;
        }

        /// <summary>Stands in when content names a font that the file does not define.</summary>
        public readonly PdfDict FallbackFontDict = new PdfDict().With("Type", new PdfName("Font")).With("Subtype", new PdfName("Type1"))
            .With("BaseFont", new PdfName("Helvetica")).With("Encoding", new PdfName("WinAnsiEncoding"));

        /// <summary>Permission flags allow changing page content.</summary>
        public bool CanModify { get { return Crypto == null || Crypto.CanModify; } }
    }
}
