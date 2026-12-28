using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SuaPdf.Core
{
    /// <summary>
    /// Writes a complete new file containing only the objects that are still reachable, so text
    /// that was edited away does not linger in the saved PDF. Object numbers are kept, which lets
    /// untouched (and even encrypted) streams be copied byte for byte.
    /// </summary>
    public sealed class PdfWriter
    {
        private struct Entry
        {
            public int Type, Sub;
            public long Pos;
        }

        private const int PerObjectStream = 100;

        private readonly PdfDocument doc;
        private readonly Stream output;
        private readonly ByteWriter w = new ByteWriter();
        private readonly SortedDictionary<int, Entry> entries = new SortedDictionary<int, Entry>();
        private readonly Dictionary<int, PdfObj> replaced = new Dictionary<int, PdfObj>();
        private long written;
        private bool encrypt;

        private PdfWriter(PdfDocument doc, Stream output)
        {
            this.doc = doc;
            this.output = output;
        }

        private void Flush()
        {
            output.Write(w.Buffer, 0, w.Length);
            written += w.Length;
            w.Clear();
        }

        private long Position { get { return written + w.Length; } }

        // ---------------------------------------------------------------- whole document

        public static void Save(PdfDocument doc, Stream output)
        {
            new PdfWriter(doc, output).WriteDocument();
        }

        private PdfObj Obj(int num)
        {
            PdfObj o;
            return replaced.TryGetValue(num, out o) ? o : doc.GetObj(num);
        }

        /// <summary>Notes the time of the change where the file keeps it, as every editor is expected to.</summary>
        private void StampTime(PdfDict trailer)
        {
            DateTime now = DateTime.Now;
            string zone = now.ToString("zzz").Replace(":", "'") + "'";
            PdfDict info = doc.Resolve(trailer["Info"]) as PdfDict;
            if (info != null)
            {
                info = info.Clone().With("ModDate", PdfStr.FromText("D:" + now.ToString("yyyyMMddHHmmss") + zone));
                PdfRef r = trailer["Info"] as PdfRef;
                if (r != null) replaced[r.Num] = info;
                else trailer["Info"] = info;
            }
            PdfRef meta = doc.Root["Metadata"] as PdfRef;
            PdfStream xmp = doc.Resolve(meta) as PdfStream;
            if (xmp == null) return;
            // Latin-1 keeps every byte, whatever the real encoding is.
            Encoding bytes = Encoding.GetEncoding(28591);
            string old = bytes.GetString(doc.Decode(xmp)), stamp = now.ToString("yyyy-MM-ddTHH:mm:sszzz");
            string text = Regex.Replace(old, "(<xmp:(?:ModifyDate|MetadataDate)>)[^<]*(<)", "${1}" + stamp + "$2");
            text = Regex.Replace(text, "(\\bxmp:(?:ModifyDate|MetadataDate)\\s*=\\s*[\"'])[^\"']*", "${1}" + stamp);
            if (text == old) return;
            PdfDict d = xmp.Dict.Clone();
            foreach (string k in new[] { "Filter", "DecodeParms", "Length" }) d[k] = null;
            // A packet that was readable without the password stays so.
            replaced[meta.Num] = new PdfStream(d, bytes.GetBytes(text)) { Plain = xmp.CryptNum == 0 && xmp.Buf == doc.Data };
        }

        private void WriteDocument()
        {
            PdfDict trailer = new PdfDict();
            foreach (string k in new[] { "Root", "Info", "ID", "Encrypt" })
                if (doc.Trailer[k] != null) trailer[k] = doc.Trailer[k];
            if (doc.IsModified) StampTime(trailer);
            encrypt = doc.Crypto != null;
            PdfRef encRef = trailer["Encrypt"] as PdfRef;
            int encNum = encRef == null ? 0 : encRef.Num;

            List<int> live = Reachable(trailer);
            bool objStm = doc.UsesObjectStreams;
            string version = doc.Version;
            if (objStm && string.CompareOrdinal(version, "1.5") < 0) version = "1.5";
            w.Raw("%PDF-" + version + "\n%").Bytes(new byte[] { 0xE2, 0xE3, 0xCF, 0xD3 }).Raw("\n");

            List<int> packed = new List<int>();
            foreach (int num in live)
            {
                PdfObj o = Obj(num);
                if (o == null) continue;
                if (objStm && !(o is PdfStream) && num != encNum)
                {
                    packed.Add(num);
                    continue;
                }
                WriteTop(num, o, num != encNum);
                if (w.Length > 1 << 20) Flush();
            }

            int next = live.Count == 0 ? 1 : live[live.Count - 1] + 1;
            for (int i = 0; i < packed.Count; i += PerObjectStream)
            {
                List<int> group = packed.GetRange(i, Math.Min(PerObjectStream, packed.Count - i));
                int num = next++;
                ByteWriter head = new ByteWriter(), body = new ByteWriter();
                for (int k = 0; k < group.Count; k++)
                {
                    head.Int(group[k]).Byte(' ').Int(body.Length).Byte(' ');
                    // Members of an object stream are protected by the stream's own encryption.
                    WriteObj(body, Obj(group[k]), 0);
                    body.Byte('\n');
                    entries[group[k]] = new Entry { Type = 2, Pos = num, Sub = k };
                }
                PdfDict d = new PdfDict().With("Type", new PdfName("ObjStm")).With("N", new PdfNum(group.Count)).With("First", new PdfNum(head.Length));
                head.Bytes(body.Buffer, 0, body.Length);
                WriteTop(num, new PdfStream(d, head.ToArray()), true);
                Flush();
            }

            if (objStm) WriteXrefStream(trailer, next);
            else WriteXrefTable(trailer, next);
            Flush();
        }

        private List<int> Reachable(PdfDict trailer)
        {
            HashSet<int> seen = new HashSet<int>();
            Stack<PdfObj> todo = new Stack<PdfObj>();
            todo.Push(trailer);
            while (todo.Count > 0)
            {
                PdfObj o = todo.Pop();
                PdfRef r = o as PdfRef;
                if (r != null)
                {
                    if (seen.Contains(r.Num)) continue;
                    PdfObj t = Obj(r.Num);
                    if (t == null) continue;
                    seen.Add(r.Num);
                    todo.Push(t);
                    continue;
                }
                PdfStream s = o as PdfStream;
                PdfDict d = s != null ? s.Dict : o as PdfDict;
                if (d != null)
                {
                    foreach (KeyValuePair<string, PdfObj> kv in d.Map)
                        if (!(s != null && kv.Key == "Length") && IsContainer(kv.Value)) todo.Push(kv.Value);
                    continue;
                }
                PdfArray a = o as PdfArray;
                if (a == null) continue;
                foreach (PdfObj i in a.Items)
                    if (IsContainer(i)) todo.Push(i);
            }
            List<int> list = new List<int>(seen);
            list.Sort();
            return list;
        }

        private static bool IsContainer(PdfObj o) { return o is PdfRef || o is PdfDict || o is PdfArray || o is PdfStream; }

        private void WriteTop(int num, PdfObj o, bool canEncrypt)
        {
            entries[num] = new Entry { Type = 1, Pos = Position };
            w.Int(num).Raw(" 0 obj\n");
            PdfStream s = o as PdfStream;
            if (s == null) WriteObj(w, o, encrypt && canEncrypt ? num : 0);
            else WriteStream(num, s, canEncrypt);
            w.Raw("\nendobj\n");
        }

        private void WriteStream(int num, PdfStream s, bool canEncrypt)
        {
            PdfDict d = s.Dict.Clone();
            byte[] buf = s.Buf;
            int off = s.Off, len = s.Len;
            // The key depends on number and generation, so only a generation 0 stream that keeps
            // its number can be copied while still encrypted.
            bool copy = encrypt && s.CryptNum == num && s.CryptGen == 0;
            bool wasPlain = s.Plain || (s.CryptNum == 0 && s.Buf == doc.Data);
            if (!copy)
            {
                buf = doc.RawBytes(s);
                off = 0;
                len = buf.Length;
                if (!d.Has("Filter") && !d.Has("F") && len > 64 && doc.GetName(d, "Type") != "Metadata")
                {
                    byte[] z = Filters.Deflate(buf);
                    if (z.Length < len)
                    {
                        buf = z;
                        len = z.Length;
                        d["Filter"] = new PdfName("FlateDecode");
                        d["DecodeParms"] = null;
                    }
                }
                // Streams that were stored unencrypted on purpose (identity filter, metadata) stay so.
                if (encrypt && canEncrypt && !wasPlain)
                {
                    buf = doc.Crypto.EncryptStream(buf, num, 0);
                    len = buf.Length;
                }
            }
            d["Length"] = new PdfNum(len);
            WriteObj(w, d, encrypt && canEncrypt ? num : 0);
            w.Raw("\nstream\n");
            if (len > 1 << 20)
            {
                Flush();
                output.Write(buf, off, len);
                written += len;
            }
            else w.Bytes(buf, off, len);
            w.Raw("\nendstream");
        }

        private void WriteObj(ByteWriter t, PdfObj o, int cryptNum)
        {
            PdfNum n = o as PdfNum;
            if (n != null)
            {
                if (n.Raw != null) t.Raw(n.Raw);
                else t.Num(n.Value);
                return;
            }
            PdfRef r = o as PdfRef;
            if (r != null)
            {
                t.Int(r.Num).Raw(" 0 R");
                return;
            }
            PdfName m = o as PdfName;
            if (m != null)
            {
                t.Name(m.Value);
                return;
            }
            PdfStr s = o as PdfStr;
            if (s != null)
            {
                t.Str(cryptNum == 0 ? s.Bytes : doc.Crypto.EncryptString(s.Bytes, cryptNum, 0), s.Hex);
                return;
            }
            PdfArray a = o as PdfArray;
            if (a != null)
            {
                t.Byte('[');
                for (int i = 0; i < a.Count; i++)
                {
                    if (i > 0) t.Byte(' ');
                    WriteObj(t, a[i], cryptNum);
                }
                t.Byte(']');
                return;
            }
            PdfDict d = o as PdfDict;
            if (d != null)
            {
                t.Raw("<<");
                foreach (KeyValuePair<string, PdfObj> kv in d.Map)
                {
                    t.Name(kv.Key).Byte(' ');
                    WriteObj(t, kv.Value, cryptNum);
                }
                t.Raw(">>");
                return;
            }
            PdfBool b = o as PdfBool;
            t.Raw(b != null ? (b.Value ? "true" : "false") : "null");
        }

        private void WriteXrefTable(PdfDict trailer, int size)
        {
            long start = Position;
            w.Raw("xref\n0 1\n0000000000 65535 f \n");
            foreach (List<int> run in Runs())
            {
                w.Int(run[0]).Byte(' ').Int(run.Count).Byte('\n');
                foreach (int n in run) w.Raw(entries[n].Pos.ToString("0000000000")).Raw(" 00000 n \n");
            }
            trailer["Size"] = new PdfNum(size);
            w.Raw("trailer\n");
            WriteObj(w, trailer, 0);
            w.Raw("\nstartxref\n").Int(start).Raw("\n%%EOF\n");
        }

        private void WriteXrefStream(PdfDict trailer, int num)
        {
            long start = Position;
            entries[num] = new Entry { Type = 1, Pos = start };
            int width = start < 1 << 16 ? 2 : start < 1 << 24 ? 3 : start < 1L << 32 ? 4 : 5;
            ByteWriter t = new ByteWriter();
            PdfArray index = PdfArray.Of(0, 1);
            Row(t, 0, 0, 0, width);
            foreach (List<int> run in Runs())
            {
                index.Items.Add(new PdfNum(run[0]));
                index.Items.Add(new PdfNum(run.Count));
                foreach (int n in run) Row(t, entries[n].Type, entries[n].Pos, entries[n].Sub, width);
            }
            trailer["Type"] = new PdfName("XRef");
            trailer["Size"] = new PdfNum(num + 1);
            trailer["W"] = PdfArray.Of(1, width, 1);
            trailer["Index"] = index;
            byte[] z = Filters.Deflate(t.ToArray());
            trailer["Filter"] = new PdfName("FlateDecode");
            trailer["Length"] = new PdfNum(z.Length);
            w.Int(num).Raw(" 0 obj\n");
            WriteObj(w, trailer, 0);
            w.Raw("\nstream\n").Bytes(z).Raw("\nendstream\nendobj\nstartxref\n").Int(start).Raw("\n%%EOF\n");
        }

        private static void Row(ByteWriter t, int type, long pos, int sub, int width)
        {
            t.Byte(type);
            for (int i = width - 1; i >= 0; i--) t.Byte((byte)(pos >> (8 * i)));
            t.Byte(sub);
        }

        private List<List<int>> Runs()
        {
            List<List<int>> runs = new List<List<int>>();
            int prev = -2;
            foreach (int n in entries.Keys)
            {
                if (n != prev + 1) runs.Add(new List<int>());
                runs[runs.Count - 1].Add(n);
                prev = n;
            }
            return runs;
        }

        // ---------------------------------------------------------------- single page for display

        private static readonly HashSet<string> SkipInAnnotation = new HashSet<string>
        {
            "P", "Parent", "Popup", "IRT", "Dest", "A", "AA", "PA", "Kids", "StructParent"
        };

        /// <summary>
        /// Builds a small unencrypted PDF holding just one page, for the renderer. This keeps the
        /// preview fast no matter how large the document is.
        /// </summary>
        public static byte[] BuildPage(PdfDocument doc, PdfPage page) { return BuildPage(doc, page, null, page.Resources); }

        /// <param name="content">Contents to show in place of everything that is on the page; null for the page as it is.</param>
        internal static byte[] BuildPage(PdfDocument doc, PdfPage page, byte[] content, PdfDict resources)
        {
            MemoryStream ms = new MemoryStream();
            new PdfWriter(doc, ms).WritePage(page, content, resources);
            return ms.ToArray();
        }

        /// <summary>Some files share one list of all fonts and pictures between all pages; keeps what this page names.</summary>
        private PdfDict Needed(PdfDict resources, PdfPage page, byte[] content)
        {
            HashSet<string> named = null;
            PdfDict r = resources;
            foreach (string category in new[] { "XObject", "Font" })
            {
                PdfDict all = doc.GetDict(resources, category);
                if (all == null || all.Count <= 12) continue;
                if (named == null)
                {
                    named = new HashSet<string>();
                    PdfLexer lx = new PdfLexer(content ?? PageParser.PageContent(doc, page));
                    while (lx.Next() != Tok.Eof)
                        if (lx.Type == Tok.Name) named.Add(lx.Text);
                    r = resources.Clone();
                }
                PdfDict few = new PdfDict();
                foreach (KeyValuePair<string, PdfObj> kv in all.Map)
                    if (named.Contains(kv.Key)) few[kv.Key] = kv.Value;
                r[category] = few;
            }
            return r;
        }

        private void WritePage(PdfPage page, byte[] content, PdfDict resources)
        {
            PdfDict pageDict = page.Dict;
            PdfDict p = new PdfDict();
            p["Type"] = new PdfName("Page");
            p["Parent"] = new PdfRef(-2, 0);
            foreach (string k in new[] { "MediaBox", "CropBox", "Rotate" })
            {
                PdfObj v = page.Attr(k);
                if (v != null) p[k] = v;
            }
            p["Resources"] = Needed(resources, page, content);
            if (content != null) p["Contents"] = new PdfRef(-4, 0);
            else if (pageDict["Contents"] != null) p["Contents"] = pageDict["Contents"];
            if (pageDict["Group"] != null) p["Group"] = pageDict["Group"];
            PdfArray annots = content != null ? null : doc.GetArray(pageDict, "Annots");
            if (annots != null)
            {
                PdfArray copy = new PdfArray();
                foreach (PdfObj a in annots.Items)
                {
                    PdfDict d = doc.Resolve(a) as PdfDict;
                    if (d == null) continue;
                    PdfDict c = new PdfDict();
                    foreach (KeyValuePair<string, PdfObj> kv in d.Map)
                        if (!SkipInAnnotation.Contains(kv.Key)) c[kv.Key] = kv.Value;
                    copy.Items.Add(c);
                }
                p["Annots"] = copy;
            }

            PdfDict root = new PdfDict().With("Type", new PdfName("Catalog")).With("Pages", new PdfRef(-2, 0));
            // Layer visibility is decided by the catalog.
            if (doc.Root["OCProperties"] != null) root["OCProperties"] = doc.Root["OCProperties"];
            PdfDict pages = new PdfDict().With("Type", new PdfName("Pages")).With("Count", new PdfNum(1)).With("Kids", new PdfArray(new PdfObj[] { new PdfRef(-3, 0) }));

            // Renumber compactly: -1 catalog, -2 page tree, -3 page, the rest in discovery order.
            Dictionary<int, int> map = new Dictionary<int, int>();
            map[-1] = 1;
            map[-2] = 2;
            map[-3] = 3;
            Queue<KeyValuePair<int, PdfObj>> todo = new Queue<KeyValuePair<int, PdfObj>>();
            todo.Enqueue(new KeyValuePair<int, PdfObj>(1, root));
            todo.Enqueue(new KeyValuePair<int, PdfObj>(2, pages));
            todo.Enqueue(new KeyValuePair<int, PdfObj>(3, p));
            if (content != null)
            {
                map[-4] = 4;
                todo.Enqueue(new KeyValuePair<int, PdfObj>(4, new PdfStream(new PdfDict(), content)));
            }
            w.Raw("%PDF-1.7\n");
            while (todo.Count > 0)
            {
                KeyValuePair<int, PdfObj> it = todo.Dequeue();
                PdfObj o = Renumber(it.Value, map, todo, 0);
                entries[it.Key] = new Entry { Type = 1, Pos = Position };
                w.Int(it.Key).Raw(" 0 obj\n");
                PdfStream s = o as PdfStream;
                if (s == null) WriteObj(w, o, 0);
                else
                {
                    byte[] raw = s.CryptNum != 0 ? doc.RawBytes(s) : s.Buf;
                    int off = s.CryptNum != 0 ? 0 : s.Off, len = s.CryptNum != 0 ? raw.Length : s.Len;
                    s.Dict["Length"] = new PdfNum(len);
                    WriteObj(w, s.Dict, 0);
                    w.Raw("\nstream\n");
                    Flush();
                    output.Write(raw, off, len);
                    written += len;
                    w.Raw("\nendstream");
                }
                w.Raw("\nendobj\n");
            }
            WriteXrefTable(new PdfDict().With("Root", new PdfRef(1, 0)), entries.Count + 1);
            Flush();
        }

        private PdfObj Renumber(PdfObj o, Dictionary<int, int> map, Queue<KeyValuePair<int, PdfObj>> todo, int depth)
        {
            if (depth > 200) return PdfNull.Value;
            PdfRef r = o as PdfRef;
            if (r != null)
            {
                int n;
                if (map.TryGetValue(r.Num, out n)) return new PdfRef(n, 0);
                PdfObj t = doc.GetObj(r.Num);
                if (t == null) return PdfNull.Value;
                PdfDict td = t as PdfDict;
                string type = td == null ? null : doc.GetName(td, "Type");
                // Never pull other pages or the structure tree into the preview.
                if (type == "Page" || type == "Pages" || type == "StructElem" || type == "StructTreeRoot") return PdfNull.Value;
                n = map.Count + 1;
                map[r.Num] = n;
                todo.Enqueue(new KeyValuePair<int, PdfObj>(n, t));
                return new PdfRef(n, 0);
            }
            PdfArray a = o as PdfArray;
            if (a != null)
            {
                PdfArray c = new PdfArray();
                foreach (PdfObj i in a.Items) c.Items.Add(Renumber(i, map, todo, depth + 1));
                return c;
            }
            PdfDict d = o as PdfDict;
            if (d != null) return RenumberDict(d, map, todo, depth);
            PdfStream s = o as PdfStream;
            if (s != null) return new PdfStream(RenumberDict(s.Dict, map, todo, depth), s.Buf, s.Off, s.Len, s.CryptNum, s.CryptGen);
            return o;
        }

        private PdfDict RenumberDict(PdfDict d, Dictionary<int, int> map, Queue<KeyValuePair<int, PdfObj>> todo, int depth)
        {
            PdfDict c = new PdfDict();
            foreach (KeyValuePair<string, PdfObj> kv in d.Map) c[kv.Key] = Renumber(kv.Value, map, todo, depth + 1);
            return c;
        }
    }
}
