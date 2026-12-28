using System;
using System.Collections.Generic;
using System.Globalization;

namespace SuaPdf.Core
{
    /// <summary>
    /// Base of the PDF object model. Objects that already belong to a document are treated as
    /// immutable: an edit clones the object and stores the clone with <see cref="PdfDocument.Set"/>,
    /// which is what makes undo a matter of putting the previous reference back.
    /// </summary>
    public abstract class PdfObj
    {
    }

    public sealed class PdfNull : PdfObj
    {
        public static readonly PdfNull Value = new PdfNull();
        private PdfNull() { }
    }

    public sealed class PdfBool : PdfObj
    {
        public static readonly PdfBool True = new PdfBool(true);
        public static readonly PdfBool False = new PdfBool(false);
        public readonly bool Value;
        private PdfBool(bool v) { Value = v; }
    }

    public sealed class PdfNum : PdfObj
    {
        public readonly double Value;

        /// <summary>Spelling in the source file, kept so untouched numbers are written back unchanged.</summary>
        public readonly string Raw;

        public PdfNum(double v) { Value = v; }

        public PdfNum(double v, string raw)
        {
            Value = v;
            Raw = raw;
        }

        public int Int
        {
            get
            {
                if (Value >= int.MaxValue) return int.MaxValue;
                if (Value <= int.MinValue) return int.MinValue;
                return (int)Value;
            }
        }
    }

    public sealed class PdfName : PdfObj
    {
        /// <summary>Decoded name without the slash; each char is one byte.</summary>
        public readonly string Value;
        public PdfName(string v) { Value = v; }
    }

    public sealed class PdfStr : PdfObj
    {
        public readonly byte[] Bytes;
        public readonly bool Hex;

        public PdfStr(byte[] b, bool hex)
        {
            Bytes = b;
            Hex = hex;
        }

        /// <summary>Builds a text string (PDFDocEncoding when plain ASCII, UTF-16BE otherwise).</summary>
        public static PdfStr FromText(string s)
        {
            bool ascii = true;
            foreach (char c in s)
                if (c > 126 || (c < 32 && c != '\n' && c != '\r' && c != '\t')) ascii = false;
            if (ascii)
            {
                byte[] b = new byte[s.Length];
                for (int i = 0; i < b.Length; i++) b[i] = (byte)s[i];
                return new PdfStr(b, false);
            }
            byte[] u = new byte[2 + s.Length * 2];
            u[0] = 0xFE;
            u[1] = 0xFF;
            for (int i = 0; i < s.Length; i++)
            {
                u[2 + i * 2] = (byte)(s[i] >> 8);
                u[3 + i * 2] = (byte)s[i];
            }
            return new PdfStr(u, true);
        }
    }

    public sealed class PdfArray : PdfObj
    {
        public readonly List<PdfObj> Items;

        public PdfArray() { Items = new List<PdfObj>(); }
        public PdfArray(IEnumerable<PdfObj> items) { Items = new List<PdfObj>(items); }

        public static PdfArray Of(params double[] v)
        {
            PdfArray a = new PdfArray();
            foreach (double d in v) a.Items.Add(new PdfNum(d));
            return a;
        }

        public int Count { get { return Items.Count; } }
        public PdfObj this[int i] { get { return i >= 0 && i < Items.Count ? Items[i] : null; } }
        public PdfArray Clone() { return new PdfArray(Items); }
    }

    public sealed class PdfDict : PdfObj
    {
        public readonly Dictionary<string, PdfObj> Map;

        public PdfDict() { Map = new Dictionary<string, PdfObj>(StringComparer.Ordinal); }
        private PdfDict(Dictionary<string, PdfObj> m) { Map = new Dictionary<string, PdfObj>(m, StringComparer.Ordinal); }

        public int Count { get { return Map.Count; } }

        /// <summary>Raw value (possibly a reference); null when missing.</summary>
        public PdfObj this[string key]
        {
            get
            {
                PdfObj o;
                return Map.TryGetValue(key, out o) ? o : null;
            }
            set
            {
                if (value == null) Map.Remove(key);
                else Map[key] = value;
            }
        }

        public bool Has(string key) { return Map.ContainsKey(key); }
        public PdfDict Clone() { return new PdfDict(Map); }

        public PdfDict With(string key, PdfObj value)
        {
            this[key] = value;
            return this;
        }
    }

    public sealed class PdfStream : PdfObj
    {
        public readonly PdfDict Dict;

        /// <summary>Encoded bytes live in Buf[Off .. Off+Len), usually pointing into the source file.</summary>
        public readonly byte[] Buf;
        public readonly int Off, Len;

        /// <summary>Object number whose key decrypts the bytes; 0 when they are not encrypted.</summary>
        public readonly int CryptNum, CryptGen;

        /// <summary>Has to stay readable without the password when the file is encrypted.</summary>
        public bool Plain;

        public PdfStream(PdfDict dict, byte[] data)
            : this(dict, data, 0, data.Length, 0, 0)
        {
        }

        public PdfStream(PdfDict dict, byte[] buf, int off, int len, int cryptNum, int cryptGen)
        {
            Dict = dict;
            Buf = buf;
            Off = off;
            Len = len;
            CryptNum = cryptNum;
            CryptGen = cryptGen;
        }
    }

    public sealed class PdfRef : PdfObj
    {
        public readonly int Num, Gen;

        public PdfRef(int num, int gen)
        {
            Num = num;
            Gen = gen;
        }
    }

    public class PdfException : Exception
    {
        public PdfException(string message) : base(message) { }
        public PdfException(string message, Exception inner) : base(message, inner) { }
    }

    /// <summary>The file needs a password, or the supplied one is wrong.</summary>
    public sealed class PdfPasswordException : PdfException
    {
        public PdfPasswordException(string message) : base(message) { }
    }

    public static class NumFormat
    {
        /// <summary>Shortest useful decimal form: about 7 significant digits, never an exponent.</summary>
        public static string Format(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "0";
            double abs = Math.Abs(v);
            if (abs < 1e-12) return "0";
            int digits = 6 - (int)Math.Floor(Math.Log10(abs));
            if (digits < 0) digits = 0;
            if (digits > 14) digits = 14;
            string s = Math.Round(v, digits).ToString("0.##############", CultureInfo.InvariantCulture);
            return s == "-0" ? "0" : s;
        }
    }
}
