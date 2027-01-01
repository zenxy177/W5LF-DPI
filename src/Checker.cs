using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading.Tasks;

namespace W5lf
{
    public enum CheckKind { AlreadyOpen, CanOpen, Unreachable, Blocked, NotFound }

    public sealed class CheckResult
    {
        public CheckKind Kind;
        public string Message;
        public Strategy Strategy;
        public int Ms;
        public bool Verified; // sertifika TLS 1.2 ile doğrulandı
    }

    /// <summary>Bir sitenin neden açılmadığını ve açılıp açılamayacağını bulur.</summary>
    public sealed class Checker
    {
        enum Cert { Good, Bad, Unknown }

        readonly Engine engine;
        public Checker(Engine engine) { this.engine = engine; }

        /// <param name="normal">Programsız da açılıyor mu diye bakılsın mı?</param>
        public async Task<CheckResult> CheckAsync(string host, bool normal)
        {
            Resolver.Answer real;
            try { real = await engine.Resolver.ResolveAsync(host).ConfigureAwait(false); }
            catch (IOException e) { return Make(CheckKind.Unreachable, e.Message + " İnternet bağlantını denetle."); }
            if (real.Addresses.Length == 0 && !host.StartsWith("www.", StringComparison.Ordinal))
            {
                // Bazı sitelerin yalnızca www adresi vardır.
                string www = "www." + host;
                try { real = await engine.Resolver.ResolveAsync(www).ConfigureAwait(false); } catch (IOException) { }
                if (real.Addresses.Length > 0) host = www;
            }
            if (real.Addresses.Length == 0) return Make(CheckKind.NotFound, "Böyle bir site bulunamadı. Adresi denetle.");

            byte[] raw = ClientHello.Build(host);
            ClientHello hello;
            ClientHello.TryParse(raw, raw.Length, out hello);

            if (normal)
            {
                IPAddress sys = await SystemAddress(host).ConfigureAwait(false);
                if (sys != null && await Attempt(Strategy.Direct, sys, hello, host).ConfigureAwait(false) == Cert.Good)
                    return Make(CheckKind.AlreadyOpen, "Bu site zaten açılıyor, eklemene gerek yok.");
            }

            IPAddress ip = null;
            foreach (IPAddress a in real.Addresses.Take(3))
            {
                try { (await Dialer.ConnectAsync(a, 443, 4000).ConfigureAwait(false)).Close(); ip = a; break; }
                catch (UnreachableException) { }
            }
            if (ip == null) return Make(CheckKind.Unreachable, "Sunucuya ulaşılamıyor. IP adresi engelli ya da site kapalı; bu yöntemle açılmaz.");

            string root = W5lf.Domains.Match(host, engine.Domains) ?? host;
            Strategy pref = engine.Dialer.Preferred(host, root);
            DateTime began = DateTime.UtcNow;
            Dialed d = await Dialer.RaceAsync(engine.Dialer.Fixed != null ? new[] { pref } : new[] { pref }.Concat(Strategy.All.Where(s => s != pref)), ip, 443, hello).ConfigureAwait(false);
            if (d == null) return Make(CheckKind.Blocked, engine.Dialer.Fixed != null ? "Seçtiğin yöntem bu sitede işe yaramadı. Yöntemi Otomatik yap." : "Denenen yöntemlerin hiçbiri bu sitede işe yaramadı.");
            int ms = (int)(DateTime.UtcNow - began).TotalMilliseconds;
            d.Socket.Close();

            Cert cert = await Attempt(d.Strategy, ip, hello, host).ConfigureAwait(false);
            if (cert == Cert.Bad) return Make(CheckKind.Blocked, "Cevap gelen sunucunun sertifikası bu siteye ait değil; araya giriliyor olabilir.");
            engine.Dialer.Remember(host, root, d.Strategy);
            return new CheckResult
            {
                Kind = CheckKind.CanOpen,
                Strategy = d.Strategy,
                Ms = ms,
                Verified = cert == Cert.Good,
                Message = cert == Cert.Good ? "W5LF DPI bu siteyi açabiliyor." : "Site cevap veriyor, büyük olasılıkla açılır. Sertifikası bu denemede doğrulanamadı."
            };
        }

        static CheckResult Make(CheckKind k, string m) { return new CheckResult { Kind = k, Message = m }; }

        static async Task<IPAddress> SystemAddress(string host)
        {
            try
            {
                Task<IPAddress[]> t = Dns.GetHostAddressesAsync(host);
                if (await Task.WhenAny(t, Task.Delay(4000)).ConfigureAwait(false) != t) { Resolver.Forget(t); return null; }
                return (await t.ConfigureAwait(false)).FirstOrDefault(Net.IsPublic);
            }
            catch (SocketException) { return null; }
        }

        /// <summary>Tam TLS bağlantısı kurup sertifikayı doğrular.</summary>
        static async Task<Cert> Attempt(Strategy st, IPAddress ip, ClientHello hello, string host)
        {
            Socket s = null;
            bool bad = false;
            try
            {
                s = await Dialer.ConnectAsync(ip, 443, 4000).ConfigureAwait(false);
                using (var ssl = new SslStream(new SplitStream(s, st), false, (o, c, ch, errors) => { bad = errors != SslPolicyErrors.None; return !bad; }))
                {
                    Task t = ssl.AuthenticateAsClientAsync(host, null, SslProtocols.Tls12, false);
                    if (await Task.WhenAny(t, Task.Delay(5000)).ConfigureAwait(false) != t) { Resolver.Forget(t); return Cert.Unknown; }
                    await t.ConfigureAwait(false);
                    return Cert.Good;
                }
            }
            catch (Exception) { return bad ? Cert.Bad : Cert.Unknown; }
            finally { if (s != null) s.Close(); }
        }

        /// <summary>İlk yazmayı seçilen yöntemle bölen akış.</summary>
        sealed class SplitStream : NetworkStream
        {
            readonly Strategy strategy;
            bool sent;
            public SplitStream(Socket s, Strategy st) : base(s, true) { strategy = st; }

            bool Split(byte[] b, int offset, int count)
            {
                if (sent) return false;
                sent = true;
                byte[] d = new byte[count];
                Buffer.BlockCopy(b, offset, d, 0, count);
                ClientHello h;
                if (ClientHello.TryParse(d, count, out h) != ParseState.Ok || h.Host == null) return false;
                strategy.SendAsync(Socket, h).GetAwaiter().GetResult();
                return true;
            }

            public override void Write(byte[] b, int offset, int count) { if (!Split(b, offset, count)) base.Write(b, offset, count); }

            public override IAsyncResult BeginWrite(byte[] b, int offset, int count, AsyncCallback cb, object state)
            {
                return Split(b, offset, count) ? base.BeginWrite(new byte[0], 0, 0, cb, state) : base.BeginWrite(b, offset, count, cb, state);
            }
        }
    }
}
