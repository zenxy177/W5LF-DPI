using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace W5lf
{
    /// <summary>
    /// Discord güncelleme köprüsü. Güncelleyici TLS 1.2 kullanır; bazı hatlar onu sunucunun sertifikasını görünce keser.
    /// Köprü aynı dosyaları TLS 1.3 ile indirip 127.0.0.1 üzerinden verir. Yalnızca Discord'un güncelleme sunucularına gider.
    /// </summary>
    public sealed class Bridge
    {
        public static int Port = 44387;
        public static string Url { get { return "http://127.0.0.1:" + Port + "/"; } }
        const string UpdateHost = "updates.discord.com", PackageSuffix = "dl2.discordapp.net";
        const int MaxManifest = 16 * 1024 * 1024;
        static readonly string[] RequestHeaders = { "user-agent", "accept", "range", "if-range" };
        static readonly string[] ResponseHeaders = { "content-type", "content-range", "accept-ranges", "etag", "last-modified", "cache-control", "content-length", "transfer-encoding" };

        readonly Engine engine;
        readonly SemaphoreSlim slots = new SemaphoreSlim(48);
        readonly HashSet<Socket> open = new HashSet<Socket>();
        Socket listener;
        volatile bool running;

        public Bridge(Engine engine) { this.engine = engine; }
        public bool Running { get { return running; } }

        public void Start()
        {
            lock (open)
            {
                if (running) return;
                var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
                try { s.Bind(new IPEndPoint(IPAddress.Loopback, Port)); s.Listen(64); }
                catch (SocketException) { s.Close(); throw new IOException("Güncelleme köprüsü açılamadı: " + Port + " numaralı port dolu."); }
                listener = s;
                running = true;
                Resolver.Forget(AcceptLoop(s));
            }
        }

        public void Stop()
        {
            lock (open)
            {
                if (!running) return;
                running = false;
                listener.Close();
                foreach (Socket s in open) s.Close();
                open.Clear();
            }
        }

        async Task AcceptLoop(Socket l)
        {
            while (running)
            {
                await slots.WaitAsync().ConfigureAwait(false);
                Socket c = null;
                try { c = await Task<Socket>.Factory.FromAsync(l.BeginAccept(null, null), l.EndAccept).ConfigureAwait(false); }
                catch (ObjectDisposedException) { }
                catch (SocketException) { }
                if (c == null) { slots.Release(); if (running) continue; return; }
                Resolver.Forget(Task.Factory.StartNew(() => Serve(c), TaskCreationOptions.LongRunning));
            }
        }

        public sealed class Target { public string Host, Path; public bool Manifest { get { return Host == UpdateHost; } } }

        static bool IsPackageHost(string h) { return Domains.IsHostName(h) && (h == PackageSuffix || h.EndsWith("." + PackageSuffix, StringComparison.Ordinal)); }

        /// <summary>İstenen yolu izinli sunuculardan birine çevirir, yoksa null.</summary>
        public static Target Route(string path)
        {
            foreach (char c in path) if (c < 33 || c > 126) return null;
            if (path.StartsWith("/distributions/", StringComparison.Ordinal)) return new Target { Host = UpdateHost, Path = path };
            if (!path.StartsWith("/paket/", StringComparison.Ordinal)) return null;
            int slash = path.IndexOf('/', 7);
            if (slash < 0) return null;
            string host = path.Substring(7, slash - 7);
            return IsPackageHost(host) ? new Target { Host = host, Path = path.Substring(slash) } : null;
        }

        /// <summary>Listedeki paket adreslerini köprüye çevirir; başka adreslere dokunmaz.</summary>
        public static string Rewrite(string text)
        {
            return System.Text.RegularExpressions.Regex.Replace(text, @"https://([a-z0-9.-]+)/", m =>
                IsPackageHost(m.Groups[1].Value) ? Url + "paket/" + m.Groups[1].Value + "/" : m.Value);
        }

        // ---- İstek ----

        sealed class Head
        {
            public string First;
            public List<KeyValuePair<string, string>> Headers = new List<KeyValuePair<string, string>>();
            public string this[string name] { get { return Headers.Where(h => h.Key == name).Select(h => h.Value).FirstOrDefault(); } }
        }

        static Head ReadHead(Stream s)
        {
            var b = new StringBuilder();
            while (b.Length < 4 || b.ToString(b.Length - 4, 4) != "\r\n\r\n")
            {
                int c = s.ReadByte();
                if (c < 0) { if (b.Length == 0) return null; throw new IOException("HTTP başlığı eksik"); }
                if (b.Length > 32768) throw new IOException("HTTP başlığı çok uzun");
                b.Append((char)c);
            }
            string[] lines = b.ToString().Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) throw new IOException("HTTP başlığı boş");
            var h = new Head { First = lines[0] };
            foreach (string line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                if (colon > 0) h.Headers.Add(new KeyValuePair<string, string>(line.Substring(0, colon).ToLowerInvariant(), line.Substring(colon + 1).Trim()));
            }
            return h;
        }

        static void Reply(Stream s, string status)
        {
            byte[] b = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            s.Write(b, 0, b.Length);
        }

        void Serve(Socket client)
        {
            bool started = false;
            try
            {
                lock (open) { if (!running) { client.Close(); return; } open.Add(client); }
                client.NoDelay = true;
                client.ReceiveTimeout = client.SendTimeout = 30000;
                using (var cs = new BufferedStream(new NetworkStream(client, false), 65536))
                {
                    Head q = ReadHead(cs);
                    if (q == null) return;
                    string[] first = q.First.Split(' ');
                    // Host denetimi, tarayıcıdaki bir sayfanın kendi adını 127.0.0.1'e çevirip köprüyü kullanmasını önler.
                    if (first.Length != 3 || (first[0] != "GET" && first[0] != "HEAD") || q["host"] != "127.0.0.1:" + Port) { Reply(cs, "400 Bad Request"); cs.Flush(); return; }
                    Target t = Route(first[1]);
                    if (t == null) { Log.Write("Köprü: izin verilmeyen istek reddedildi."); Reply(cs, "404 Not Found"); cs.Flush(); return; }
                    try { Forward(cs, first[0], t, q, ref started); cs.Flush(); }
                    catch (Exception e)
                    {
                        if (running) Log.Write("Köprü: " + t.Host + ": " + e.Message);
                        if (started) Abort(client); // yarım dosya tam sanılmasın
                        else { Reply(cs, "502 Bad Gateway"); cs.Flush(); }
                    }
                }
                try { client.Shutdown(SocketShutdown.Send); } catch (SocketException) { } catch (ObjectDisposedException) { }
            }
            catch (Exception) { } // istemci vazgeçti
            finally
            {
                lock (open) open.Remove(client);
                client.Close();
                slots.Release();
            }
        }

        static void Abort(Socket s)
        {
            try { s.LingerState = new LingerOption(true, 0); } catch (SocketException) { } catch (ObjectDisposedException) { }
            s.Close();
        }

        /// <summary>Discord sunucusuna doğrulanmış TLS 1.3 bağlantısı açar.</summary>
        Stream Connect(string host)
        {
            IPAddress[] ips = engine.Resolver.ResolveAsync(host).GetAwaiter().GetResult().Addresses;
            if (ips.Length == 0) throw new IOException("adres bulunamadı");
            var offer = new Tls13Stream.Offer(host);
            ClientHello hello;
            ClientHello.TryParse(offer.Record, offer.Record.Length, out hello);
            Dialed d = engine.Dialer.DialAsync(host, Domains.Match(host, Domains.Discord), ips, 443, hello).GetAwaiter().GetResult();
            d.Socket.ReceiveTimeout = d.Socket.SendTimeout = 30000;
            try { return new Tls13Stream(new PrefixStream(d.FirstBytes, new NetworkStream(d.Socket, true)), offer); }
            catch { d.Socket.Close(); throw; }
        }

        void Forward(Stream client, string method, Target t, Head q, ref bool started)
        {
            using (var up = new BufferedStream(Connect(t.Host), 65536))
            {
                var req = new StringBuilder(method + " " + t.Path + " HTTP/1.1\r\nHost: " + t.Host + "\r\nConnection: close\r\nAccept-Encoding: identity\r\n");
                foreach (var h in q.Headers.Where(h => RequestHeaders.Contains(h.Key) && !(t.Manifest && h.Key.Contains("range")))) req.Append(h.Key + ": " + h.Value + "\r\n");
                byte[] b = Encoding.GetEncoding(28591).GetBytes(req + "\r\n");
                up.Write(b, 0, b.Length);
                up.Flush();

                Head r = ReadHead(up);
                string[] first = r == null ? new string[0] : r.First.Split(new[] { ' ' }, 3);
                int status;
                if (first.Length < 2 || !first[0].StartsWith("HTTP/1.", StringComparison.Ordinal) || !int.TryParse(first[1], out status) || status < 200) throw new IOException("sunucudan geçersiz cevap");
                bool chunked = (r["transfer-encoding"] ?? "").ToLowerInvariant() == "chunked";
                long length;
                if (!long.TryParse(r["content-length"], out length) || length < 0) length = -1;
                if (chunked) length = -1;
                bool noBody = method == "HEAD" || status == 204 || status == 304;

                byte[] whole = null;
                if (t.Manifest && !noBody)
                {
                    var m = new MemoryStream();
                    CopyBody(up, m, chunked, length, MaxManifest);
                    whole = Encoding.UTF8.GetBytes(Rewrite(Encoding.UTF8.GetString(m.ToArray())));
                }

                var head = new StringBuilder("HTTP/1.1 " + status + " " + (first.Length > 2 ? first[2] : "") + "\r\nConnection: close\r\n");
                foreach (var h in r.Headers.Where(h => ResponseHeaders.Contains(h.Key)))
                {
                    if (h.Key == "transfer-encoding" || (h.Key == "content-length" && (t.Manifest || chunked))) continue;
                    head.Append(h.Key + ": " + h.Value + "\r\n");
                }
                if (r["location"] != null) head.Append("location: " + Rewrite(r["location"]) + "\r\n");
                if (whole != null) head.Append("content-length: " + whole.Length + "\r\n");
                else if (chunked && !noBody) head.Append("transfer-encoding: chunked\r\n");
                b = Encoding.GetEncoding(28591).GetBytes(head + "\r\n");
                started = true;
                client.Write(b, 0, b.Length);
                if (whole != null) client.Write(whole, 0, whole.Length);
                else if (!noBody)
                {
                    if (chunked)
                    {
                        var o = new ChunkWriter(client);
                        CopyBody(up, o, true, -1, long.MaxValue);
                        o.End();
                    }
                    else CopyBody(up, client, false, length, long.MaxValue);
                }
                Log.Write("Köprü: " + (t.Manifest ? "güncelleme listesi" : t.Path.Substring(t.Path.IndexOf("/distro/", StringComparison.Ordinal) + 1)) + " · cevap " + status);
            }
        }

        static void CopyBody(Stream from, Stream to, bool chunked, long length, long max)
        {
            byte[] buf = new byte[65536];
            long total = 0;
            while (true)
            {
                long left = length;
                if (chunked)
                {
                    string line = ReadLine(from);
                    int semi = line.IndexOf(';');
                    if (!long.TryParse(semi < 0 ? line : line.Substring(0, semi), System.Globalization.NumberStyles.AllowHexSpecifier, null, out left) || left < 0) throw new IOException("parça boyutu bozuk");
                    if (left == 0) { while (ReadLine(from).Length > 0) { } return; }
                }
                while (left != 0)
                {
                    int n = from.Read(buf, 0, left < 0 ? buf.Length : (int)Math.Min(buf.Length, left));
                    if (n == 0) { if (left < 0) return; throw new IOException("dosya yarım geldi"); }
                    total += n;
                    if (total > max) throw new IOException("cevap çok büyük");
                    to.Write(buf, 0, n);
                    if (left > 0) left -= n;
                }
                if (!chunked) return;
                if (ReadLine(from).Length != 0) throw new IOException("parça sonu bozuk");
            }
        }

        static string ReadLine(Stream s)
        {
            var b = new StringBuilder();
            while (true)
            {
                int c = s.ReadByte();
                if (c < 0 || b.Length > 8192) throw new IOException("satır eksik");
                if (c == '\n') return b.ToString().TrimEnd('\r');
                b.Append((char)c);
            }
        }

        /// <summary>Köprünün baştan sona çalıştığını güncelleme listesini isteyerek dener.</summary>
        public static void SelfTest()
        {
            var r = (HttpWebRequest)WebRequest.Create(Url + "distributions/app/manifests/latest?channel=stable&platform=win&arch=x64");
            r.Proxy = null;
            r.Timeout = r.ReadWriteTimeout = 20000;
            using (WebResponse w = r.GetResponse())
            using (var s = new StreamReader(w.GetResponseStream(), Encoding.UTF8))
                if (s.ReadToEnd().IndexOf(Url + "paket/", StringComparison.Ordinal) < 0) throw new IOException("güncelleme listesi beklenen biçimde değil");
        }

        sealed class ChunkWriter : MemoryStream
        {
            readonly Stream to;
            public ChunkWriter(Stream to) { this.to = to; }
            void Text(string s) { byte[] b = Encoding.ASCII.GetBytes(s); to.Write(b, 0, b.Length); }
            public override void Write(byte[] b, int offset, int count)
            {
                if (count == 0) return;
                Text(count.ToString("x") + "\r\n");
                to.Write(b, offset, count);
                Text("\r\n");
            }
            public void End() { Text("0\r\n\r\n"); }
        }
    }

    /// <summary>Önceden okunmuş baytları akışın başına ekler.</summary>
    public sealed class PrefixStream : Stream
    {
        readonly byte[] prefix; readonly Stream inner; int pos;
        public PrefixStream(byte[] prefix, Stream inner) { this.prefix = prefix; this.inner = inner; }
        public override int Read(byte[] b, int offset, int count)
        {
            if (pos == prefix.Length) return inner.Read(b, offset, count);
            int n = Math.Min(count, prefix.Length - pos);
            Buffer.BlockCopy(prefix, pos, b, offset, n);
            pos += n;
            return n;
        }
        public override void Write(byte[] b, int offset, int count) { inner.Write(b, offset, count); }
        protected override void Dispose(bool d) { if (d) inner.Dispose(); base.Dispose(d); }
        public override bool CanRead { get { return true; } }
        public override bool CanWrite { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } }
        public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
        public override void Flush() { inner.Flush(); }
        public override long Seek(long o, SeekOrigin s) { throw new NotSupportedException(); }
        public override void SetLength(long v) { throw new NotSupportedException(); }
    }
}
