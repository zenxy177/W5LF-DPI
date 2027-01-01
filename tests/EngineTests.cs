using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace W5lf
{
    public static partial class Tests
    {
        static void Test_StrategiesKeepMessage()
        {
            foreach (string host in new[] { "t.co", "discord.com", "a-very-long-sub-domain.gateway.example.com.tr" })
            {
                ClientHello h = Hello(host);
                foreach (Strategy s in Strategy.All)
                {
                    List<Chunk> chunks = s.Plan(h);
                    byte[] raw = ClientHello.Join(chunks.Select(c => c.Data).ToArray());
                    ClientHello again;
                    Eq(ParseState.Ok, ClientHello.TryParse(raw, raw.Length, out again));
                    Ok(again.Body.SequenceEqual(h.Body), s.Name + " mesajı bozdu");
                    Eq(raw.Length, again.Consumed);
                    Ok(chunks.All(c => c.Data.Length > 0), s.Name + " boş parça");
                    // "-bas" ve "ters-acil" adı bölmez, sırayı/acil veriyi kullanır.
                    if (s == Strategy.Direct || s.Name.EndsWith("-bas") || s.Name == "ters-acil") continue;
                    foreach (Chunk c in chunks) Ok(Encoding.ASCII.GetString(c.Data).IndexOf(host, StringComparison.Ordinal) < 0, s.Name + " adı açıkta bıraktı: " + host);
                }
            }
        }

        /// Uydurma DPI: ada göre engeller. Akışı birleştirir ama TLS kayıtlarını birleştirmez; adı görünce bağlantıyı koparır.
        static Socket FakeDpi(IPAddress at, bool cutAfterHello)
        {
            var l = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            l.Bind(new IPEndPoint(at, 443)); l.Listen(100);
            Task.Run(() =>
            {
                while (true)
                {
                    Socket c;
                    try { c = l.Accept(); } catch (Exception) { return; }
                    Task.Run(() =>
                    {
                        try
                        {
                            byte[] b = new byte[65536];
                            int n = 0;
                            ClientHello h;
                            while (ClientHello.TryParse(b, n, out h) == ParseState.NeedMore) { int k = c.Receive(b, n, b.Length - n, SocketFlags.None); if (k == 0) return; n += k; }
                            bool seen = Encoding.ASCII.GetString(b, 0, n).Contains("ornek.com");
                            bool oneRecord = h != null && h.Consumed == h.Body.Length + 5;
                            if (!seen && !(cutAfterHello && !oneRecord)) c.Send(new byte[] { 0x16, 3, 3 });
                            else if (cutAfterHello && !seen) { c.Send(new byte[] { 0x16 }); System.Threading.Thread.Sleep(50); }
                            if (seen || cutAfterHello) { c.LingerState = new LingerOption(true, 0); c.Close(); return; }
                            c.Receive(b);
                            c.Close();
                        }
                        catch (SocketException) { }
                    });
                }
            });
            return l;
        }

        static void Test_SwitchesWhenNameBlocked()
        {
            IPAddress at = IPAddress.Parse("127.87.99.2");
            Socket l = FakeDpi(at, false);
            try
            {
                ClientHello h = Hello("ornek.com");
                Func<string, bool> works = name => { try { Dialer.TryAsync(Strategy.Find(name), at, 443, h, 2000).Result.Socket.Close(); return true; } catch (AggregateException) { return false; } };
                Ok(!works("dogrudan") && !works("parca"), "adı gören DPI kesmeli");
                foreach (string s in new[] { "kayit", "kayit-parca", "kayit2", "coklu-kayit", "hepsi", "ters-kayit", "acil-kayit" }) Ok(works(s), s + " ada göre engeli aşmalı");

                var d = new Dialer(null);
                d.Remember("ornek.com", "ornek.com", Strategy.Find("parca")); // dün çalışıyordu, bugün engellendi
                Dialed won = d.DialAsync("ornek.com", "ornek.com", new[] { at }, 443, h).Result;
                won.Socket.Close();
                Ok(won.Strategy.Name != "parca" && d.Preferred("ornek.com", "ornek.com") == won.Strategy, "yeni yöntem hatırlanmalı");

                d.Fixed = Strategy.Find("parca");
                try { d.DialAsync("ornek.com", "ornek.com", new[] { at }, 443, h).Result.Socket.Close(); throw new Exception("elle seçilen yöntem değişmemeli"); }
                catch (AggregateException) { }
                d.Fixed = null;
                Eq(won.Strategy, d.Preferred("ornek.com", "ornek.com"));
            }
            finally { l.Close(); }
        }

        static void Test_SwitchesWhenCutAfterHello()
        {
            IPAddress at = IPAddress.Parse("127.87.99.3");
            Socket l = FakeDpi(at, true);
            var engine = new Engine(null);
            engine.Domains = new[] { "ornek.com" };
            engine.Lookup = x => Task.FromResult(new[] { at });
            engine.Start();
            try
            {
                Strategy first = engine.Dialer.Preferred("ornek.com", "ornek.com");
                for (int i = 0; i < 2; i++)
                {
                    Eq(first, engine.Dialer.Preferred("ornek.com", "ornek.com"));
                    var c = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    c.Connect(engine.LocalAddress("ornek.com"), 443);
                    c.Send(ClientHello.Build("ornek.com"));
                    ReadUntilEnd(c);
                    System.Threading.Thread.Sleep(200);
                }
                Ok(engine.Dialer.Preferred("ornek.com", "ornek.com") != first, "iki kesilmeden sonra yöntem değişmeli");
                engine.Dialer.NetworkChanged();
                Eq(first, engine.Dialer.Preferred("ornek.com", "ornek.com"));
            }
            finally { engine.Stop(); l.Close(); }
        }

        static void Test_PlainSplitIsFast()
        {
            var l = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            l.Bind(new IPEndPoint(IPAddress.Parse("127.87.99.4"), 0)); l.Listen(1);
            var c = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            c.Connect(l.LocalEndPoint);
            ClientHello h = Hello("ornek.com");
            Strategy s = Strategy.Find("kayit-parca");
            s.SendAsync(c, h).Wait(); // ilk çağrı derlenir
            long best = long.MaxValue;
            for (int i = 0; i < 5; i++) { var w = System.Diagnostics.Stopwatch.StartNew(); s.SendAsync(c, h).Wait(); best = Math.Min(best, w.ElapsedMilliseconds); }
            c.Close(); l.Close();
            Ok(best < 8, "bölme " + best + " ms sürdü");
        }

        static void Test_StaleDnsDoesNotWait()
        {
            var r = new Resolver();
            int asked = 0;
            var slow = new TaskCompletionSource<bool>();
            r.Ask = async q =>
            {
                if (++asked > 1) await slow.Task;
                return DnsMessage.BuildReply(q, DnsMessage.Parse(q, q.Length), 0, IPAddress.Parse(asked > 1 ? "9.9.9.9" : "8.8.8.8"), 60);
            };
            Eq("8.8.8.8", r.ResolveAsync("a.com").Result.Addresses[0].ToString());
            r.Expire();
            Task<Resolver.Answer> t = r.ResolveAsync("a.com");
            Ok(t.Wait(1000), "süresi dolan kayıt bağlantıyı bekletmemeli");
            Eq("8.8.8.8", t.Result.Addresses[0].ToString());
            r.ResolveAsync("a.com").Wait();
            Eq(2, asked); // yenileme bir kez istenir
            slow.SetResult(true);
            System.Threading.Thread.Sleep(200);
            Eq("9.9.9.9", r.ResolveAsync("a.com").Result.Addresses[0].ToString());
        }

        static void Test_SuggestedSites()
        {
            foreach (string[] s in Domains.Suggested)
            {
                Eq(s[1], Domains.Normalize("https://www." + s[1] + "/a/b?c=1#d"));
                Ok(Domains.Match(s[1], Domains.Discord.Concat(Domains.Roblox)) == null, s[1] + " zaten hazır serviste");
            }
            Eq(Domains.Suggested.Length, Domains.Suggested.Select(s => s[1]).Distinct().Count());
        }

        static void Test_StuckEverywhereStartsOver()
        {
            var d = new Dialer(null);
            foreach (Strategy s in Strategy.All) { d.Stuck("a.com", s); d.Stuck("a.com", s); }
            Eq(Strategy.All[0], d.Preferred("a.com", "a.com"));
        }

        static void Test_Redirect()
        {
            var d = new[] { "ornek.com" };
            Eq("https://www.ornek.com/a?b", Engine.RedirectTarget("GET /a?b HTTP/1.1\r\nHost: www.ornek.com\r\n\r\n", d));
            Eq(null, Engine.RedirectTarget("GET / HTTP/1.1\r\nHost: baska.com\r\n\r\n", d));
            Eq(null, Engine.RedirectTarget("bozuk\r\n\r\n", d));
        }

        /// Uydurma sunucu: ClientHello'yu alır, 0x16 ile başlayan cevap verir, sonra gelen her şeyi yankılar.
        static void FakeServer(Socket l)
        {
            Task.Run(() =>
            {
                while (true)
                {
                    Socket c;
                    try { c = l.Accept(); } catch (Exception) { return; }
                    Task.Run(() =>
                    {
                        try
                        {
                            byte[] b = new byte[65536];
                            int n = 0;
                            ClientHello h;
                            while (ClientHello.TryParse(b, n, out h) == ParseState.NeedMore) { int k = c.Receive(b, n, b.Length - n, SocketFlags.None); if (k == 0) return; n += k; }
                            if (h == null) { c.Close(); return; }
                            byte[] hi = new byte[] { 0x16 }.Concat(Encoding.ASCII.GetBytes(h.Host)).ToArray();
                            c.Send(hi);
                            int from = h.Consumed;
                            while (true)
                            {
                                if (n > from) c.Send(b, from, n - from, SocketFlags.None);
                                from = 0;
                                n = c.Receive(b);
                                if (n == 0) { c.Shutdown(SocketShutdown.Send); return; }
                            }
                        }
                        catch (SocketException) { }
                    });
                }
            });
        }

        static byte[] ReadUntilEnd(Socket s)
        {
            var all = new List<byte>();
            byte[] b = new byte[65536];
            int n;
            s.ReceiveTimeout = 15000;
            try { while ((n = s.Receive(b)) > 0) all.AddRange(b.Take(n)); }
            catch (SocketException e) { if (e.SocketErrorCode == SocketError.TimedOut) throw; }
            return all.ToArray();
        }

        static void Test_EndToEnd()
        {
            var engine = new Engine(null);
            engine.Domains = new[] { "ornek.com" };
            IPAddress fake = IPAddress.Parse("127.87.99.1");
            engine.Lookup = h => Task.FromResult(new[] { fake });
            var servers = new List<Socket>();
            foreach (int port in new[] { 443, 8443 })
            {
                var l = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                l.Bind(new IPEndPoint(fake, port)); l.Listen(50);
                servers.Add(l);
                FakeServer(l);
            }
            engine.Start();
            try
            {
                foreach (int port in new[] { 443, 8443 })
                {
                    IPAddress local = engine.LocalAddress("www.ornek.com");
                    Ok(!local.Equals(engine.LocalAddress("ornek.com")), "her ad ayrı adres almalı");
                    Eq(local, engine.LocalAddress("www.ornek.com"));
                    var c = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    c.Connect(local, port);
                    byte[] raw = ClientHello.Build("www.ornek.com");
                    c.Send(raw, 0, 40, SocketFlags.None);
                    System.Threading.Thread.Sleep(50);
                    c.Send(raw, 40, raw.Length - 40, SocketFlags.None);
                    byte[] big = new byte[3000000];
                    new Random(1).NextBytes(big);
                    Task.Run(() => { c.Send(big); c.Shutdown(SocketShutdown.Send); });
                    byte[] got = ReadUntilEnd(c);
                    Eq("www.ornek.com", Encoding.ASCII.GetString(got, 1, 13));
                    Ok(got.Skip(14).SequenceEqual(big), "aktarılan veri bozuldu (" + got.Length + ")");
                }
                var bad = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                bad.Connect(engine.LocalAddress("ornek.com"), 443);
                bad.Send(ClientHello.Build("baska.com"));
                Eq(0, ReadUntilEnd(bad).Length);

                byte[] q = DnsMessage.BuildQuery("baska.com", 1, 9);
                Eq(5, DnsMessage.Parse(engine.MakeReply(q, DnsMessage.Parse(q, q.Length)).Result, q.Length).Rcode);
                q = DnsMessage.BuildQuery("ornek.com", DnsMessage.AAAA, 9);
                Eq(0, DnsMessage.Parse(engine.MakeReply(q, DnsMessage.Parse(q, q.Length)).Result, q.Length).Rcode);
            }
            finally { engine.Stop(); foreach (Socket s in servers) s.Close(); }
            engine.Start(); // durdurulup yeniden açılabilmeli
            engine.Stop();
        }

        // Ağ gerektirir; tests.exe --canli ile çalışır.
        static void Test_Live()
        {
            var engine = new Engine(null);
            var checker = new Checker(engine);
            string[] hosts = { "discord.com", "gateway.discord.gg", "updates.discord.com", "www.roblox.com", "wattpad.com", "example.com", "boyle-bir-site-yok-w5lf.com" };
            var jobs = hosts.Select(h => Task.Run(async () =>
            {
                CheckResult r = await checker.CheckAsync(h, h == "example.com" || h == "wattpad.com");
                string line = "       " + h + " -> " + r.Kind + " " + (r.Strategy == null ? "" : r.Strategy.Name) + " " + r.Ms + " ms | " + r.Message;
                if (r.Kind != CheckKind.CanOpen) return line;
                byte[] raw = ClientHello.Build(h); ClientHello hello; ClientHello.TryParse(raw, raw.Length, out hello);
                IPAddress ip = (await engine.Resolver.ResolveAsync(h)).Addresses[0];
                var tries = Strategy.All.Select(async s =>
                {
                    try { (await Dialer.TryAsync(s, ip, 443, hello, 4000)).Socket.Close(); return s.Name + "+"; } catch (Exception) { return s.Name + "-"; }
                });
                return line + "\n         " + string.Join(" ", await Task.WhenAll(tries));
            })).ToArray();
            foreach (var j in jobs) Console.WriteLine(j.Result);
        }
    }
}
