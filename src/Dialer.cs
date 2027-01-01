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
        readonly string file;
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
            string name;
            if (byHost.TryGetValue(host, out name) || byRoot.TryGetValue(root, out name)) return Strategy.Find(name);
            // Yeni site: aynı hatta başka sitede en çok işe yarayanla başla.
            var top = byRoot.Values.Where(v => v != Strategy.Direct.Name).GroupBy(v => v).OrderByDescending(g => g.Count()).FirstOrDefault();
            return top == null ? Strategy.All[0] : Strategy.Find(top.Key);
        }

        public void Remember(string host, string root, Strategy s)
        {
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
                    delay = Task.Delay(200);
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
            Dialed won = await RaceAsync(Strategy.All.Where(s => s != pref), reachable, port, h).ConfigureAwait(false);
            if (won == null) throw new IOException("Hiçbir yöntem işe yaramadı.");
            Remember(host, root, won.Strategy);
            return won;
        }
    }
}
