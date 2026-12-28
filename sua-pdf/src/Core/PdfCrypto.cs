using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SuaPdf.Core
{
    /// <summary>
    /// Standard security handler (RC4 and AES, revisions 2 to 6). Files keep their original
    /// encryption when saved; permissions that forbid editing are honoured unless the owner
    /// password was given.
    /// </summary>
    public sealed class PdfCrypto
    {
        private enum Method
        {
            None,
            Rc4,
            AesV2,
            AesV3
        }

        private static readonly byte[] Pad =
        {
            0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
            0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A
        };

        private readonly byte[] key;
        private readonly Method strMethod, stmMethod;
        private readonly int permissions;

        public readonly bool EncryptMetadata;
        public readonly bool IsOwner;

        /// <summary>Permission bit 4: "modify the contents of the document".</summary>
        public bool CanModify { get { return IsOwner || (permissions & 8) != 0; } }

        public PdfCrypto(PdfDocument doc, PdfDict enc, byte[] id0, string password)
        {
            if (doc.GetName(enc, "Filter") != "Standard") throw new PdfException("Kiểu bảo mật của tài liệu này không được hỗ trợ.");
            int v = doc.GetInt(enc, "V", 0), r = doc.GetInt(enc, "R", 2);
            int bits = doc.GetInt(enc, "Length", 40);
            byte[] o = doc.GetBytes(enc, "O"), u = doc.GetBytes(enc, "U");
            permissions = unchecked((int)(long)doc.GetNum(enc, "P", -1));
            PdfBool em = doc.Get(enc, "EncryptMetadata") as PdfBool;
            EncryptMetadata = em == null || em.Value;

            if (v == 1 || v == 2 || v == 3)
            {
                strMethod = stmMethod = Method.Rc4;
                if (v == 1) bits = 40;
            }
            else if (v == 4 || v == 5)
            {
                stmMethod = CryptFilter(doc, enc, doc.GetName(enc, "StmF"), ref bits);
                strMethod = CryptFilter(doc, enc, doc.GetName(enc, "StrF"), ref bits);
                if (v == 4) bits = 128;
            }
            else throw new PdfException("Phiên bản mã hoá không được hỗ trợ: V" + v);

            // Only attachments are protected: page content can be read without any password.
            if (stmMethod == Method.None && strMethod == Method.None)
            {
                key = new byte[0];
                return;
            }
            if (o == null || u == null) throw new PdfException("Thông tin mã hoá của tài liệu bị hỏng.");

            if (r >= 5)
            {
                key = OpenV5(doc, enc, o, u, r, password ?? "", out IsOwner);
                return;
            }

            int n = Math.Max(5, Math.Min(16, bits / 8));
            byte[] pw = PadPassword(password ?? "");

            // Owner password first: it decrypts /O to the padded user password.
            byte[] user = UserFromOwner(pw, o, r, n);
            byte[] k = ComputeKey(user, o, id0, r, n);
            if (CheckUser(k, u, id0, r))
            {
                key = k;
                IsOwner = true;
                return;
            }
            k = ComputeKey(pw, o, id0, r, n);
            if (!CheckUser(k, u, id0, r)) throw new PdfPasswordException(string.IsNullOrEmpty(password) ? "Tài liệu có mật khẩu." : "Mật khẩu không đúng.");
            key = k;
        }

        private static Method CryptFilter(PdfDocument doc, PdfDict enc, string name, ref int bits)
        {
            if (name == null || name == "Identity") return Method.None;
            PdfDict cf = doc.GetDict(enc, "CF");
            PdfDict f = cf == null ? null : doc.GetDict(cf, name);
            string cfm = f == null ? null : doc.GetName(f, "CFM");
            if (cfm == "V2") return Method.Rc4;
            if (cfm == "AESV2") return Method.AesV2;
            if (cfm == "AESV3") return Method.AesV3;
            if (cfm == "None" || cfm == null) return Method.None;
            throw new PdfException("Kiểu mã hoá không được hỗ trợ: " + cfm);
        }

        private static byte[] PadPassword(string s)
        {
            byte[] b = new byte[32];
            int n = Math.Min(32, s.Length);
            for (int i = 0; i < n; i++) b[i] = (byte)s[i];
            Buffer.BlockCopy(Pad, 0, b, n, 32 - n);
            return b;
        }

        private static byte[] Md5(params byte[][] parts)
        {
            using (MD5 md = MD5.Create())
            {
                foreach (byte[] p in parts) md.TransformBlock(p, 0, p.Length, null, 0);
                md.TransformFinalBlock(new byte[0], 0, 0);
                return md.Hash;
            }
        }

        private byte[] ComputeKey(byte[] paddedPw, byte[] o, byte[] id0, int r, int n)
        {
            byte[] p = { (byte)permissions, (byte)(permissions >> 8), (byte)(permissions >> 16), (byte)(permissions >> 24) };
            byte[] h = Md5(paddedPw, Sub(o, 0, 32), p, id0, r >= 4 && !EncryptMetadata ? new byte[] { 255, 255, 255, 255 } : new byte[0]);
            if (r >= 3)
                for (int i = 0; i < 50; i++) h = Md5(Sub(h, 0, n));
            return Sub(h, 0, n);
        }

        private static byte[] UserFromOwner(byte[] ownerPadded, byte[] o, int r, int n)
        {
            byte[] h = Md5(ownerPadded);
            if (r >= 3)
                for (int i = 0; i < 50; i++) h = Md5(h);
            byte[] k = Sub(h, 0, r == 2 ? 5 : n);
            byte[] x = Sub(o, 0, 32);
            if (r == 2) return Rc4(k, x);
            for (int i = 19; i >= 0; i--)
            {
                byte[] kk = new byte[k.Length];
                for (int j = 0; j < kk.Length; j++) kk[j] = (byte)(k[j] ^ i);
                x = Rc4(kk, x);
            }
            return x;
        }

        private static bool CheckUser(byte[] k, byte[] u, byte[] id0, int r)
        {
            if (r == 2) return Same(Rc4(k, Pad), u, 32);
            byte[] x = Rc4(k, Md5(Pad, id0));
            for (int i = 1; i <= 19; i++)
            {
                byte[] kk = new byte[k.Length];
                for (int j = 0; j < kk.Length; j++) kk[j] = (byte)(k[j] ^ i);
                x = Rc4(kk, x);
            }
            return Same(x, u, 16);
        }

        private static byte[] OpenV5(PdfDocument doc, PdfDict enc, byte[] o, byte[] u, int r, string password, out bool owner)
        {
            byte[] oe = doc.GetBytes(enc, "OE"), ue = doc.GetBytes(enc, "UE");
            if (oe == null || ue == null || o.Length < 48 || u.Length < 48) throw new PdfException("Thông tin mã hoá của tài liệu bị hỏng.");
            byte[] pw = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC));
            if (pw.Length > 127) pw = Sub(pw, 0, 127);
            byte[] u48 = Sub(u, 0, 48);

            if (Same(HashV5(pw, Sub(o, 32, 8), u48, r), o, 32))
            {
                owner = true;
                return AesCbc(HashV5(pw, Sub(o, 40, 8), u48, r), new byte[16], oe, 0, 32, false, false);
            }
            owner = false;
            if (Same(HashV5(pw, Sub(u, 32, 8), new byte[0], r), u, 32))
                return AesCbc(HashV5(pw, Sub(u, 40, 8), new byte[0], r), new byte[16], ue, 0, 32, false, false);
            throw new PdfPasswordException(password.Length == 0 ? "Tài liệu có mật khẩu." : "Mật khẩu không đúng.");
        }

        private static byte[] HashV5(byte[] pw, byte[] salt, byte[] udata, int r)
        {
            byte[] k;
            using (SHA256 s = SHA256.Create()) k = s.ComputeHash(Join(pw, salt, udata));
            if (r == 5) return k;
            using (SHA256 s256 = SHA256.Create())
            using (SHA384 s384 = SHA384.Create())
            using (SHA512 s512 = SHA512.Create())
            {
                for (int i = 0; ; i++)
                {
                    byte[] unit = Join(pw, k, udata);
                    byte[] k1 = new byte[unit.Length * 64];
                    for (int j = 0; j < 64; j++) Buffer.BlockCopy(unit, 0, k1, j * unit.Length, unit.Length);
                    byte[] e = AesCbc(Sub(k, 0, 16), Sub(k, 16, 16), k1, 0, k1.Length, true, false);
                    int mod = 0;
                    for (int j = 0; j < 16; j++) mod += e[j];
                    mod %= 3;
                    k = mod == 0 ? s256.ComputeHash(e) : mod == 1 ? s384.ComputeHash(e) : s512.ComputeHash(e);
                    if (i >= 63 && e[e.Length - 1] <= i - 31) break;
                }
            }
            return Sub(k, 0, 32);
        }

        private byte[] ObjectKey(int num, int gen, Method m)
        {
            if (m == Method.AesV3) return key;
            byte[] ext = { (byte)num, (byte)(num >> 8), (byte)(num >> 16), (byte)gen, (byte)(gen >> 8) };
            byte[] h = Md5(key, ext, m == Method.AesV2 ? new byte[] { 0x73, 0x41, 0x6C, 0x54 } : new byte[0]);
            return Sub(h, 0, Math.Min(16, key.Length + 5));
        }

        public byte[] DecryptString(byte[] d, int num, int gen) { return Decrypt(strMethod, d, 0, d.Length, num, gen); }
        public byte[] DecryptStream(byte[] d, int off, int len, int num, int gen) { return Decrypt(stmMethod, d, off, len, num, gen); }
        public byte[] EncryptString(byte[] d, int num, int gen) { return Encrypt(strMethod, d, num, gen); }
        public byte[] EncryptStream(byte[] d, int num, int gen) { return Encrypt(stmMethod, d, num, gen); }

        private byte[] Decrypt(Method m, byte[] d, int off, int len, int num, int gen)
        {
            if (m == Method.None) return Sub(d, off, len);
            byte[] k = ObjectKey(num, gen, m);
            if (m == Method.Rc4) return Rc4(k, Sub(d, off, len));
            if (len < 32) return new byte[0];
            int body = (len - 16) / 16 * 16;
            byte[] p = AesCbc(k, Sub(d, off, 16), d, off + 16, body, false, false);
            int pad = p.Length == 0 ? 0 : p[p.Length - 1];
            return pad >= 1 && pad <= 16 && pad <= p.Length ? Sub(p, 0, p.Length - pad) : p;
        }

        private byte[] Encrypt(Method m, byte[] d, int num, int gen)
        {
            if (m == Method.None) return d;
            byte[] k = ObjectKey(num, gen, m);
            if (m == Method.Rc4) return Rc4(k, d);
            byte[] iv = new byte[16];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(iv);
            return Join(iv, AesCbc(k, iv, d, 0, d.Length, true, true));
        }

        private static byte[] AesCbc(byte[] k, byte[] iv, byte[] d, int off, int len, bool encrypt, bool pad)
        {
            using (Aes aes = Aes.Create())
            {
                aes.Mode = CipherMode.CBC;
                aes.Padding = pad ? PaddingMode.PKCS7 : PaddingMode.None;
                aes.KeySize = k.Length * 8;
                aes.Key = k;
                aes.IV = iv;
                using (ICryptoTransform t = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor()) return t.TransformFinalBlock(d, off, len);
            }
        }

        private static byte[] Rc4(byte[] k, byte[] d)
        {
            byte[] s = new byte[256];
            for (int i = 0; i < 256; i++) s[i] = (byte)i;
            for (int i = 0, j = 0; i < 256; i++)
            {
                j = (j + s[i] + k[i % k.Length]) & 255;
                byte t = s[i];
                s[i] = s[j];
                s[j] = t;
            }
            byte[] o = new byte[d.Length];
            for (int n = 0, i = 0, j = 0; n < d.Length; n++)
            {
                i = (i + 1) & 255;
                j = (j + s[i]) & 255;
                byte t = s[i];
                s[i] = s[j];
                s[j] = t;
                o[n] = (byte)(d[n] ^ s[(s[i] + s[j]) & 255]);
            }
            return o;
        }

        private static byte[] Sub(byte[] b, int off, int len)
        {
            len = Math.Max(0, Math.Min(len, b.Length - off));
            byte[] r = new byte[len];
            Buffer.BlockCopy(b, off, r, 0, len);
            return r;
        }

        private static byte[] Join(params byte[][] parts)
        {
            MemoryStream m = new MemoryStream();
            foreach (byte[] p in parts) m.Write(p, 0, p.Length);
            return m.ToArray();
        }

        private static bool Same(byte[] a, byte[] b, int n)
        {
            if (a.Length < n || b.Length < n) return false;
            for (int i = 0; i < n; i++)
                if (a[i] != b[i]) return false;
            return true;
        }
    }
}
