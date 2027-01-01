using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace W5lf
{
    /// <summary>TLS 1.3 anahtar türetme (RFC 8446 7.1). İşin kendisini Windows CNG yapar.</summary>
    public sealed class KeySchedule
    {
        public readonly HashAlgorithmName Hash;
        public readonly int Size;
        public KeySchedule(bool sha384) { Hash = sha384 ? HashAlgorithmName.SHA384 : HashAlgorithmName.SHA256; Size = sha384 ? 48 : 32; }

        public byte[] Digest(byte[] d, int len)
        {
            using (HashAlgorithm h = Size == 48 ? (HashAlgorithm)new SHA384Cng() : new SHA256Cng()) return h.ComputeHash(d, 0, len);
        }

        public byte[] Hmac(byte[] key, byte[] d)
        {
            using (HMAC h = Size == 48 ? (HMAC)new HMACSHA384(key) : new HMACSHA256(key)) return h.ComputeHash(d);
        }

        public byte[] Expand(byte[] secret, string label, byte[] context, int length)
        {
            byte[] l = Encoding.ASCII.GetBytes("tls13 " + label);
            byte[] info = ClientHello.Join(new[] { (byte)(length >> 8), (byte)length, (byte)l.Length }, l, new[] { (byte)context.Length }, context);
            byte[] result = new byte[length], t = new byte[0];
            for (int done = 0, i = 1; done < length; i++)
            {
                t = Hmac(secret, ClientHello.Join(t, info, new[] { (byte)i }));
                int n = Math.Min(t.Length, length - done);
                Buffer.BlockCopy(t, 0, result, done, n);
                done += n;
            }
            return result;
        }

        public byte[] Derive(byte[] secret, string label, byte[] transcriptHash) { return Expand(secret, label, transcriptHash, Size); }
    }

    /// <summary>Windows CNG ile AES-GCM. .NET Framework bunu doğrudan sunmuyor.</summary>
    public sealed class AesGcm : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct AuthInfo
        {
            public int Size, Version;
            public IntPtr Nonce; public int NonceSize;
            public IntPtr Aad; public int AadSize;
            public IntPtr Tag; public int TagSize;
            public IntPtr Mac; public int MacSize;
            public int AadTotal; public long DataTotal; public int Flags;
        }

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        static extern int BCryptOpenAlgorithmProvider(out IntPtr alg, string id, string impl, int flags);
        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        static extern int BCryptSetProperty(IntPtr obj, string name, string value, int size, int flags);
        [DllImport("bcrypt.dll")]
        static extern int BCryptGenerateSymmetricKey(IntPtr alg, out IntPtr key, IntPtr obj, int objSize, byte[] secret, int secretSize, int flags);
        [DllImport("bcrypt.dll")]
        static extern int BCryptDestroyKey(IntPtr key);
        [DllImport("bcrypt.dll")]
        static extern int BCryptEncrypt(IntPtr key, IntPtr input, int inSize, ref AuthInfo info, IntPtr iv, int ivSize, IntPtr output, int outSize, out int done, int flags);
        [DllImport("bcrypt.dll")]
        static extern int BCryptDecrypt(IntPtr key, IntPtr input, int inSize, ref AuthInfo info, IntPtr iv, int ivSize, IntPtr output, int outSize, out int done, int flags);

        static readonly IntPtr provider = Open();
        IntPtr key;

        static IntPtr Open()
        {
            IntPtr a;
            Check(BCryptOpenAlgorithmProvider(out a, "AES", null, 0));
            Check(BCryptSetProperty(a, "ChainingMode", "ChainingModeGCM", ("ChainingModeGCM".Length + 1) * 2, 0));
            return a;
        }

        static void Check(int status) { if (status != 0) throw new CryptographicException("Şifreleme hatası 0x" + status.ToString("X8")); }

        public AesGcm(byte[] secret) { Check(BCryptGenerateSymmetricKey(provider, out key, IntPtr.Zero, 0, secret, secret.Length, 0)); }

        /// <summary>data içindeki veriyi yerinde şifreler/çözer; etiket verinin hemen ardındaki 16 bayttır.</summary>
        unsafe int Run(bool encrypt, byte[] nonce, byte[] aad, byte[] data, int offset, int size)
        {
            if (offset < 0 || size < 0 || offset + size + 16 > data.Length) throw new ArgumentOutOfRangeException("size");
            if (key == IntPtr.Zero) throw new ObjectDisposedException("AesGcm");
            fixed (byte* n = nonce, a = aad, d = data)
            {
                var info = new AuthInfo
                {
                    Version = 1, Nonce = (IntPtr)n, NonceSize = nonce.Length, Aad = (IntPtr)a, AadSize = aad.Length,
                    Tag = (IntPtr)(d + offset + size), TagSize = 16
                };
                info.Size = Marshal.SizeOf(typeof(AuthInfo));
                var p = (IntPtr)(d + offset);
                int done;
                return encrypt ? BCryptEncrypt(key, p, size, ref info, IntPtr.Zero, 0, p, size, out done, 0)
                               : BCryptDecrypt(key, p, size, ref info, IntPtr.Zero, 0, p, size, out done, 0);
            }
        }

        public void Encrypt(byte[] nonce, byte[] aad, byte[] data, int offset, int size) { Check(Run(true, nonce, aad, data, offset, size)); }

        /// <summary>Etiket tutmazsa false.</summary>
        public bool Decrypt(byte[] nonce, byte[] aad, byte[] data, int offset, int size)
        {
            int s = Run(false, nonce, aad, data, offset, size);
            if (s == unchecked((int)0xC000A002)) return false;
            Check(s);
            return true;
        }

        public void Dispose()
        {
            if (key != IntPtr.Zero) BCryptDestroyKey(key);
            key = IntPtr.Zero;
            GC.SuppressFinalize(this);
        }

        ~AesGcm() { if (key != IntPtr.Zero) BCryptDestroyKey(key); }
    }
}
