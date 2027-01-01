using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace W5lf
{
    public static partial class Tests
    {
        static void Test_Updater()
        {
            string dir = Path.Combine(Path.GetTempPath(), "w5lf-guncelleme-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            CngKey key = CngKey.Create(CngAlgorithm.ECDsaP256, null, new CngKeyCreationParameters { ExportPolicy = CngExportPolicies.AllowPlaintextExport });
            byte[] pub = key.Export(CngKeyBlobFormat.EccPublicBlob);
            byte[] exe = File.ReadAllBytes(System.Reflection.Assembly.GetExecutingAssembly().Location); // sürümü Updater.Current ile aynı
            string hash;
            using (var sha = new SHA256Cng()) hash = BitConverter.ToString(sha.ComputeHash(exe)).Replace("-", "");
            Func<string, string, byte[]> info = (v, h) => Encoding.ASCII.GetBytes("W5LF DPI\n" + v + "\n" + h + "\n");
            Func<byte[], byte[]> sign = d => { using (var e = new ECDsaCng(key)) return e.SignData(d, HashAlgorithmName.SHA256); };

            byte[] good = info("9.0.0", hash), sig = sign(good);
            Eq(new Version(9, 0, 0), Updater.Verify(good, sig, pub).Version);
            Throws<InvalidDataException>(() => Updater.Verify(info("9.0.1", hash), sig, pub), "değiştirilmiş bilgi");
            Throws<InvalidDataException>(() => Updater.Verify(good, sig, Convert.FromBase64String(UpdateKey.Public)), "başka anahtar");
            Throws<InvalidDataException>(() => Updater.Verify(good, new byte[3], pub), "bozuk imza");
            byte[] odd = Encoding.ASCII.GetBytes("Baska Program\n9.0.0\n" + hash);
            Throws<InvalidDataException>(() => Updater.Verify(odd, sign(odd), pub), "başka program");

            byte[] served = good, servedExe = exe;
            var l = new HttpListener();
            l.Prefixes.Add("http://127.0.0.1:44398/");
            l.Start();
            Task.Run(() =>
            {
                try
                {
                    while (true)
                    {
                        HttpListenerContext c = l.GetContext();
                        string p = c.Request.Url.AbsolutePath.Substring(1);
                        byte[] b = p == Updater.InfoName ? served : p == Updater.SignatureName ? Encoding.ASCII.GetBytes(Convert.ToBase64String(sign(served))) : servedExe;
                        c.Response.OutputStream.Write(b, 0, b.Length);
                        c.Response.Close();
                    }
                }
                catch (HttpListenerException) { } catch (ObjectDisposedException) { }
            });
            try
            {
                var u = new Updater(dir, "http://127.0.0.1:44398/", pub);
                u.CheckAsync().Wait();
                Ok(u.Available != null, u.State);
                Eq(null, u.DownloadAsync().Result); // imza doğru ama dosyanın içindeki sürüm 9.0.0 değil
                Eq("İndirilen dosyanın sürümü uyuşmuyor.", u.State);
                servedExe = exe.Concat(new byte[1]).ToArray();
                Eq(null, u.DownloadAsync().Result);
                Eq("İndirilen dosya doğrulanamadı.", u.State);
                served = info("0.9.0", hash); // eski sürüme döndürme
                u.CheckAsync().Wait();
                Ok(u.Available == null && u.State == "Program güncel.", u.State);
            }
            finally { l.Close(); new Updater(dir, "http://x/", pub).Clean(); Directory.Delete(dir, true); }
        }
    }
}
