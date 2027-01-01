using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace W5lf
{
    /// <summary>Çalışan dosyanın, yayıncının GitHub'da imzaladığı sürümle aynı olup olmadığına bakar. Dosyayı hiçbir yere göndermez.</summary>
    public static class FileCheck
    {
        public sealed class Result { public bool Ok; public string Message; }

        public static string Hash(string file)
        {
            using (var sha = new SHA256Cng())
            using (FileStream s = File.OpenRead(file)) return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        /// <param name="get">Sürümün GitHub sayfasındaki dosyayı indirir; yoksa null döndürür.</param>
        public static async Task<Result> RunAsync(string hash, Version version, byte[] publicKey, Func<string, Task<byte[]>> get)
        {
            try
            {
                byte[] info = await get(Updater.InfoName).ConfigureAwait(false);
                byte[] sig = await get(Updater.SignatureName).ConfigureAwait(false);
                if (info == null || sig == null) return Make(false, version + " sürümü GitHub'da bulunamadı. Bu dosya yayınlanmış bir sürüm değil.");
                try { sig = Convert.FromBase64String(Encoding.ASCII.GetString(sig).Trim()); }
                catch (FormatException) { return Make(false, "GitHub'daki imza bozuk, dosya doğrulanamadı."); }
                Updater.Release r = Updater.Verify(info, sig, publicKey);
                if (r.Version != version || r.Sha256 != hash)
                    return Make(false, "Bu dosya yayınlanan " + version + " ile aynı değil. Programı kaldırıp GitHub sayfasından yeniden indir.");
                return Make(true, "Doğrulandı. Bu dosya, yayıncının imzaladığı " + version + " sürümüyle birebir aynı.");
            }
            catch (InvalidDataException e) { return Make(false, e.Message); }
            catch (HttpRequestException) { return Make(false, "GitHub'a ulaşılamadı, dosya doğrulanamadı."); }
            catch (TaskCanceledException) { return Make(false, "GitHub'a ulaşılamadı, dosya doğrulanamadı."); }
        }

        public static async Task<Result> RunAsync(string hash, Version version)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 4096 })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("W5LF-DPI");
                return await RunAsync(hash, version, Convert.FromBase64String(UpdateKey.Public), async name =>
                {
                    using (HttpResponseMessage m = await http.GetAsync("https://github.com/" + UpdateKey.Repo + "/releases/download/v" + version + "/" + name, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        if (m.StatusCode == HttpStatusCode.NotFound) return null;
                        m.EnsureSuccessStatusCode();
                        return await m.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }
        }

        static Result Make(bool ok, string message) { return new Result { Ok = ok, Message = message }; }
    }
}
