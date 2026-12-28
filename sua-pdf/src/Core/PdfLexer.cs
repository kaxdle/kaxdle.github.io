using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SuaPdf.Core
{
    public enum Tok
    {
        Eof,
        Num,
        Str,
        Name,
        Keyword,
        ArrOpen,
        ArrClose,
        DictOpen,
        DictClose
    }

    /// <summary>Tokenizer shared by file structure, content streams and CMaps. Reports exact byte ranges.</summary>
    public sealed class PdfLexer
    {
        // 0 = regular, 1 = white space, 2 = delimiter
        private static readonly byte[] Class = BuildClass();
        private const int MaxDepth = 256;

        public readonly byte[] Buf;
        public readonly int End;
        public int Pos;

        public Tok Type;
        public int Start;
        public double Num;
        public bool IsInt;
        public byte[] Str;
        public bool Hex;
        private string text;
        private int textStart, textEnd;

        public PdfLexer(byte[] buf, int pos, int end)
        {
            Buf = buf;
            Pos = Math.Max(0, pos);
            End = Math.Min(end, buf.Length);
        }

        public PdfLexer(byte[] buf) : this(buf, 0, buf.Length) { }

        private static byte[] BuildClass()
        {
            byte[] c = new byte[256];
            foreach (int w in new[] { 0, 9, 10, 12, 13, 32 }) c[w] = 1;
            foreach (char d in "()<>[]{}/%") c[d] = 2;
            return c;
        }

        public static bool IsWhite(byte b) { return Class[b] == 1; }
        public static bool IsRegular(byte b) { return Class[b] == 0; }

        /// <summary>Start of the keyword that ends at <paramref name="end"/>.</summary>
        public static int KeywordStart(byte[] b, int end)
        {
            int p = end;
            while (p > 0 && IsRegular(b[p - 1])) p--;
            return p;
        }

        /// <summary>Text of the current keyword or decoded name.</summary>
        public string Text
        {
            get
            {
                if (text == null) text = Latin1(Buf, textStart, textEnd - textStart);
                return text;
            }
        }

        /// <summary>Keyword packed as b0 | b1 &lt;&lt; 8 | b2 &lt;&lt; 16, or -1 when longer than three bytes.</summary>
        public int KeywordCode
        {
            get
            {
                int n = textEnd - textStart;
                if (n < 1 || n > 3) return -1;
                int code = Buf[textStart];
                if (n > 1) code |= Buf[textStart + 1] << 8;
                if (n > 2) code |= Buf[textStart + 2] << 16;
                return code;
            }
        }

        public bool IsKeyword(string s)
        {
            if (Type != Tok.Keyword || textEnd - textStart != s.Length) return false;
            for (int i = 0; i < s.Length; i++)
                if (Buf[textStart + i] != s[i]) return false;
            return true;
        }

        public static string Latin1(byte[] b, int off, int len)
        {
            char[] c = new char[len];
            for (int i = 0; i < len; i++) c[i] = (char)b[off + i];
            return new string(c);
        }

        public static byte[] Latin1(string s)
        {
            byte[] b = new byte[s.Length];
            for (int i = 0; i < b.Length; i++) b[i] = (byte)s[i];
            return b;
        }

        public void SkipWhite()
        {
            while (Pos < End)
            {
                byte b = Buf[Pos];
                if (Class[b] == 1) Pos++;
                else if (b == '%')
                {
                    while (Pos < End && Buf[Pos] != 10 && Buf[Pos] != 13) Pos++;
                }
                else break;
            }
        }

        public Tok Next()
        {
            SkipWhite();
            Start = Pos;
            text = null;
            if (Pos >= End) return Type = Tok.Eof;
            byte b = Buf[Pos];
            switch (b)
            {
                case (byte)'/':
                    ReadName();
                    return Type = Tok.Name;
                case (byte)'(':
                    ReadLiteral();
                    return Type = Tok.Str;
                case (byte)'<':
                    if (Pos + 1 < End && Buf[Pos + 1] == '<')
                    {
                        Pos += 2;
                        return Type = Tok.DictOpen;
                    }
                    ReadHex();
                    return Type = Tok.Str;
                case (byte)'>':
                    Pos += Pos + 1 < End && Buf[Pos + 1] == '>' ? 2 : 1;
                    return Type = Tok.DictClose;
                case (byte)'[':
                    Pos++;
                    return Type = Tok.ArrOpen;
                case (byte)']':
                    Pos++;
                    return Type = Tok.ArrClose;
                case (byte)'{':
                case (byte)'}':
                case (byte)')':
                    textStart = Pos++;
                    textEnd = Pos;
                    return Type = Tok.Keyword;
            }
            if ((b >= '0' && b <= '9') || b == '+' || b == '-' || b == '.')
            {
                if (ReadNumber()) return Type = Tok.Num;
            }
            textStart = Pos;
            while (Pos < End && Class[Buf[Pos]] == 0) Pos++;
            textEnd = Pos;
            return Type = Tok.Keyword;
        }

        private bool ReadNumber()
        {
            int p = Pos;
            bool neg = false, dot = false, any = false;
            while (p < End && (Buf[p] == '+' || Buf[p] == '-'))
            {
                if (Buf[p] == '-') neg = true;
                p++;
            }
            double v = 0, scale = 1;
            for (; p < End; p++)
            {
                byte b = Buf[p];
                if (b >= '0' && b <= '9')
                {
                    any = true;
                    v = v * 10 + (b - '0');
                    if (dot) scale *= 10;
                }
                else if (b == '.' && !dot) dot = true;
                else if (b == '-' && any)
                {
                    // Some generators emit "0.00-35"; every viewer ignores the tail.
                    while (p < End && Class[Buf[p]] == 0) p++;
                    break;
                }
                else break;
            }
            if (!any && !dot) return false;
            if (p < End && Class[Buf[p]] == 0)
            {
                // A digit run glued to letters ("1.0w", "0G") still counts as number + keyword,
                // except for things that are really keywords.
                if (!any) return false;
            }
            Num = (neg ? -v : v) / scale;
            IsInt = !dot;
            Pos = p;
            return true;
        }

        private void ReadName()
        {
            int p = Pos + 1, s = p;
            bool esc = false;
            while (p < End && Class[Buf[p]] == 0)
            {
                if (Buf[p] == '#') esc = true;
                p++;
            }
            Pos = p;
            textStart = s;
            textEnd = p;
            if (!esc) return;
            StringBuilder sb = new StringBuilder();
            for (int i = s; i < p; i++)
            {
                int h, l;
                if (Buf[i] == '#' && i + 2 < p && (h = HexVal(Buf[i + 1])) >= 0 && (l = HexVal(Buf[i + 2])) >= 0)
                {
                    sb.Append((char)(h * 16 + l));
                    i += 2;
                }
                else sb.Append((char)Buf[i]);
            }
            text = sb.ToString();
        }

        public static int HexVal(byte b)
        {
            if (b >= '0' && b <= '9') return b - '0';
            if (b >= 'a' && b <= 'f') return b - 'a' + 10;
            if (b >= 'A' && b <= 'F') return b - 'A' + 10;
            return -1;
        }

        private void ReadHex()
        {
            int p = Pos + 1;
            List<byte> o = new List<byte>();
            int hi = -1;
            while (p < End && Buf[p] != '>')
            {
                int v = HexVal(Buf[p++]);
                if (v < 0) continue;
                if (hi < 0) hi = v;
                else
                {
                    o.Add((byte)(hi * 16 + v));
                    hi = -1;
                }
            }
            if (hi >= 0) o.Add((byte)(hi * 16));
            Pos = Math.Min(End, p + 1);
            Str = o.ToArray();
            Hex = true;
        }

        private void ReadLiteral()
        {
            int p = Pos + 1, depth = 1, s = p;
            // Fast path: no escapes, no nesting, no line ends.
            while (p < End && Buf[p] != ')' && Buf[p] != '(' && Buf[p] != '\\' && Buf[p] != 13) p++;
            Hex = false;
            if (p < End && Buf[p] == ')')
            {
                Str = new byte[p - s];
                Buffer.BlockCopy(Buf, s, Str, 0, p - s);
                Pos = p + 1;
                return;
            }
            List<byte> o = new List<byte>(Math.Max(16, (p - s) * 2));
            for (int i = s; i < p; i++) o.Add(Buf[i]);
            while (p < End)
            {
                byte b = Buf[p++];
                if (b == '(')
                {
                    depth++;
                    o.Add(b);
                }
                else if (b == ')')
                {
                    if (--depth == 0) break;
                    o.Add(b);
                }
                else if (b == 13)
                {
                    if (p < End && Buf[p] == 10) p++;
                    o.Add(10);
                }
                else if (b == '\\' && p < End)
                {
                    b = Buf[p++];
                    switch (b)
                    {
                        case (byte)'n': o.Add(10); break;
                        case (byte)'r': o.Add(13); break;
                        case (byte)'t': o.Add(9); break;
                        case (byte)'b': o.Add(8); break;
                        case (byte)'f': o.Add(12); break;
                        case 13:
                            if (p < End && Buf[p] == 10) p++;
                            break;
                        case 10: break;
                        default:
                            if (b >= '0' && b <= '7')
                            {
                                int v = b - '0';
                                for (int k = 0; k < 2 && p < End && Buf[p] >= '0' && Buf[p] <= '7'; k++) v = v * 8 + (Buf[p++] - '0');
                                o.Add((byte)v);
                            }
                            else o.Add(b);
                            break;
                    }
                }
                else o.Add(b);
            }
            Pos = p;
            Str = o.ToArray();
        }

        /// <summary>
        /// Parses the object that begins with the current token. Returns null for a stray keyword or
        /// closing bracket (the token stays current so the caller can look at it).
        /// </summary>
        public PdfObj ParseObject(bool allowRefs)
        {
            return ParseObject(allowRefs, 0);
        }

        private PdfObj ParseObject(bool allowRefs, int depth)
        {
            if (depth > MaxDepth) throw new PdfException("Cấu trúc lồng nhau quá sâu");
            switch (Type)
            {
                case Tok.Num:
                    {
                        double v = Num;
                        int s = Start, e = Pos;
                        if (allowRefs && IsInt && v >= 0)
                        {
                            PdfRef r = TryRef((int)Math.Min(v, int.MaxValue));
                            if (r != null) return r;
                        }
                        return new PdfNum(v, allowRefs ? Latin1(Buf, s, e - s) : null);
                    }
                case Tok.Str:
                    return new PdfStr(Str, Hex);
                case Tok.Name:
                    return new PdfName(Text);
                case Tok.ArrOpen:
                    {
                        PdfArray a = new PdfArray();
                        while (true)
                        {
                            Next();
                            if (Type == Tok.ArrClose || Type == Tok.Eof) break;
                            if (Type == Tok.Keyword && (IsKeyword("endobj") || IsKeyword("endstream")))
                            {
                                Pos = Start;
                                break;
                            }
                            PdfObj o = ParseObject(allowRefs, depth + 1);
                            if (o != null) a.Items.Add(o);
                        }
                        Type = Tok.ArrClose;
                        return a;
                    }
                case Tok.DictOpen:
                    {
                        PdfDict d = new PdfDict();
                        while (true)
                        {
                            Next();
                            if (Type == Tok.DictClose || Type == Tok.Eof) break;
                            if (Type == Tok.Keyword && (IsKeyword("endobj") || IsKeyword("stream") || IsKeyword("endstream")))
                            {
                                Pos = Start;
                                break;
                            }
                            if (Type != Tok.Name) continue;
                            string key = Text;
                            Next();
                            if (Type == Tok.DictClose || Type == Tok.Eof) break;
                            PdfObj o = ParseObject(allowRefs, depth + 1);
                            if (o != null && !(o is PdfNull)) d[key] = o;
                        }
                        Type = Tok.DictClose;
                        return d;
                    }
                case Tok.Keyword:
                    if (IsKeyword("true")) return PdfBool.True;
                    if (IsKeyword("false")) return PdfBool.False;
                    if (IsKeyword("null")) return PdfNull.Value;
                    return null;
            }
            return null;
        }

        private PdfRef TryRef(int num)
        {
            int save = Pos, start = Start;
            Next();
            if (Type == Tok.Num && IsInt && Num >= 0 && Num <= 65535)
            {
                int gen = (int)Num;
                Next();
                if (IsKeyword("R")) return new PdfRef(num, gen);
            }
            Pos = save;
            Start = start;
            Type = Tok.Num;
            return null;
        }
    }

    /// <summary>Growable byte buffer with the few PDF spellings the writer and the editor need.</summary>
    public sealed class ByteWriter
    {
        private byte[] buf = new byte[256];
        private int len;

        public int Length { get { return len; } }
        public byte[] Buffer { get { return buf; } }

        private void Need(int n)
        {
            if (len + n <= buf.Length) return;
            int size = Math.Max(len + n, buf.Length < (1 << 28) ? buf.Length * 2 : buf.Length + (1 << 27));
            Array.Resize(ref buf, size);
        }

        public ByteWriter Byte(int b)
        {
            Need(1);
            buf[len++] = (byte)b;
            return this;
        }

        public ByteWriter Raw(string s)
        {
            Need(s.Length);
            for (int i = 0; i < s.Length; i++) buf[len++] = (byte)s[i];
            return this;
        }

        public ByteWriter Bytes(byte[] b, int off, int n)
        {
            Need(n);
            System.Buffer.BlockCopy(b, off, buf, len, n);
            len += n;
            return this;
        }

        public ByteWriter Bytes(byte[] b) { return Bytes(b, 0, b.Length); }
        public ByteWriter Num(double v) { return Raw(NumFormat.Format(v)); }
        public ByteWriter Int(long v) { return Raw(v.ToString(CultureInfo.InvariantCulture)); }

        public ByteWriter Mat(Matrix m)
        {
            return Num(m.A).Byte(' ').Num(m.B).Byte(' ').Num(m.C).Byte(' ').Num(m.D).Byte(' ').Num(m.E).Byte(' ').Num(m.F);
        }

        public ByteWriter Name(string n)
        {
            Byte('/');
            foreach (char c in n)
            {
                byte b = (byte)c;
                if (b > 32 && b < 127 && b != '#' && PdfLexer.IsRegular(b)) Byte(b);
                else Byte('#').Raw(b.ToString("X2", CultureInfo.InvariantCulture));
            }
            return this;
        }

        public ByteWriter Str(byte[] s, bool hex)
        {
            if (!hex)
            {
                int odd = 0;
                foreach (byte b in s)
                    if (b < 32 || b > 126) odd++;
                hex = odd * 3 > s.Length;
            }
            if (hex)
            {
                const string H = "0123456789ABCDEF";
                Need(s.Length * 2 + 2);
                buf[len++] = (byte)'<';
                foreach (byte b in s)
                {
                    buf[len++] = (byte)H[b >> 4];
                    buf[len++] = (byte)H[b & 15];
                }
                buf[len++] = (byte)'>';
                return this;
            }
            Byte('(');
            foreach (byte b in s)
            {
                if (b == '(' || b == ')' || b == '\\') Byte('\\').Byte(b);
                else if (b < 32 || b > 126) Byte('\\').Raw(Convert.ToString(b, 8).PadLeft(3, '0'));
                else Byte(b);
            }
            return Byte(')');
        }

        public void Clear() { len = 0; }

        public byte[] ToArray()
        {
            byte[] r = new byte[len];
            System.Buffer.BlockCopy(buf, 0, r, 0, len);
            return r;
        }
    }
}
