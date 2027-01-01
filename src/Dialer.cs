using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace W5lf
{
    /// <summary>Sunucuya hiç ulaşılamadı; bölme yöntemiyle ilgisi yok.</summary>
    public sealed class UnreachableException : IOException { public UnreachableException(string m) : base(m) { } }

    public sealed class Dialed
    {
        public Socket Socket;
        public byte[] FirstBytes;
        public Strategy Strategy;
        public IPAddress Address;
    }

    /// <summary>Gerçek sunucuya bağlanır ve hangi yöntemin işe yaradığını hatırlar.</summary>
    public sealed class Dialer
    {
        readonly ConcurrentDictionary<string, string> byHost = new ConcurrentDictionary<string, string>();
        readonly ConcurrentDictionary<string, string> byRoot = new ConcurrentDictionary<string, string>();
        // Bağlanıp el sıkışmayı bitiremeyen yöntemler: "ad yöntem" -> (kaç kez, ne zamana kadar atlanacak)
        readonly ConcurrentDictionary<string, KeyValuePair<int, DateTime>> bad = new ConcurrentDictionary<string, KeyValuePair<int, DateTime>>();
        readonly string file;

        /// <summary>Kullanıcının elle seçtiği yöntem; null ise otomatik.</summary>
        public volatile Strategy Fixed;
        readonly object gate = new object();

        public Dialer(string dataDir)
        {
            if (dataDir == null) return;
            file = Path.Combine(dataDir, "yontemler.txt");
            try
            {
                foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
                {
                    string[] p = line.Split('\t');
                    if (p.Length == 2 && Strategy.Find(p[1]) != null) byRoot[p[0]] = p[1];
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public Strategy Preferred(string host, string root)
        {
            if (Fixed != null) return Fixed;
            string name;
            if ((byHost.TryGetValue(host, out name) || byRoot.TryGetValue(root, out name)) && !Skipped(host, name)) return Strategy.Find(name);
            // Yeni site: aynı hatta başka sitede en çok işe yarayanla başla.
            var top = byRoot.Values.Where(v => v != Strategy.Direct.Name).GroupBy(v => v).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (top != null && !Skipped(host, top.Key)) return Strategy.Find(top.Key);
            return Strategy.All.FirstOrDefault(s => !Skipped(host, s.Name)) ?? Strategy.All[0];
        }

        bool Skipped(string host, string name)
        {
            KeyValuePair<int, DateTime> v;
            return bad.TryGetValue(host + " " + name, out v) && v.Key >= 2 && v.Value > DateTime.UtcNow;
        }

        /// <summary>
        /// Sunucu cevap verdi ama uygulama el sıkışmayı bitiremedi. İkinci kezde bu yöntem o ad için 10 dakika atlanır.
        /// Yöntem bu yüzden değişecekse true.
        /// </summary>
        public bool Stuck(string host, Strategy s)
        {
            if (Fixed != null) return false;
            if (bad.Count > 2000) bad.Clear();
            DateTime until = DateTime.UtcNow.AddMinutes(10);
            var now = bad.AddOrUpdate(host + " " + s.Name, new KeyValuePair<int, DateTime>(1, until),
                (k, v) => new KeyValuePair<int, DateTime>(v.Value > DateTime.UtcNow ? v.Key + 1 : 1, until));
            if (now.Key != 2) return false;
            // Hepsi elendiyse sorun yöntemde değildir; baştan başla.
            if (Strategy.All.All(x => Skipped(host, x.Name))) foreach (Strategy x in Strategy.All) { KeyValuePair<int, DateTime> v; bad.TryRemove(host + " " + x.Name, out v); }
            return true;
        }

        /// <summary>El sıkışma tamamlandı; önceki kuşkuyu sil.</summary>
        public void Good(string host, Strategy s)
        {
            KeyValuePair<int, DateTime> v;
            if (!bad.IsEmpty) bad.TryRemove(host + " " + s.Name, out v);
        }

        /// <summary>Ağ değişti: ada özel bilgiler geçersiz. Kayıtlı yöntemler yeniden sınanana kadar ilk aday kalır.</summary>
        public void NetworkChanged()
        {
            byHost.Clear();
            bad.Clear();
        }

        /// <summary>En çok kullanılan yöntem, panelde göstermek için.</summary>
        public string Current
        {
            get
            {
                if (Fixed != null) return Fixed.Name;
                var top = byRoot.Values.GroupBy(v => v).OrderByDescending(g => g.Count()).FirstOrDefault();
                return top == null ? "" : top.Key;
            }
        }

        public void Remember(string host, string root, Strategy s)
        {
            if (Fixed != null) return; // elle seçim öğrenilenleri bozmasın
            if (byHost.Count > 2000) byHost.Clear();
            byHost[host] = s.Name;
            string old;
            if (byRoot.TryGetValue(root, out old) && old == s.Name) return;
            byRoot[root] = s.Name;
            if (file == null) return;
            lock (gate)
            {
                try { File.WriteAllLines(file, byRoot.Select(p => p.Key + "\t" + p.Value).ToArray(), Encoding.UTF8); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public void Forget()
        {
            byHost.Clear();
            byRoot.Clear();
            bad.Clear();
        }

        public static async Task<Socket> ConnectAsync(IPAddress ip, int port, int timeoutMs)
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                Task t = Task.Factory.FromAsync(s.BeginConnect(ip, port, null, null), s.EndConnect);
                if (await Task.WhenAny(t, Task.Delay(timeoutMs)).ConfigureAwait(false) != t)
                {
                    Resolver.Forget(t);
                    throw new UnreachableException("Sunucuya ulaşılamadı.");
                }
                await t.ConfigureAwait(false);
                s.NoDelay = true;
                return s;
            }
            catch (SocketException) { s.Close(); throw new UnreachableException("Sunucuya ulaşılamadı."); }
            catch { s.Close(); throw; }
        }

        /// <summary>Tek yöntemle dener; sunucunun TLS cevabı gelirse başarılıdır.</summary>
        public static async Task<Dialed> TryAsync(Strategy st, IPAddress ip, int port, ClientHello h, int timeoutMs)
        {
            Socket s = await ConnectAsync(ip, port, 4000).ConfigureAwait(false);
            try
            {
                await st.SendAsync(s, h).ConfigureAwait(false);
                byte[] buf = new byte[16384];
                Task<int> t = Task<int>.Factory.FromAsync(s.BeginReceive(buf, 0, buf.Length, SocketFlags.None, null, null), s.EndReceive);
                if (await Task.WhenAny(t, Task.Delay(timeoutMs)).ConfigureAwait(false) != t)
                {
                    Resolver.Forget(t);
                    throw new IOException(st.Name + ": cevap yok");
                }
                int n = await t.ConfigureAwait(false);
                if (n == 0 || buf[0] != 0x16) throw new IOException(st.Name + ": bağlantı kesildi");
                Array.Resize(ref buf, n);
                return new Dialed { Socket = s, FirstBytes = buf, Strategy = st, Address = ip };
            }
            catch { s.Close(); throw; }
        }

        /// <summary>Yöntemleri kısa aralıklarla başlatır, ilk çalışanı döndürür.</summary>
        public static async Task<Dialed> RaceAsync(IEnumerable<Strategy> strategies, IPAddress ip, int port, ClientHello h)
        {
            var waiting = new Queue<Strategy>(strategies);
            var running = new List<Task<Dialed>>();
            while (waiting.Count > 0 || running.Count > 0)
            {
                Task delay = null;
                if (waiting.Count > 0)
                {
                    running.Add(TryAsync(waiting.Dequeue(), ip, port, h, 5000));
                    delay = Task.Delay(120);
                }
                while (running.Count > 0)
                {
                    Task done = await Task.WhenAny(delay == null ? running.Cast<Task>() : running.Cast<Task>().Concat(new[] { delay })).ConfigureAwait(false);
                    if (done == delay) break;
                    var t = (Task<Dialed>)done;
                    running.Remove(t);
                    if (t.Status == TaskStatus.RanToCompletion)
                    {
                        foreach (var rest in running) CloseLater(rest);
                        return t.Result;
                    }
                    var ignored = t.Exception;
                }
            }
            return null;
        }

        static void CloseLater(Task<Dialed> t)
        {
            t.ContinueWith(x => { if (x.IsFaulted) { var ignored = x.Exception; } else x.Result.Socket.Close(); });
        }

        public async Task<Dialed> DialAsync(string host, string root, IPAddress[] ips, int port, ClientHello h)
        {
            Strategy pref = Preferred(host, root);
            IPAddress reachable = null;
            foreach (IPAddress ip in ips.Take(3))
            {
                try
                {
                    Dialed d = await TryAsync(pref, ip, port, h, 2500).ConfigureAwait(false);
                    Remember(host, root, pref);
                    return d;
                }
                catch (UnreachableException) { continue; }
                catch (IOException) { }
                catch (SocketException) { }
                reachable = ip;
                break;
            }
            if (reachable == null) throw new UnreachableException("Sunucuya ulaşılamadı.");
            if (Fixed != null) throw new IOException("Seçilen yöntem (" + pref.Name + ") işe yaramadı.");
            Dialed won = await RaceAsync(Strategy.All.Where(s => s != pref).OrderBy(s => Skipped(host, s.Name) ? 1 : 0), reachable, port, h).ConfigureAwait(false);
            if (won == null) throw new IOException("Hiçbir yöntem işe yaramadı.");
            Remember(host, root, won.Strategy);
            return won;
        }
    }
}
