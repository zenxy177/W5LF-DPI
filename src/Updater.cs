using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace W5lf
{
    /// <summary>
    /// Yeni sürümü GitHub'dan alır. Sürüm bilgisi yayıncının anahtarıyla imzalıdır; imza, SHA-256 ve sürüm
    /// numarası tutmadan hiçbir dosya çalıştırılmaz. Böylece GitHub hesabı ele geçirilse bile sahte sürüm kurulamaz.
    /// </summary>
    public sealed class Updater
    {
        public const string InfoName = "surum.txt", SignatureName = "surum.imza", ExeName = "W5LF-DPI.exe";
        const int MaxExe = 32 * 1024 * 1024;

        public sealed class Release { public Version Version; public string Sha256; }

        public static Version Current { get { Version v = Assembly.GetExecutingAssembly().GetName().Version; return new Version(v.Major, v.Minor, v.Build); } }

        readonly string source, dir;
        readonly byte[] publicKey;
        readonly HttpClient http;
        readonly SemaphoreSlim one = new SemaphoreSlim(1);
        volatile Release available;
        public volatile string State = ""; // panelde gösterilir

        public Updater(string dataDir) : this(dataDir, UpdateKey.Source, Convert.FromBase64String(UpdateKey.Public)) { }

        public Updater(string dataDir, string source, byte[] publicKey)
        {
            dir = Path.Combine(dataDir, "guncelleme");
            this.source = source;
            this.publicKey = publicKey;
            http = new HttpClient(new HttpClientHandler { UseProxy = false, UseCookies = false }) { Timeout = TimeSpan.FromMinutes(3), MaxResponseContentBufferSize = MaxExe };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("W5LF-DPI");
        }

        public Release Available { get { return available; } }

        /// <summary>İmzayı doğrular ve sürüm bilgisini okur; geçersizse InvalidDataException.</summary>
        public static Release Verify(byte[] info, byte[] signature, byte[] publicKey)
        {
            bool ok;
            try
            {
                using (CngKey k = CngKey.Import(publicKey, CngKeyBlobFormat.EccPublicBlob))
                using (var e = new ECDsaCng(k)) ok = e.VerifyData(info, signature, HashAlgorithmName.SHA256);
            }
            catch (CryptographicException) { ok = false; }
            if (!ok) throw new InvalidDataException("Güncellemenin imzası geçersiz.");
            string[] p = Encoding.ASCII.GetString(info).Trim().Split('\n').Select(l => l.Trim()).ToArray();
            Version v;
            if (p.Length != 3 || p[0] != "W5LF DPI" || !Version.TryParse(p[1], out v) || v.Build < 0 || v.Revision >= 0 || p[2].Length != 64) throw new InvalidDataException("Sürüm bilgisi bozuk.");
            return new Release { Version = v, Sha256 = p[2].ToLowerInvariant() };
        }

        async Task<Release> Fetch()
        {
            byte[] info = await http.GetByteArrayAsync(source + InfoName).ConfigureAwait(false);
            byte[] sig = await http.GetByteArrayAsync(source + SignatureName).ConfigureAwait(false);
            try { sig = Convert.FromBase64String(Encoding.ASCII.GetString(sig).Trim()); }
            catch (FormatException) { throw new InvalidDataException("Güncellemenin imzası bozuk."); }
            return Verify(info, sig, publicKey);
        }

        /// <summary>Yeni sürüm var mı bakar. Sonucu State'e de yazar.</summary>
        public async Task CheckAsync()
        {
            await one.WaitAsync().ConfigureAwait(false);
            try { await CheckCore().ConfigureAwait(false); }
            finally { one.Release(); }
        }

        async Task CheckCore()
        {
            try
            {
                Release r = await Fetch().ConfigureAwait(false);
                bool newer = r.Version > Current; // eski sürüme dönülmez
                available = newer ? r : null;
                State = newer ? "" : "Program güncel.";
            }
            catch (InvalidDataException e) { available = null; State = e.Message; Log.Write("Güncelleme: " + e.Message); }
            catch (HttpRequestException) { State = "Güncelleme bilgisine ulaşılamadı."; }
            catch (TaskCanceledException) { State = "Güncelleme bilgisine ulaşılamadı."; }
        }

        /// <summary>Yeni sürümü indirir ve doğrular, dosya yolunu döndürür. Hata olursa null.</summary>
        public async Task<string> DownloadAsync()
        {
            await one.WaitAsync().ConfigureAwait(false);
            try
            {
                await CheckCore().ConfigureAwait(false);
                Release r = available;
                if (r == null) return null;
                State = r.Version + " indiriliyor…";
                byte[] exe = await http.GetByteArrayAsync(source + ExeName).ConfigureAwait(false);
                string hash;
                using (var sha = new SHA256Cng()) hash = BitConverter.ToString(sha.ComputeHash(exe)).Replace("-", "").ToLowerInvariant();
                if (hash != r.Sha256) throw new InvalidDataException("İndirilen dosya doğrulanamadı.");
                Clean();
                Directory.CreateDirectory(dir); // üst klasöre yalnızca sistem ve yönetici yazabilir
                string file = Path.Combine(dir, "W5LF DPI.exe");
                File.WriteAllBytes(file, exe);
                Version v = AssemblyName.GetAssemblyName(file).Version;
                if (new Version(v.Major, v.Minor, v.Build) != r.Version) throw new InvalidDataException("İndirilen dosyanın sürümü uyuşmuyor.");
                State = r.Version + " kuruluyor…";
                Log.Write("Güncelleme: " + r.Version + " indirildi ve doğrulandı.");
                return file;
            }
            catch (Exception e)
            {
                State = e is InvalidDataException ? e.Message : "Güncelleme indirilemedi.";
                Log.Write("Güncelleme: " + e.Message);
                return null;
            }
            finally { one.Release(); }
        }

        /// <summary>Doğrulanmış dosyayı başlatır; o da hizmeti durdurup kendini kurar.</summary>
        public static void Launch(string file)
        {
            Process.Start(new ProcessStartInfo(file, "--guncelle") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory }).Dispose();
        }

        public void Clean()
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (IOException) { } // güncelleyici hâlâ kapanıyor olabilir
            catch (UnauthorizedAccessException) { }
        }
    }
}
