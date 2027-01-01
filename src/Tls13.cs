using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace W5lf
{
    /// <summary>
    /// Yalnızca güncelleme köprüsünün kullandığı küçük TLS 1.3 istemcisi (RFC 8446).
    /// Windows 10'da sistemin TLS 1.3 desteği yok. Sunucunun sertifikası, adı ve imzası her zaman doğrulanır.
    /// P-256 anahtar değişimi, AES-GCM; oturum devamı ve istemci sertifikası yok.
    /// </summary>
    public sealed class Tls13Stream : Stream
    {
        const int MaxPlain = 16384, MaxHandshake = 262144;

        sealed class Direction : IDisposable
        {
            readonly KeySchedule ks;
            readonly int keySize;
            byte[] secret, iv;
            AesGcm aes;
            ulong seq;

            public Direction(KeySchedule ks, int keySize, byte[] secret) { this.ks = ks; this.keySize = keySize; Set(secret); }

            void Set(byte[] s)
            {
                if (aes != null) aes.Dispose();
                secret = s;
                aes = new AesGcm(ks.Expand(s, "key", new byte[0], keySize));
                iv = ks.Expand(s, "iv", new byte[0], 12);
                seq = 0;
            }

            public void Update() { Set(ks.Expand(secret, "traffic upd", new byte[0], ks.Size)); }

            public byte[] Nonce()
            {
                byte[] n = (byte[])iv.Clone();
                for (int i = 0; i < 8; i++) n[11 - i] ^= (byte)(seq >> (8 * i));
                seq++;
                return n;
            }

            public AesGcm Aes { get { return aes; } }
            public byte[] FinishedKey() { return ks.Expand(secret, "finished", new byte[0], ks.Size); }
            public void Dispose() { aes.Dispose(); }
        }

        readonly Stream inner;
        readonly Action<List<X509Certificate2>, string> verify;
        readonly string host;
        readonly ECDiffieHellmanCng key;
        readonly MemoryStream transcript = new MemoryStream();
        KeySchedule ks;
        int keySize;
        Direction read, write;

        readonly byte[] header = new byte[5];
        byte[] record = new byte[0];
        int recordType;
        byte[] messages = new byte[0];       // tamamlanmamış el sıkışma mesajları
        byte[] plain = new byte[0];
        int plainPos;
        bool ended;

        /// <summary>ClientHello'yu ayrı üretir, çünkü onu bölerek gönderen Dialer'dır.</summary>
        public sealed class Offer
        {
            public byte[] Record;
            public byte[] SessionId;
            internal ECDiffieHellmanCng Key;
            public string Host;

            public Offer(string host)
            {
                Host = host;
                Key = new ECDiffieHellmanCng(256);
                ECPoint q = Key.ExportParameters(false).Q;
                byte[] point = ClientHello.Join(new byte[] { 4 }, q.X, q.Y);
                byte[] random = new byte[32];
                SessionId = new byte[32];
                using (var g = RandomNumberGenerator.Create()) { g.GetBytes(random); g.GetBytes(SessionId); }
                byte[] name = Encoding.ASCII.GetBytes(host);
                byte[] ext = ClientHello.Join(
                    Ext(0, U16(name.Length + 3), new byte[] { 0 }, U16(name.Length), name),
                    Ext(10, U16(2), U16(23)),
                    // ecdsa_p256, ecdsa_p384, rsa_pss 256/384/512; son üçü yalnızca zincirdeki sertifikalar için
                    Ext(13, U16(16), U16(0x0403), U16(0x0503), U16(0x0804), U16(0x0805), U16(0x0806), U16(0x0401), U16(0x0501), U16(0x0601)),
                    Ext(16, U16(9), new byte[] { 8 }, Encoding.ASCII.GetBytes("http/1.1")),
                    Ext(43, new byte[] { 2, 3, 4 }),
                    Ext(51, U16(4 + point.Length), U16(23), U16(point.Length), point));
                byte[] body = ClientHello.Join(new byte[] { 3, 3 }, random, new byte[] { 32 }, SessionId,
                    U16(4), U16(0x1301), U16(0x1302), new byte[] { 1, 0 }, U16(ext.Length), ext);
                byte[] hs = ClientHello.Join(new byte[] { 1, 0 }, U16(body.Length), body);
                Record = ClientHello.Join(new byte[] { 0x16, 3, 1 }, U16(hs.Length), hs);
            }
        }

        static byte[] U16(int v) { return new[] { (byte)(v >> 8), (byte)v }; }
        static byte[] Ext(int type, params byte[][] parts) { byte[] d = ClientHello.Join(parts); return ClientHello.Join(U16(type), U16(d.Length), d); }

        static IOException Bad(string why) { return new IOException("TLS: " + why); }

        /// <param name="checkChain">Yalnızca testler için; verilmezse zincir ve ad doğrulanır.</param>
        public Tls13Stream(Stream inner, Offer offer, Action<List<X509Certificate2>, string> checkChain = null)
        {
            verify = checkChain ?? CheckChain;
            this.inner = inner;
            host = offer.Host;
            key = offer.Key;
            transcript.Write(offer.Record, 5, offer.Record.Length - 5);
            try { Handshake(offer); }
            catch (CryptographicException e) { throw Bad(e.Message); }
        }

        // ---- El sıkışma ----

        byte[] Transcript() { return ks.Digest(transcript.GetBuffer(), (int)transcript.Length); }

        void Handshake(Offer offer)
        {
            byte[] sh = NextMessage();
            if (sh[0] != 2) throw Bad("beklenmeyen mesaj");
            byte[] peer = ParseServerHello(sh, offer);
            if (messages.Length != 0) throw Bad("ServerHello ardında şifresiz veri");
            transcript.Write(sh, 0, sh.Length);

            byte[] zero = new byte[ks.Size], emptyHash = ks.Digest(new byte[0], 0);
            byte[] early = ks.Hmac(zero, zero);
            byte[] salt = ks.Derive(early, "derived", emptyHash);
            byte[] handshake;
            using (ECDiffieHellmanCng other = new ECDiffieHellmanCng())
            {
                byte[] x = new byte[32], y = new byte[32];
                Buffer.BlockCopy(peer, 1, x, 0, 32);
                Buffer.BlockCopy(peer, 33, y, 0, 32);
                other.ImportParameters(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = x, Y = y } });
                // CNG'nin HMAC(tuz, ortak sır) türetmesi HKDF-Extract ile aynıdır; sır hiç dışarı çıkmaz.
                using (var pub = other.PublicKey) handshake = key.DeriveKeyFromHmac(pub, ks.Hash, salt);
            }
            byte[] h = Transcript();
            read = new Direction(ks, keySize, ks.Derive(handshake, "s hs traffic", h));
            write = new Direction(ks, keySize, ks.Derive(handshake, "c hs traffic", h));

            byte[] m = NextMessage();
            if (m[0] != 8) throw Bad("beklenmeyen mesaj");
            transcript.Write(m, 0, m.Length);

            m = NextMessage();
            if (m[0] != 11) throw Bad("sunucu sertifika göndermedi");
            List<X509Certificate2> certs = ParseCertificates(m);
            transcript.Write(m, 0, m.Length);

            byte[] signed = Transcript();
            m = NextMessage();
            if (m[0] != 15) throw Bad("sunucu imza göndermedi");
            verify(certs, host);
            CheckSignature(certs[0], m, signed);
            transcript.Write(m, 0, m.Length);

            byte[] expect = ks.Hmac(read.FinishedKey(), Transcript());
            m = NextMessage();
            if (m[0] != 20 || !Same(expect, m, 4)) throw Bad("el sıkışma doğrulanamadı");
            transcript.Write(m, 0, m.Length);
            if (messages.Length != 0) throw Bad("el sıkışma ardında fazla veri");

            h = Transcript();
            byte[] master = ks.Hmac(ks.Derive(handshake, "derived", emptyHash), zero);
            byte[] fin = ks.Hmac(write.FinishedKey(), h);
            inner.Write(new byte[] { 0x14, 3, 3, 0, 1, 1 }, 0, 6); // ara cihazlar için uyumluluk kaydı
            byte[] finished = ClientHello.Join(new byte[] { 20, 0, 0, (byte)fin.Length }, fin);
            WriteRecord(22, finished, 0, finished.Length);
            read.Dispose();
            write.Dispose();
            read = new Direction(ks, keySize, ks.Derive(master, "s ap traffic", h));
            write = new Direction(ks, keySize, ks.Derive(master, "c ap traffic", h));
        }

        static readonly byte[] RetryRandom =
        {
            0xCF, 0x21, 0xAD, 0x74, 0xE5, 0x9A, 0x61, 0x11, 0xBE, 0x1D, 0x8C, 0x02, 0x1E, 0x65, 0xB8, 0x91,
            0xC2, 0xA2, 0x11, 0x16, 0x7A, 0xBB, 0x8C, 0x5E, 0x07, 0x9E, 0x09, 0xE2, 0xC8, 0xA8, 0x33, 0x9C
        };

        byte[] ParseServerHello(byte[] m, Offer offer)
        {
            var r = new Reader(m, 4, m.Length);
            r.Skip(2);
            if (Same(RetryRandom, r.Bytes(32), 0)) throw Bad("sunucu desteklenmeyen bir anahtar istedi");
            if (!Same(offer.SessionId, r.Bytes(r.U8()), 0)) throw Bad("oturum numarası uyuşmuyor");
            int suite = r.U16();
            if (suite != 0x1301 && suite != 0x1302) throw Bad("desteklenmeyen şifre");
            ks = new KeySchedule(suite == 0x1302);
            keySize = suite == 0x1302 ? 32 : 16;
            if (r.U8() != 0) throw Bad("sıkıştırma desteklenmez");
            Reader e = r.Sub(r.U16());
            bool v13 = false;
            byte[] point = null;
            while (e.Left > 0)
            {
                int type = e.U16();
                Reader d = e.Sub(e.U16());
                if (type == 43) v13 = d.U16() == 0x0304;
                if (type == 51) { if (d.U16() != 23) throw Bad("beklenmeyen anahtar türü"); point = d.Bytes(d.U16()); }
            }
            if (!v13) throw Bad("sunucu TLS 1.3 kullanmıyor");
            if (point == null || point.Length != 65 || point[0] != 4) throw Bad("anahtar geçersiz");
            return point;
        }

        static List<X509Certificate2> ParseCertificates(byte[] m)
        {
            var r = new Reader(m, 4, m.Length);
            if (r.U8() != 0) throw Bad("sertifika mesajı bozuk");
            Reader list = r.Sub(r.U24());
            var certs = new List<X509Certificate2>();
            while (list.Left > 0)
            {
                certs.Add(new X509Certificate2(list.Bytes(list.U24())));
                list.Skip(list.U16());
                if (certs.Count > 10) throw Bad("sertifika zinciri çok uzun");
            }
            if (certs.Count == 0) throw Bad("sertifika yok");
            return certs;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SslPolicy { public int Size, AuthType, Checks; [MarshalAs(UnmanagedType.LPWStr)] public string Server; }
        [StructLayout(LayoutKind.Sequential)]
        struct PolicyPara { public int Size, Flags; public IntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct PolicyStatus { public int Size, Error, ChainIndex, ElementIndex; public IntPtr Extra; }
        [DllImport("crypt32.dll", SetLastError = true)]
        static extern bool CertVerifyCertificateChainPolicy(IntPtr policy, IntPtr chain, ref PolicyPara para, ref PolicyStatus status);

        /// <summary>Zinciri Windows'un güvendiği köklere ve sunucu adına karşı doğrular.</summary>
        public static void CheckChain(List<X509Certificate2> certs, string host)
        {
            using (var chain = new X509Chain())
            {
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
                for (int i = 1; i < certs.Count; i++) chain.ChainPolicy.ExtraStore.Add(certs[i]);
                if (!chain.Build(certs[0])) throw Bad("sunucunun sertifikası güvenilir değil");
                var ssl = new SslPolicy { AuthType = 2, Server = host };
                ssl.Size = Marshal.SizeOf(typeof(SslPolicy));
                IntPtr p = Marshal.AllocHGlobal(ssl.Size);
                try
                {
                    Marshal.StructureToPtr(ssl, p, false);
                    var para = new PolicyPara { Size = Marshal.SizeOf(typeof(PolicyPara)), Extra = p };
                    var status = new PolicyStatus { Size = Marshal.SizeOf(typeof(PolicyStatus)) };
                    bool ran = CertVerifyCertificateChainPolicy((IntPtr)4, chain.ChainContext, ref para, ref status); // 4: SSL
                    Marshal.DestroyStructure(p, typeof(SslPolicy));
                    if (!ran || status.Error != 0) throw Bad("sertifika " + host + " adına ait değil");
                }
                finally { Marshal.FreeHGlobal(p); }
            }
        }

        static void CheckSignature(X509Certificate2 cert, byte[] m, byte[] transcriptHash)
        {
            var r = new Reader(m, 4, m.Length);
            int scheme = r.U16();
            byte[] sig = r.Bytes(r.U16());
            byte[] data = ClientHello.Join(Encoding.ASCII.GetBytes(new string(' ', 64) + "TLS 1.3, server CertificateVerify\0"), transcriptHash);
            bool ok;
            if (scheme == 0x0403 || scheme == 0x0503)
            {
                using (ECDsa k = cert.GetECDsaPublicKey())
                {
                    int size = scheme == 0x0403 ? 32 : 48;
                    if (k == null || k.KeySize != size * 8) throw Bad("imza türü sertifikaya uymuyor");
                    ok = k.VerifyData(data, RawSignature(sig, size), scheme == 0x0403 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA384);
                }
            }
            else if (scheme >= 0x0804 && scheme <= 0x0806)
            {
                using (RSA k = cert.GetRSAPublicKey())
                {
                    if (k == null) throw Bad("imza türü sertifikaya uymuyor");
                    ok = k.VerifyData(data, sig, scheme == 0x0804 ? HashAlgorithmName.SHA256 : scheme == 0x0805 ? HashAlgorithmName.SHA384 : HashAlgorithmName.SHA512, RSASignaturePadding.Pss);
                }
            }
            else throw Bad("desteklenmeyen imza");
            if (!ok) throw Bad("sunucunun imzası geçersiz");
        }

        // DER (SEQUENCE { r, s }) -> sabit uzunlukta r||s
        static byte[] RawSignature(byte[] der, int size)
        {
            var r = new Reader(der, 0, der.Length);
            if (r.U8() != 0x30) throw Bad("imza bozuk");
            int n = r.U8();
            if (n >= 0x80) throw Bad("imza bozuk");
            r = r.Sub(n);
            byte[] raw = new byte[size * 2];
            for (int i = 1; i <= 2; i++)
            {
                if (r.U8() != 2) throw Bad("imza bozuk");
                byte[] v = r.Bytes(r.U8());
                int skip = 0;
                while (skip < v.Length && v[skip] == 0) skip++;
                if (v.Length - skip > size) throw Bad("imza bozuk");
                Buffer.BlockCopy(v, skip, raw, i * size - (v.Length - skip), v.Length - skip);
            }
            return raw;
        }

        static bool Same(byte[] a, byte[] b, int offset)
        {
            if (b.Length - offset != a.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[offset + i];
            return diff == 0;
        }

        sealed class Reader
        {
            readonly byte[] d; int p; readonly int end;
            public Reader(byte[] d, int p, int end) { this.d = d; this.p = p; this.end = end; }
            public int Left { get { return end - p; } }
            public void Skip(int n) { if (n < 0 || n > Left) throw Bad("mesaj eksik"); p += n; }
            public int U8() { Skip(1); return d[p - 1]; }
            public int U16() { return (U8() << 8) | U8(); }
            public int U24() { return (U16() << 8) | U8(); }
            public byte[] Bytes(int n) { Skip(n); byte[] r = new byte[n]; Buffer.BlockCopy(d, p - n, r, 0, n); return r; }
            public Reader Sub(int n) { Skip(n); return new Reader(d, p - n, p); }
        }

        // ---- Kayıtlar ----

        bool Fill(byte[] b, int count, bool eofOk)
        {
            for (int done = 0; done < count;)
            {
                int n = inner.Read(b, done, count - done);
                if (n == 0)
                {
                    if (eofOk && done == 0) return false;
                    throw Bad("bağlantı yarıda kesildi");
                }
                done += n;
            }
            return true;
        }

        /// <summary>Sıradaki kaydı okur ve çözer.</summary>
        void ReadRecord()
        {
            while (true)
            {
                // close_notify gelmeden kapanan bağlantı da hatadır, yoksa kesilmiş dosya tam sanılır.
                Fill(header, 5, false);
                int size = (header[3] << 8) | header[4];
                if (size == 0 || size > MaxPlain + 256) throw Bad("kayıt boyutu geçersiz");
                byte[] d = new byte[size];
                Fill(d, size, false);
                int type = header[0];
                if (type == 20 && write != null && size == 1 && d[0] == 1) continue; // uyumluluk kaydı
                if (read != null)
                {
                    if (type != 23 || size < 17) throw Bad("şifresiz kayıt geldi");
                    if (!read.Aes.Decrypt(read.Nonce(), (byte[])header.Clone(), d, 0, size - 16)) throw Bad("kayıt doğrulanamadı");
                    int end = size - 17;
                    while (end >= 0 && d[end] == 0) end--;
                    if (end < 0) throw Bad("boş kayıt");
                    type = d[end];
                    Array.Resize(ref d, end);
                }
                if (type == 21)
                {
                    if (d.Length == 2 && d[1] == 0 && read != null) { ended = true; recordType = 21; return; }
                    throw Bad("sunucu bağlantıyı reddetti (" + (d.Length == 2 ? d[1] : -1) + ")");
                }
                recordType = type;
                record = d;
                return;
            }
        }

        byte[] NextMessage()
        {
            while (true)
            {
                if (messages.Length >= 4)
                {
                    int size = 4 + ((messages[1] << 16) | (messages[2] << 8) | messages[3]);
                    if (size > MaxHandshake) throw Bad("mesaj çok büyük");
                    if (messages.Length >= size)
                    {
                        byte[] m = new byte[size], rest = new byte[messages.Length - size];
                        Buffer.BlockCopy(messages, 0, m, 0, size);
                        Buffer.BlockCopy(messages, size, rest, 0, rest.Length);
                        messages = rest;
                        return m;
                    }
                }
                ReadRecord();
                if (recordType != 22 || record.Length == 0) throw Bad("beklenmeyen kayıt");
                messages = ClientHello.Join(messages, record);
            }
        }

        void WriteRecord(int type, byte[] d, int offset, int count)
        {
            int size = count + 17;
            byte[] r = new byte[5 + size];
            r[0] = 23; r[1] = 3; r[2] = 3; r[3] = (byte)(size >> 8); r[4] = (byte)size;
            Buffer.BlockCopy(d, offset, r, 5, count);
            r[5 + count] = (byte)type;
            write.Aes.Encrypt(write.Nonce(), new[] { r[0], r[1], r[2], r[3], r[4] }, r, 5, count + 1);
            inner.Write(r, 0, r.Length);
        }

        public override int Read(byte[] b, int offset, int count)
        {
            if (count == 0) return 0;
            while (plainPos == plain.Length)
            {
                if (ended) return 0;
                ReadRecord();
                if (ended) return 0;
                if (recordType == 23) { plain = record; plainPos = 0; continue; }
                if (recordType != 22 || record.Length == 0) throw Bad("beklenmeyen kayıt");
                messages = ClientHello.Join(messages, record);
                while (messages.Length >= 4 && messages.Length >= 4 + ((messages[1] << 16) | (messages[2] << 8) | messages[3]))
                {
                    byte[] m = NextMessage();
                    if (m[0] == 4) continue; // oturum bileti, kullanılmıyor
                    if (m[0] != 24 || m.Length != 5 || m[4] > 1) throw Bad("beklenmeyen mesaj");
                    read.Update();
                    if (m[4] == 1) { WriteRecord(22, new byte[] { 24, 0, 0, 1, 0 }, 0, 5); write.Update(); }
                }
                if (messages.Length > MaxHandshake) throw Bad("mesaj çok büyük");
            }
            int n = Math.Min(count, plain.Length - plainPos);
            Buffer.BlockCopy(plain, plainPos, b, offset, n);
            plainPos += n;
            return n;
        }

        public override void Write(byte[] b, int offset, int count)
        {
            while (count > 0)
            {
                int n = Math.Min(count, MaxPlain);
                WriteRecord(23, b, offset, n);
                offset += n;
                count -= n;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (read != null) read.Dispose();
                if (write != null) write.Dispose();
                key.Dispose();
                inner.Dispose();
            }
            base.Dispose(disposing);
        }

        public override bool CanRead { get { return true; } }
        public override bool CanWrite { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) { throw new NotSupportedException(); }
        public override void SetLength(long v) { throw new NotSupportedException(); }
    }
}
