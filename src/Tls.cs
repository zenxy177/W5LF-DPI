using System;
using System.Text;

namespace W5lf
{
    public enum ParseState { NeedMore, Ok, Invalid }

    /// <summary>Bağlantının ilk TLS mesajı. Yalnızca site adının yeri okunur.</summary>
    public sealed class ClientHello
    {
        public const int MaxSize = 32768;

        public string Host;       // küçük harf, yoksa null
        public byte[] Body;       // kayıt başlıkları çıkarılmış el sıkışma mesajı
        public byte MinorVersion; // kayıt sürümü 3.x
        public int SniOffset;     // adın Body içindeki yeri
        public int SniLength;
        public int Consumed;      // girdide ClientHello'nun kapladığı bayt

        public static ParseState TryParse(byte[] d, int len, out ClientHello hello)
        {
            hello = null;
            byte[] body = new byte[0];
            int pos = 0, need = -1;
            byte minor = 1;
            while (need < 0 || body.Length < need)
            {
                if (len > pos && d[pos] != 0x16) return ParseState.Invalid;
                if (len > pos + 1 && d[pos + 1] != 3) return ParseState.Invalid;
                if (len < pos + 5) return ParseState.NeedMore;
                int size = (d[pos + 3] << 8) | d[pos + 4];
                if (size == 0 || size > 16384) return ParseState.Invalid;
                if (pos == 0) minor = d[pos + 2];
                if (len < pos + 5 + size) return pos + 5 + size > MaxSize ? ParseState.Invalid : ParseState.NeedMore;
                int old = body.Length;
                Array.Resize(ref body, old + size);
                Buffer.BlockCopy(d, pos + 5, body, old, size);
                pos += 5 + size;
                if (body[0] != 1) return ParseState.Invalid;
                if (need < 0 && body.Length >= 4)
                {
                    need = 4 + ((body[1] << 16) | (body[2] << 8) | body[3]);
                    if (need > MaxSize) return ParseState.Invalid;
                }
            }
            if (body.Length != need) return ParseState.Invalid;
            hello = new ClientHello { Body = body, Consumed = pos, MinorVersion = minor };
            return hello.FindSni() ? ParseState.Ok : ParseState.Invalid;
        }

        bool FindSni()
        {
            byte[] b = Body;
            int p = 4 + 2 + 32;
            if (p >= b.Length) return false;
            p += 1 + b[p];
            if (p + 2 > b.Length) return false;
            p += 2 + U16(p);
            if (p >= b.Length) return false;
            p += 1 + b[p];
            if (p == b.Length) return true;
            if (p + 2 > b.Length) return false;
            int end = p + 2 + U16(p);
            p += 2;
            if (end > b.Length) return false;
            while (p + 4 <= end)
            {
                int type = U16(p), size = U16(p + 2);
                p += 4;
                if (p + size > end) return false;
                if (type == 0)
                {
                    if (size < 5 || b[p + 2] != 0) return false;
                    int n = U16(p + 3);
                    if (n == 0 || 5 + n > size) return false;
                    string host = Encoding.ASCII.GetString(b, p + 5, n).ToLowerInvariant();
                    if (!Domains.IsHostName(host)) return false;
                    Host = host;
                    SniOffset = p + 5;
                    SniLength = n;
                    return true;
                }
                p += size;
            }
            return true;
        }

        int U16(int i) { return (Body[i] << 8) | Body[i + 1]; }

        /// <summary>Denetle için basit bir ClientHello üretir.</summary>
        public static byte[] Build(string host)
        {
            var ext = new System.IO.MemoryStream();
            byte[] name = Encoding.ASCII.GetBytes(host);
            Ext(ext, 0, Join(U(name.Length + 3), new byte[] { 0 }, U(name.Length), name));
            Ext(ext, 10, new byte[] { 0, 6, 0, 29, 0, 23, 0, 24 });
            Ext(ext, 11, new byte[] { 1, 0 });
            Ext(ext, 13, new byte[] { 0, 14, 4, 3, 8, 4, 4, 1, 5, 3, 8, 5, 5, 1, 8, 6 });
            Ext(ext, 43, new byte[] { 4, 3, 4, 3, 3 });
            Ext(ext, 45, new byte[] { 1, 1 });
            byte[] rnd = new byte[32 + 32 + 32];
            using (var g = System.Security.Cryptography.RandomNumberGenerator.Create()) g.GetBytes(rnd);
            byte[] key = new byte[32];
            Buffer.BlockCopy(rnd, 64, key, 0, 32);
            Ext(ext, 51, Join(U(36), U(29), U(32), key));
            byte[] ciphers = { 0x13, 1, 0x13, 2, 0x13, 3, 0xC0, 0x2B, 0xC0, 0x2F, 0xC0, 0x2C, 0xC0, 0x30, 0xCC, 0xA9, 0xCC, 0xA8 };
            byte[] r1 = new byte[32], sid = new byte[32];
            Buffer.BlockCopy(rnd, 0, r1, 0, 32);
            Buffer.BlockCopy(rnd, 32, sid, 0, 32);
            byte[] e = ext.ToArray();
            byte[] inner = Join(new byte[] { 3, 3 }, r1, new byte[] { 32 }, sid, U(ciphers.Length), ciphers, new byte[] { 1, 0 }, U(e.Length), e);
            byte[] hs = Join(new byte[] { 1, 0 }, U(inner.Length), inner);
            return Join(new byte[] { 0x16, 3, 1 }, U(hs.Length), hs);
        }

        static void Ext(System.IO.Stream s, int type, byte[] data)
        {
            byte[] x = Join(U(type), U(data.Length), data);
            s.Write(x, 0, x.Length);
        }

        static byte[] U(int v) { return new[] { (byte)(v >> 8), (byte)v }; }

        public static byte[] Join(params byte[][] parts)
        {
            int n = 0;
            foreach (byte[] p in parts) n += p.Length;
            byte[] r = new byte[n];
            n = 0;
            foreach (byte[] p in parts) { Buffer.BlockCopy(p, 0, r, n, p.Length); n += p.Length; }
            return r;
        }
    }
}
