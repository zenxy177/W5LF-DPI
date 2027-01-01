using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace W5lf
{
    /// <summary>Yerel DNS ve yerel aracı. Yalnızca Domains listesindeki adlara hizmet eder.</summary>
    public sealed class Engine
    {
        /// <summary>Yerel adreslerin üçüncü bölümü. Testler, kurulu programla çakışmamak için değiştirir.</summary>
        public static byte Block = 53;
        public static IPAddress DnsAddress { get { return new IPAddress(new byte[] { 127, 87, Block, 53 }); } }
        // Discord'un ses sunucuları 443 dışındaki Cloudflare portlarını da kullanır.
        public static readonly int[] ExtraPorts = { 2053, 2083, 2087, 2096, 8443 };
        const int PoolFirst = 60, PoolSize = 190;

        public readonly Resolver Resolver = new Resolver();
        public readonly Dialer Dialer;
        public Func<string, Task<IPAddress[]>> Lookup; // testlerde değiştirilir

        volatile string[] domains = new string[0];
        readonly object gate = new object();
        readonly Dictionary<string, int> slots = new Dictionary<string, int>();
        readonly Dictionary<int, List<Socket>> listeners = new Dictionary<int, List<Socket>>();
        readonly HashSet<Socket> open = new HashSet<Socket>();
        Socket dns;
        volatile bool running;

        public Engine(string dataDir)
        {
            Dialer = new Dialer(dataDir);
            Lookup = async h => (await Resolver.ResolveAsync(h).ConfigureAwait(false)).Addresses;
        }

        public string[] Domains { get { return domains; } set { domains = value.ToArray(); } }
        public bool Running { get { return running; } }

        public void Start()
        {
            lock (gate)
            {
                if (running) return;
                try
                {
                    dns = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    dns.ExclusiveAddressUse = true;
                    dns.IOControl(-1744830452, new byte[4], null); // SIO_UDP_CONNRESET: kapanan istemci soketi düşürmesin
                    dns.Bind(new IPEndPoint(DnsAddress, 53));
                }
                catch (SocketException)
                {
                    if (dns != null) dns.Close();
                    throw new IOException("Yerel DNS açılamadı: 53 numaralı port " + Busy(true, 53, DnsAddress));
                }
                running = true;
                try { EnsureListening(0); }
                catch (SocketException)
                {
                    running = false;
                    dns.Close();
                    throw new IOException("443 numaralı port " + Busy(false, 443, SlotAddress(0)));
                }
            }
            Resolver.Forget(DnsLoop(dns));
        }

        public void Stop()
        {
            lock (gate)
            {
                if (!running) return;
                running = false;
                dns.Close();
                foreach (Socket s in listeners.Values.SelectMany(l => l)) s.Close();
                listeners.Clear();
                slots.Clear();
                foreach (Socket s in open.ToArray()) s.Close();
                open.Clear();
            }
        }

        static string Busy(bool udp, int port, IPAddress at)
        {
            string who = Rivals.Holder(udp, port, at);
            return who == null ? "başka bir programda." : "şu programda: " + who + ".";
        }

        static IPAddress SlotAddress(int slot) { return new IPAddress(new byte[] { 127, 87, Block, (byte)(PoolFirst + slot) }); }

        /// <summary>Ada yerel adres ayırır. Yeniden başlatınca çoğunlukla aynı adres çıksın diye yeri addan hesaplanır.</summary>
        public IPAddress LocalAddress(string host)
        {
            lock (gate)
            {
                if (!running) throw new IOException("Motor kapalı.");
                int slot;
                if (!slots.TryGetValue(host, out slot))
                {
                    uint hash = 2166136261;
                    foreach (char c in host) hash = unchecked((hash ^ c) * 16777619);
                    slot = (int)(hash % PoolSize);
                    var used = new HashSet<int>(slots.Values);
                    for (int i = 0; i < PoolSize && used.Contains(slot); i++) slot = (slot + 1) % PoolSize;
                    EnsureListening(slot);
                    if (slots.Count > 5000) slots.Clear();
                    slots[host] = slot;
                }
                return SlotAddress(slot);
            }
        }

        void EnsureListening(int slot)
        {
            if (listeners.ContainsKey(slot)) return;
            var list = new List<Socket>();
            foreach (int port in new[] { 443, 80 }.Concat(ExtraPorts))
            {
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    s.ExclusiveAddressUse = true;
                    s.Bind(new IPEndPoint(SlotAddress(slot), port));
                    s.Listen(128);
                }
                catch (SocketException)
                {
                    s.Close();
                    if (port == 443) throw;
                    continue;
                }
                list.Add(s);
                Resolver.Forget(AcceptLoop(s, port));
            }
            listeners[slot] = list;
        }

        /// <summary>Kayıtlı yöntemleri arka planda sınar; çalışmayanın yerine yenisini bulur.</summary>
        public async Task TuneAsync(IEnumerable<string> hosts)
        {
            await Task.WhenAll(hosts.Select(async host =>
            {
                string root = W5lf.Domains.Match(host, domains);
                if (root == null) return;
                try
                {
                    IPAddress[] ips = await Lookup(host).ConfigureAwait(false);
                    if (ips.Length == 0) return;
                    byte[] raw = ClientHello.Build(host);
                    ClientHello hello;
                    ClientHello.TryParse(raw, raw.Length, out hello);
                    Strategy before = Dialer.Preferred(host, root);
                    Dialed d = await Dialer.DialAsync(host, root, ips, 443, hello).ConfigureAwait(false);
                    d.Socket.Close();
                    if (before != d.Strategy) Log.Write(root + ": " + before.Name + " çalışmıyor, " + d.Strategy.Name + " yöntemine geçildi.");
                }
                catch (IOException) { } // ağ henüz hazır değilse ilk bağlantıda öğrenilir
                catch (SocketException) { }
            })).ConfigureAwait(false);
        }

        // ---- DNS ----

        async Task DnsLoop(Socket s)
        {
            byte[] buf = new byte[4096];
            while (running)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int n;
                try
                {
                    IAsyncResult ar = s.BeginReceiveFrom(buf, 0, buf.Length, SocketFlags.None, ref from, null, null);
                    n = await Task<int>.Factory.FromAsync(ar, r => s.EndReceiveFrom(r, ref from)).ConfigureAwait(false);
                }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if (!running) return; continue; }
                byte[] q = new byte[n];
                Buffer.BlockCopy(buf, 0, q, 0, n);
                Resolver.Forget(AnswerDns(s, q, from));
            }
        }

        async Task AnswerDns(Socket s, byte[] query, EndPoint from)
        {
            DnsMessage q;
            try { q = DnsMessage.Parse(query, query.Length); } catch (InvalidDataException) { return; }
            if ((q.Flags & 0x8000) != 0) return;
            byte[] reply;
            try { reply = await MakeReply(query, q).ConfigureAwait(false); }
            catch (Exception e)
            {
                Log.Write("DNS: " + q.Name + " çözülemedi. " + e.Message);
                reply = DnsMessage.BuildReply(query, q, 2, null, 0);
            }
            try { s.SendTo(reply, from); } catch (SocketException) { } catch (ObjectDisposedException) { }
        }

        public async Task<byte[]> MakeReply(byte[] query, DnsMessage q)
        {
            if (W5lf.Domains.Match(q.Name, domains) == null || !W5lf.Domains.IsHostName(q.Name)) return DnsMessage.BuildReply(query, q, 5, null, 0);
            if (q.Type == DnsMessage.AAAA || q.Type == DnsMessage.HTTPS || q.Type == DnsMessage.SVCB) return DnsMessage.BuildReply(query, q, 0, null, 0);
            if (q.Type != DnsMessage.A) return await Resolver.QueryAsync(query).ConfigureAwait(false);
            Resolver.Answer a = await Resolver.ResolveAsync(q.Name).ConfigureAwait(false);
            if (a.Addresses.Length == 0) return DnsMessage.BuildReply(query, q, a.Rcode, null, 0);
            return DnsMessage.BuildReply(query, q, 0, LocalAddress(q.Name), 10);
        }

        // ---- Aracı ----

        async Task AcceptLoop(Socket l, int port)
        {
            while (running)
            {
                Socket c;
                try { c = await Task<Socket>.Factory.FromAsync(l.BeginAccept(null, null), l.EndAccept).ConfigureAwait(false); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if (!running) return; continue; }
                Resolver.Forget(Serve(c, port));
            }
        }

        async Task Serve(Socket client, int port)
        {
            Socket server = null;
            string host = null;
            if (!Track(client)) return;
            try
            {
                client.NoDelay = true;
                if (port == 80) { await Redirect(client).ConfigureAwait(false); return; }

                byte[] buf = new byte[ClientHello.MaxSize];
                int len = 0;
                ClientHello hello = null;
                ParseState state = ParseState.NeedMore;
                DateTime limit = DateTime.UtcNow.AddSeconds(10);
                while (state == ParseState.NeedMore)
                {
                    int n = len == buf.Length ? 0 : await Receive(client, buf, len, limit).ConfigureAwait(false);
                    if (n == 0) return;
                    len += n;
                    state = ClientHello.TryParse(buf, len, out hello);
                }
                if (state == ParseState.Invalid || hello.Host == null) return;
                host = hello.Host;
                string root = W5lf.Domains.Match(host, domains);
                if (root == null) { Log.Write(host + " listede yok, reddedildi."); return; }

                DateTime began = DateTime.UtcNow;
                IPAddress[] ips = (await Lookup(host).ConfigureAwait(false));
                if (ips.Length == 0) { Log.Write(host + " için adres bulunamadı."); return; }
                Strategy before = Dialer.Preferred(host, root);
                Dialed d = await Dialer.DialAsync(host, root, ips, port, hello).ConfigureAwait(false);
                server = d.Socket;
                if (!Track(server)) return;
                Log.Write(host + " bağlandı · " + d.Strategy.Name + " · " + (int)(DateTime.UtcNow - began).TotalMilliseconds + " ms" + (before != d.Strategy ? " (yöntem değişti)" : ""));

                using (var cs = new NetworkStream(client, false))
                using (var ss = new NetworkStream(server, false))
                {
                    if (len > hello.Consumed) await ss.WriteAsync(buf, hello.Consumed, len - hello.Consumed).ConfigureAwait(false);
                    await cs.WriteAsync(d.FirstBytes, 0, d.FirstBytes.Length).ConfigureAwait(false);
                    client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                    server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                    // Uygulama ilk mesajdan sonra hiçbir şey göndermediyse el sıkışma bitmemiştir: ya hat
                    // sunucunun cevabını kesti ya da uygulama bekleyip vazgeçti. İkisi de yöntemin işe yaramadığını gösterir.
                    var upState = new PumpState { Bytes = len - hello.Consumed };
                    var downState = new PumpState();
                    DateTime linked = DateTime.UtcNow;
                    await Task.WhenAll(Pump(cs, ss, client, server, upState), Pump(ss, cs, server, client, downState)).ConfigureAwait(false);
                    if (upState.Bytes > 0) Dialer.Good(host, d.Strategy);
                    else if (running && (downState.Reset || (DateTime.UtcNow - linked).TotalSeconds >= 5) && Dialer.Stuck(host, d.Strategy))
                        Log.Write(host + ": " + d.Strategy.Name + " ile bağlantı yarıda kesiliyor, başka yönteme geçiliyor.");
                }
            }
            catch (UnreachableException e) { Log.Write(host + ": " + e.Message + " (ağ veya IP engeli)"); }
            catch (Exception e)
            {
                if (server == null && host != null && running) Log.Write(host + ": " + e.Message);
            }
            finally
            {
                Untrack(client);
                if (server != null) Untrack(server);
            }
        }

        sealed class PumpState { public long Bytes; public bool Reset; }

        static async Task Pump(NetworkStream from, NetworkStream to, Socket fromSocket, Socket toSocket, PumpState state)
        {
            try
            {
                byte[] buf = new byte[32768];
                int n;
                while ((n = await from.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
                {
                    state.Bytes += n;
                    await to.WriteAsync(buf, 0, n).ConfigureAwait(false);
                }
                toSocket.Shutdown(SocketShutdown.Send);
            }
            catch (Exception e)
            {
                var inner = e.InnerException as SocketException;
                state.Reset = inner != null && inner.SocketErrorCode == SocketError.ConnectionReset;
                fromSocket.Close(); // bir yön koptuysa diğerini bekletme
                toSocket.Close();
            }
        }

        static async Task<int> Receive(Socket s, byte[] buf, int offset, DateTime limit)
        {
            Task<int> t = Task<int>.Factory.FromAsync(s.BeginReceive(buf, offset, buf.Length - offset, SocketFlags.None, null, null), s.EndReceive);
            double left = (limit - DateTime.UtcNow).TotalMilliseconds;
            if (left <= 0 || await Task.WhenAny(t, Task.Delay((int)left)).ConfigureAwait(false) != t) { Resolver.Forget(t); return 0; }
            return await t.ConfigureAwait(false);
        }

        // http:// ile gelen isteği https'ye yönlendirir.
        async Task Redirect(Socket client)
        {
            byte[] buf = new byte[8192];
            int len = 0;
            DateTime limit = DateTime.UtcNow.AddSeconds(10);
            string text = "";
            while (text.IndexOf("\r\n\r\n", StringComparison.Ordinal) < 0)
            {
                int n = len == buf.Length ? 0 : await Receive(client, buf, len, limit).ConfigureAwait(false);
                if (n == 0) return;
                len += n;
                text = Encoding.ASCII.GetString(buf, 0, len);
            }
            string location = RedirectTarget(text, domains);
            if (location == null) return;
            client.Send(Encoding.ASCII.GetBytes("HTTP/1.1 307 Temporary Redirect\r\nLocation: " + location + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            client.Shutdown(SocketShutdown.Send);
        }

        public static string RedirectTarget(string request, string[] allowed)
        {
            string[] lines = request.Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (first.Length != 3 || !first[1].StartsWith("/", StringComparison.Ordinal)) return null;
            foreach (char c in first[1]) if (c < 33 || c > 126) return null;
            string hostLine = lines.FirstOrDefault(l => l.StartsWith("host:", StringComparison.OrdinalIgnoreCase));
            if (hostLine == null) return null;
            string host = hostLine.Substring(5).Trim().ToLowerInvariant();
            if (host.EndsWith(":80", StringComparison.Ordinal)) host = host.Substring(0, host.Length - 3);
            return W5lf.Domains.IsHostName(host) && W5lf.Domains.Match(host, allowed) != null ? "https://" + host + first[1] : null;
        }

        bool Track(Socket s)
        {
            lock (gate)
            {
                if (!running) { s.Close(); return false; }
                open.Add(s);
                return true;
            }
        }

        void Untrack(Socket s)
        {
            lock (gate) open.Remove(s);
            s.Close();
        }
    }
}
