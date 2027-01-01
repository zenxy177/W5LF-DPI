using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace W5lf
{
    /// <summary>Gerçek adresleri operatörün DNS'i yerine şifreli DNS'ten öğrenir.</summary>
    public sealed class Resolver
    {
        sealed class Entry { public IPAddress[] Addresses; public int Rcode; public DateTime Expires; }

        public sealed class Answer { public IPAddress[] Addresses; public int Rcode; }

        static readonly string[] Servers = { "1.1.1.1", "8.8.8.8", "1.0.0.1", "94.140.14.14", "8.8.4.4" };
        readonly ConcurrentDictionary<string, Entry> cache = new ConcurrentDictionary<string, Entry>();
        readonly HttpClient http;
        /// <summary>Sorguyu soran işlev; testler değiştirir.</summary>
        public Func<byte[], Task<byte[]>> Ask;
        int first; // en son cevap veren sunucu önce denenir
        int nextId = Environment.TickCount;

        public Resolver()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 16);
            http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false });
            http.Timeout = TimeSpan.FromSeconds(5);
            http.MaxResponseContentBufferSize = 65536;
            Ask = QueryAsync;
        }

        async Task<byte[]> AskHttps(string server, byte[] query)
        {
            var body = new ByteArrayContent(query);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/dns-message");
            using (HttpResponseMessage r = await http.PostAsync("https://" + server + "/dns-query", body).ConfigureAwait(false))
            {
                r.EnsureSuccessStatusCode();
                return await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }

        // Son çare: HTTPS adreslerinin hepsi engelliyse Quad9'un 53 dışındaki kapısı.
        static async Task<byte[]> AskQuad9(byte[] query)
        {
            using (var u = new UdpClient(AddressFamily.InterNetwork))
            {
                u.Connect("9.9.9.10", 9953);
                await u.SendAsync(query, query.Length).ConfigureAwait(false);
                Task<UdpReceiveResult> t = u.ReceiveAsync();
                if (await Task.WhenAny(t, Task.Delay(3000)).ConfigureAwait(false) != t)
                {
                    Forget(t);
                    throw new TimeoutException("Quad9 cevap vermedi");
                }
                return (await t.ConfigureAwait(false)).Buffer;
            }
        }

        public static void Forget(Task t)
        {
            t.ContinueWith(x => { var ignored = x.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }

        /// <summary>Ham DNS sorgusunu sorar; sunucular kısa aralıklarla yarışır.</summary>
        public async Task<byte[]> QueryAsync(byte[] query)
        {
            DnsMessage q = DnsMessage.Parse(query, query.Length);
            int start = first;
            var running = new List<Task<byte[]>>();
            var which = new Dictionary<Task<byte[]>, int>();
            int next = 0;
            Exception last = null;
            while (next <= Servers.Length || running.Count > 0)
            {
                Task delay = null;
                if (next <= Servers.Length)
                {
                    int index = (start + next) % Servers.Length;
                    Task<byte[]> t = next < Servers.Length ? AskHttps(Servers[index], query) : AskQuad9(query);
                    which[t] = next < Servers.Length ? index : start;
                    running.Add(t);
                    next++;
                    delay = Task.Delay(500);
                }
                while (running.Count > 0)
                {
                    Task done = await Task.WhenAny(delay == null ? running.Cast<Task>() : running.Cast<Task>().Concat(new[] { delay })).ConfigureAwait(false);
                    if (done == delay) break;
                    var answer = (Task<byte[]>)done;
                    running.Remove(answer);
                    try
                    {
                        byte[] r = answer.GetAwaiter().GetResult();
                        DnsMessage m = DnsMessage.Parse(r, r.Length);
                        if (m.Id != q.Id || m.Name != q.Name || m.Type != q.Type || (m.Flags & 0x8000) == 0) throw new InvalidDataException("DNS cevabı soruyla uyuşmuyor");
                        if (m.Rcode != 0 && m.Rcode != 3) throw new InvalidDataException("DNS hatası " + m.Rcode);
                        first = which[answer];
                        foreach (var rest in running) Forget(rest);
                        return r;
                    }
                    catch (Exception e) { last = e; }
                    if (next <= Servers.Length) break;
                }
            }
            throw new IOException("Şifreli DNS sunucularına ulaşılamadı.", last);
        }

        public async Task<Answer> ResolveAsync(string host)
        {
            Entry e;
            if (cache.TryGetValue(host, out e) && e.Expires > DateTime.UtcNow) return new Answer { Addresses = e.Addresses, Rcode = e.Rcode };
            // Süresi yeni dolduysa bağlantıyı bekletme: eskisini ver, arka planda yenile.
            if (e != null && e.Addresses.Length > 0 && e.Expires.AddHours(1) > DateTime.UtcNow)
            {
                cache[host] = new Entry { Addresses = e.Addresses, Rcode = e.Rcode, Expires = DateTime.UtcNow.AddSeconds(10) };
                Forget(FetchAsync(host));
                return new Answer { Addresses = e.Addresses, Rcode = e.Rcode };
            }
            try { return await FetchAsync(host).ConfigureAwait(false); }
            catch (IOException)
            {
                if (e == null) throw;
                return new Answer { Addresses = e.Addresses, Rcode = e.Rcode }; // ağ kesikse eskisi işe yarayabilir
            }
        }

        /// <summary>Kayıtların süresini dolmuş sayar; testler için.</summary>
        public void Expire() { foreach (Entry e in cache.Values) e.Expires = DateTime.UtcNow.AddSeconds(-1); }

        async Task<Answer> FetchAsync(string host)
        {
            byte[] r = await Ask(DnsMessage.BuildQuery(host, DnsMessage.A, Interlocked.Increment(ref nextId) & 0xFFFF)).ConfigureAwait(false);
            int ttl;
            var fresh = new Entry
            {
                Addresses = DnsMessage.ReadAddresses(r, r.Length, out ttl).Where(Net.IsPublic).ToArray(),
                Rcode = DnsMessage.Parse(r, r.Length).Rcode
            };
            fresh.Expires = DateTime.UtcNow.AddSeconds(Math.Max(30, Math.Min(ttl, 600)));
            if (cache.Count > 2000) cache.Clear();
            cache[host] = fresh;
            return new Answer { Addresses = fresh.Addresses, Rcode = fresh.Rcode };
        }
    }
}
