using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;

namespace W5lf
{
    public static partial class Tests
    {
        static byte[] Hex(string s)
        {
            s = s.Replace(" ", "");
            return Enumerable.Range(0, s.Length / 2).Select(i => Convert.ToByte(s.Substring(i * 2, 2), 16)).ToArray();
        }

        static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

        // RFC 8448 bölüm 3'teki değerler
        static void Test_KeySchedule()
        {
            var ks = new KeySchedule(false);
            byte[] early = ks.Hmac(new byte[32], new byte[32]);
            Eq("33ad0a1c607ec03b09e6cd9893680ce210adf300aa1f2660e1b22e10f170f92a", Hex(early));
            Eq("6f2615a108c702c5678f54fc9dbab69716c076189c48250cebeac3576c3611ba", Hex(ks.Derive(early, "derived", ks.Digest(new byte[0], 0))));
            byte[] s = Hex("b67b7d690cc16c4e75e54213cb2d37b4e9c912bcded9105d42befd59d391ad38"); // sunucu el sıkışma sırrı
            Eq("3fce516009c21727d0f2e4e86ee403bc", Hex(ks.Expand(s, "key", new byte[0], 16)));
            Eq("5d313eb2671276ee13000b30", Hex(ks.Expand(s, "iv", new byte[0], 12)));
        }

        // GCM belirtiminin 2 ve 4 numaralı örnekleri
        static void Test_AesGcm()
        {
            byte[] d = new byte[32];
            using (var a = new AesGcm(new byte[16])) a.Encrypt(new byte[12], new byte[0], d, 0, 16);
            Eq("0388dace60b6a392f328c2b971b2fe78ab6e47d42cec13bdf53a67b21257bddf", Hex(d));

            byte[] aad = Hex("feedfacedeadbeeffeedfacedeadbeefabaddad2"), nonce = Hex("cafebabefacedbaddecaf888");
            byte[] p = Hex("d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b39");
            byte[] buf = p.Concat(new byte[16]).ToArray();
            using (var a = new AesGcm(Hex("feffe9928665731c6d6a8f9467308308")))
            {
                a.Encrypt(nonce, aad, buf, 0, p.Length);
                Eq("5bc94fbc3221a5db94fae95ae7121a47", Hex(buf.Skip(p.Length).ToArray()));
                byte[] broken = (byte[])buf.Clone();
                broken[3] ^= 1;
                Ok(!a.Decrypt(nonce, aad, broken, 0, p.Length), "bozuk veri kabul edildi");
                Ok(a.Decrypt(nonce, aad, buf, 0, p.Length) && buf.Take(p.Length).SequenceEqual(p), "çözülemedi");
            }
        }

        static void Test_OfferIsSplittable()
        {
            var o = new Tls13Stream.Offer("stable.dl2.discordapp.net");
            ClientHello h;
            Eq(ParseState.Ok, ClientHello.TryParse(o.Record, o.Record.Length, out h));
            Eq("stable.dl2.discordapp.net", h.Host);
        }

        // Yerel openssl s_server ile: sunucu araya anahtar yenileme koyarken iki yönlü veri.
        static void KeyUpdate(int port)
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ReceiveTimeout = 8000 };
            s.Connect(IPAddress.Loopback, port);
            var offer = new Tls13Stream.Offer("localhost");
            s.Send(offer.Record);
            using (var tls = new Tls13Stream(new NetworkStream(s, true), offer, (c, h) => { }))
            {
                var r = new StreamReader(tls);
                for (int i = 0; i < 3; i++)
                {
                    Console.WriteLine("istemci aldı: " + r.ReadLine());
                    byte[] b = Encoding.ASCII.GetBytes("istemciden-" + i + "\n");
                    tls.Write(b, 0, b.Length);
                }
            }
        }

        static void Test_BridgeRoutes()
        {
            Eq("updates.discord.com", Bridge.Route("/distributions/app/manifests/latest?channel=stable").Host);
            Bridge.Target t = Bridge.Route("/paket/stable.dl2.discordapp.net/distro/app/x.distro");
            Eq("stable.dl2.discordapp.net", t.Host); Eq("/distro/app/x.distro", t.Path);
            foreach (string bad in new[] { "/", "/paket/evil.com/x", "/paket/evildl2.discordapp.net/x", "/paket/a@dl2.discordapp.net/x", "/paket/dl2.discordapp.net", "http://x/", "/distributions/\r\nX: y" })
                Eq(null, Bridge.Route(bad));
            string text = "{\"url\":\"https://stable.dl2.discordapp.net/distro/a\",\"b\":\"https://example.com/dl2.discordapp.net/\"}";
            Eq("{\"url\":\"" + Bridge.Url + "paket/stable.dl2.discordapp.net/distro/a\",\"b\":\"https://example.com/dl2.discordapp.net/\"}", Bridge.Rewrite(text));
        }

        static void Test_DiscordSettings()
        {
            string j = "{\n  \"A\": {\"x\": [1, 2.5]},\n  \"Ş\": \"ı\\\"{\"\n}", on = DiscordSettings.EditJson(j, true, false);
            Ok(on.Contains(Bridge.Url), on);
            Eq(null, DiscordSettings.EditJson(on, true, false));
            Eq(j, DiscordSettings.EditJson(on, false, false));
            Eq("{}", DiscordSettings.EditJson(DiscordSettings.EditJson("{}", true, false), false, false).Replace("\n", "").Replace(" ", ""));
            string last = "{\"A\":1,\"NEW_UPDATE_ENDPOINT\":\"" + Bridge.Url + "\"}";
            Eq("{\"A\":1}", DiscordSettings.EditJson(last, false, false));
            string other = "{\"NEW_UPDATE_ENDPOINT\":\"https://benim.adresim/\"}", emy = "{\"NEW_UPDATE_ENDPOINT\":\"http://127.0.0.1:44380/\"}";
            Eq(null, DiscordSettings.EditJson(other, true, true)); Eq(null, DiscordSettings.EditJson(other, false, true));
            Eq(null, DiscordSettings.EditJson(emy, true, false)); Ok(DiscordSettings.EditJson(emy, true, true) != null, "ölü EMYDPI köprüsü değişmeli");
            Eq(null, DiscordSettings.EditJson(emy, false, true));
            foreach (string broken in new[] { "", "[]", "{\"a\":", "null" }) Eq(null, DiscordSettings.EditJson(broken, true, true));

            string t = "phoenix_retry = \"requested\"\ndistribution = \"phoenix\"\n", ton = DiscordSettings.EditToml(t, true, false);
            Ok(ton.StartsWith("new_update_endpoint = \"" + Bridge.Url + "\"\n"), ton);
            Eq(null, DiscordSettings.EditToml(ton, true, false));
            Eq(t, DiscordSettings.EditToml(ton, false, false));
            Eq(null, DiscordSettings.EditToml(t, false, false));
            Eq(null, DiscordSettings.EditToml("new_update_endpoint = 'https://x/'\n", true, true));
            Eq(null, DiscordSettings.EditToml("[a]\nnew_update_endpoint = \"" + Bridge.Url + "\"\n", false, false));
        }

        // Ağ gerektirir: gerçek sunuculara TLS 1.3 ve yanlış sertifika/imza denemeleri. tests.exe --canli
        static void Test_LiveTls13()
        {
            var engine = new Engine(null);
            Func<string, string, Action<List<X509Certificate2>, string>, string> run = (to, name, check) =>
            {
                Socket s = Dialer.ConnectAsync(engine.Resolver.ResolveAsync(to).Result.Addresses[0], 443, 4000).Result;
                s.ReceiveTimeout = 8000;
                var offer = new Tls13Stream.Offer(name);
                s.Send(offer.Record);
                try
                {
                    using (var tls = new Tls13Stream(new NetworkStream(s, true), offer, check))
                    {
                        byte[] q = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: " + name + "\r\nUser-Agent: curl/8.0\r\nAccept: */*\r\nConnection: close\r\n\r\n");
                        tls.Write(q, 0, q.Length);
                        return new StreamReader(tls).ReadLine();
                    }
                }
                catch (IOException e) { return e.Message; }
                finally { s.Close(); }
            };
            var other = new List<X509Certificate2>();
            run("www.cloudflare.com", "www.cloudflare.com", (c, h) => other.AddRange(c));
            var jobs = new Dictionary<string, Task<string>>();
            foreach (string h in new[] { "updates.discord.com", "stable.dl2.discordapp.net", "www.google.com", "www.microsoft.com", "github.com" })
            {
                string host = h;
                jobs[h] = Task.Run(() => run(host, host, null));
            }
            jobs["yanlış ad"] = Task.Run(() => run("updates.discord.com", "updates.discord.com", (c, h) => Tls13Stream.CheckChain(c, "stable.dl2.discordapp.net")));
            jobs["yanlış anahtar"] = Task.Run(() => run("updates.discord.com", "updates.discord.com", (c, h) => { c.Clear(); c.AddRange(other); }));
            foreach (var j in jobs) Console.WriteLine("       " + j.Key + " -> " + j.Value.Result);
            foreach (var j in jobs) Ok(j.Value.Result.StartsWith(j.Key.StartsWith("yanlış") ? "TLS: " : "HTTP/1.1 "), j.Key + ": " + j.Value.Result);
        }
    }
}
