using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;

namespace W5lf
{
    public static partial class Tests
    {
        static int failed;

        public static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            Engine.Block = 54; // kurulu programın adresleriyle çakışma
            Bridge.Port = 44397;
            System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
            if (args.Contains("--anahtar-yenileme")) { KeyUpdate(int.Parse(args[1])); return 0; }
            if (args.Contains("--deneme-hizmeti")) { FakeService(args); return 0; }
            int n = 0;
            foreach (MethodInfo m in typeof(Tests).GetMethods(BindingFlags.Static | BindingFlags.NonPublic))
            {
                if (!m.Name.StartsWith("Test_") || m.Name.StartsWith("Test_Live") != args.Contains("--canli")) continue;
                n++;
                try { m.Invoke(null, null); Console.WriteLine("  ok   " + m.Name); }
                catch (Exception e) { failed++; Console.WriteLine("  HATA " + m.Name + ": " + (e.InnerException ?? e)); }
            }
            Console.WriteLine(n + " test, " + failed + " hata");
            return failed;
        }

        static void Eq(object want, object got) { if (!Equals(want, got)) throw new Exception("beklenen <" + want + "> gelen <" + got + ">"); }
        static void Ok(bool v, string why) { if (!v) throw new Exception(why); }
        static void Throws<T>(Action a, string why) where T : Exception { try { a(); } catch (T) { return; } throw new Exception("hata bekleniyordu: " + why); }

        static void Test_Normalize()
        {
            Eq("ornek.com", Domains.Normalize(" https://www.Ornek.com/x?y=http://a "));
            Eq("discord.com", Domains.Normalize("DISCORD.COM"));
            Eq("iki.com", Domains.Normalize("IKI.com"));
            Eq("ornek.com.tr", Domains.Normalize("www.ornek.com.tr:443"));
            Eq("ornek.com", Domains.Normalize("*.ornek.com."));
            Eq("t.co", Domains.Normalize("t.co"));
            string idn = Domains.Normalize("https://çiçek.com/");
            Ok(idn.StartsWith("xn--") && idn.EndsWith(".com"), idn);
            foreach (string bad in new[] { "", null, "com", "com.tr", "co.uk", "1.2.3.4", "a b.com", "-a.com", "a..com", "router.local", "localhost", "http://", "a\n.com" })
            {
                string b = bad;
                Throws<FormatException>(delegate { Domains.Normalize(b); }, b);
            }
        }

        static void Test_Match()
        {
            Eq("discord.com", Domains.Match("cdn.discord.com", Domains.Discord));
            Eq("discord.com", Domains.Match("discord.com", Domains.Discord));
            Eq(null, Domains.Match("evildiscord.com", Domains.Discord));
            Eq(null, Domains.Match("discord.com.evil.net", Domains.Discord));
            Eq(null, Domains.Match(null, Domains.Discord));
        }

        static void Test_PublicIp()
        {
            foreach (string s in new[] { "10.1.1.1", "127.0.0.1", "192.168.1.1", "172.20.0.1", "169.254.1.1", "100.64.0.1", "0.0.0.0", "239.1.1.1" }) Ok(!Net.IsPublic(IPAddress.Parse(s)), s);
            foreach (string s in new[] { "1.1.1.1", "162.159.130.234", "172.32.0.1" }) Ok(Net.IsPublic(IPAddress.Parse(s)), s);
        }

        static ClientHello Hello(string host)
        {
            ClientHello h;
            byte[] raw = ClientHello.Build(host);
            Eq(ParseState.Ok, ClientHello.TryParse(raw, raw.Length, out h));
            return h;
        }

        static void Test_ClientHelloPartial()
        {
            byte[] raw = ClientHello.Build("gateway.discord.gg");
            ClientHello h;
            for (int i = 0; i < raw.Length; i++) Eq(ParseState.NeedMore, ClientHello.TryParse(raw, i, out h));
            Eq(ParseState.Ok, ClientHello.TryParse(raw, raw.Length, out h));
            Eq("gateway.discord.gg", h.Host);
            Eq("gateway.discord.gg", Encoding.ASCII.GetString(h.Body, h.SniOffset, h.SniLength));
            Eq(raw.Length, h.Consumed);
        }

        static void Test_ClientHelloTwoRecords()
        {
            byte[] b = Hello("www.roblox.com").Body;
            byte[] raw = ClientHello.Join(new byte[] { 0x16, 3, 1, 0, 50 }, b.Take(50).ToArray(),
                new byte[] { 0x16, 3, 1, (byte)((b.Length - 50) >> 8), (byte)(b.Length - 50) }, b.Skip(50).ToArray());
            ClientHello h;
            Eq(ParseState.Ok, ClientHello.TryParse(raw, raw.Length, out h));
            Eq("www.roblox.com", h.Host);
        }

        static void Test_ClientHelloGarbage()
        {
            var r = new Random(5);
            byte[] good = ClientHello.Build("discord.com");
            ClientHello h;
            for (int i = 0; i < 20000; i++)
            {
                byte[] x = (byte[])good.Clone();
                for (int k = 0; k < 4; k++) x[r.Next(x.Length)] = (byte)r.Next(256);
                ClientHello.TryParse(x, x.Length, out h);
            }
            byte[] http = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\n");
            Eq(ParseState.Invalid, ClientHello.TryParse(http, http.Length, out h));
        }

        static void Test_Dns()
        {
            byte[] q = DnsMessage.BuildQuery("cdn.Discord.com", DnsMessage.A, 77);
            DnsMessage m = DnsMessage.Parse(q, q.Length);
            Eq("cdn.discord.com", m.Name); Eq(1, m.Type); Eq(77, m.Id);
            byte[] r = DnsMessage.BuildReply(q, m, 0, IPAddress.Parse("127.87.53.10"), 10);
            int ttl;
            List<IPAddress> a = DnsMessage.ReadAddresses(r, r.Length, out ttl);
            Eq(1, a.Count); Eq("127.87.53.10", a[0].ToString()); Eq(10, ttl);
            byte[] empty = DnsMessage.BuildReply(q, m, 3, null, 0);
            Eq(3, DnsMessage.Parse(empty, empty.Length).Rcode);
        }

        static void Test_DnsLoop()
        {
            byte[] d = new byte[20];
            d[5] = 1; d[12] = 0xC0; d[13] = 12;
            Throws<InvalidDataException>(delegate { DnsMessage.Parse(d, d.Length); }, "döngü");
            var r = new Random(3);
            for (int i = 0; i < 20000; i++)
            {
                byte[] x = new byte[r.Next(0, 80)];
                r.NextBytes(x);
                if (x.Length > 5) { x[4] = 0; x[5] = 1; }
                int ttl;
                try { DnsMessage.ReadAddresses(x, x.Length, out ttl); } catch (InvalidDataException) { }
            }
        }
    }
}
