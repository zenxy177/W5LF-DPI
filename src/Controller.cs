using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace W5lf
{
    /// <summary>Ayar, motor ve kuralları birlikte yürütür; panelden gelen komutları uygular.</summary>
    public sealed class Controller
    {
        [DllImport("kernel32.dll")]
        static extern ulong GetTickCount64();

        readonly object gate = new object();
        readonly string file;
        readonly IRules rules;
        readonly Config config;
        public readonly Engine Engine;
        readonly Checker checker;
        readonly Bridge bridge;
        readonly Updater updater;
        Timer updateTimer;
        readonly Timer tuneTimer;
        string bridgeError = "";
        HashSet<string> conflicts = new HashSet<string>();
        string error = "", rivals = "", siteHolder = "";
        DateTime rivalsAt;
        Timer timer;
        bool stopped;
        readonly System.Diagnostics.Stopwatch sinceStart = System.Diagnostics.Stopwatch.StartNew();

        public Controller(string dataDir, IRules rules)
        {
            this.rules = rules;
            file = Path.Combine(dataDir, "ayarlar.txt");
            config = Config.Load(file);
            Engine = new Engine(dataDir);
            checker = new Checker(Engine);
            bridge = new Bridge(Engine);
            updater = new Updater(dataDir);
            Engine.Dialer.Fixed = Strategy.Find(config.Method);
            tuneTimer = new Timer(x => Tune(), null, Timeout.Infinite, Timeout.Infinite);
        }

        public void Start()
        {
            lock (gate)
            {
                if (stopped) return; // açılırken durdurulduysa yeniden başlatma
                // Beklenmedik kapanmadan kalan kural, motor hazır olana kadar siteleri kilitlemesin.
                Safe(rules.Remove);
                long boot = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds - (long)(GetTickCount64() / 1000);
                if (Math.Abs(boot - config.BootTime) > 120)
                {
                    if (!config.AutoStart && config.BootTime != 0) config.Enabled = false;
                    config.BootTime = boot;
                    Save();
                }
                Apply();
            }
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            TuneSoon(500);
            // Sonradan kapanan/açılan başka DPI programlarını ve geçici hataları yakalar.
            // Hata varsa (ör. güncellemede eski süreç portu henüz bırakmadıysa) çabuk yeniden dener.
            timer = new Timer(x =>
            {
                lock (gate)
                {
                    if (stopped) return;
                    Apply();
                    timer.Change(NextCheck(), Timeout.Infinite);
                }
            }, null, Timeout.Infinite, Timeout.Infinite);
            lock (gate) if (!stopped) timer.Change(NextCheck(), Timeout.Infinite);
        }

        /// <summary>Açılıştan kısa süre sonra, ardından 12 saatte bir yeni sürüme bakar. Yalnızca hizmette çağrılır.</summary>
        public void WatchUpdates()
        {
            updater.Clean();
            updateTimer = new Timer(x => Resolver.Forget(updater.CheckAsync()), null, TimeSpan.FromSeconds(45), TimeSpan.FromHours(12));
        }

        void OnNetworkChanged(object sender, EventArgs e)
        {
            lock (gate)
            {
                if (stopped) return;
                Engine.Dialer.NetworkChanged();
                TuneSoon(4000); // olay art arda gelir, sonuncusundan sonra bir kez çalışır
            }
        }

        // Güncellemeden hemen sonra port birkaç yüz ms içinde boşalır; ilk 10 saniye sık dene ki kesinti kısa sürsün.
        int NextCheck() { return error == "" ? 30000 : sinceStart.ElapsedMilliseconds < 10000 ? 200 : 2000; }

        void TuneSoon(int ms) { if (!stopped) tuneTimer.Change(ms, Timeout.Infinite); }

        void Tune()
        {
            string[] active;
            lock (gate)
            {
                if (stopped || !Engine.Running || Engine.Dialer.Fixed != null) return;
                active = Engine.Domains;
            }
            var hosts = new[] { "discord.com", "gateway.discord.gg", "cdn.discordapp.com", "www.roblox.com" }.Where(h => Domains.Match(h, active) != null)
                .Concat(active.Where(config.Sites.ToArray().Contains).Take(20));
            Resolver.Forget(Engine.TuneAsync(hosts.ToArray()));
        }

        async System.Threading.Tasks.Task Update()
        {
            string f = await updater.DownloadAsync().ConfigureAwait(false);
            if (f != null) Updater.Launch(f);
        }

        public void Stop()
        {
            lock (gate)
            {
                if (stopped) return;
                stopped = true;
                System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
                tuneTimer.Dispose();
                if (updateTimer != null) updateTimer.Dispose();
                if (timer != null) timer.Dispose();
                Safe(rules.Remove);
                bridge.Stop();
                Engine.Stop();
            }
        }

        /// <summary>Hızlı Başlatma bilgisayarı gerçekte kapatmaz; "ben başlatırım" için oturum kapanışı esas alınır.</summary>
        public void LoggedOff()
        {
            lock (gate)
            {
                if (stopped || config.AutoStart || !config.Enabled) return;
                config.Enabled = false;
                Save();
                Apply();
            }
        }

        void Save()
        {
            try { config.Save(file); }
            catch (IOException e) { Log.Write("Ayarlar kaydedilemedi: " + e.Message); }
            catch (UnauthorizedAccessException e) { Log.Write("Ayarlar kaydedilemedi: " + e.Message); }
        }

        void Safe(Action a)
        {
            try { a(); }
            catch (Exception e) { error = e.Message; Log.Write("Hata: " + e.Message); }
        }

        void Apply()
        {
            ApplyBridge();
            string before = error;
            error = "";
            try
            {
                conflicts = rules.Conflicts(Domains.Discord.Concat(Domains.Roblox).Concat(config.Sites));
                if (!config.Enabled)
                {
                    rules.Remove();
                    Engine.Stop();
                    return;
                }
                string[] active = Active();
                Engine.Domains = active;
                bool was = Engine.Running;
                Engine.Start();
                rules.Apply(active);
                if (!was) Log.Write("W5LF DPI başladı.");
            }
            catch (Exception e)
            {
                error = e.Message;
                if (error != before) Log.Write("Hata: " + e.Message);
                try { rules.Remove(); } catch (Exception) { }
                Engine.Stop();
            }
        }

        // Köprü, program kapalıyken de açık kalır: Discord'un ayarı ona bakarken susarsa Discord açılamaz.
        void ApplyBridge()
        {
            string before = bridgeError;
            bridgeError = "";
            try { if (config.Bridge) bridge.Start(); else bridge.Stop(); }
            catch (IOException e)
            {
                bridgeError = e.Message;
                if (before != bridgeError) Log.Write("Hata: " + e.Message);
            }
        }

        string[] Active()
        {
            var list = new List<string>();
            if (config.Discord && !Domains.Discord.Any(conflicts.Contains)) list.AddRange(Domains.Discord);
            if (config.Roblox && !Domains.Roblox.Any(conflicts.Contains)) list.AddRange(Domains.Roblox);
            list.AddRange(config.Sites.Where(s => !conflicts.Contains(s) && !list.Contains(s)));
            return list.ToArray();
        }

        // Panel 4 saniyede bir sorar; süreç listesi en çok 3 saniyede bir okunur.
        void LookForRivals()
        {
            if ((DateTime.UtcNow - rivalsAt).TotalSeconds < 3) return;
            rivalsAt = DateTime.UtcNow;
            try
            {
                rivals = string.Join(", ", Rivals.Running());
                siteHolder = conflicts.Count > 0 ? Rivals.SiteHolder() ?? "" : "";
            }
            catch (Exception e) { rivals = siteHolder = ""; Log.Write("Diğer programlara bakılamadı: " + e.Message); }
        }

        string Status()
        {
            lock (gate)
            {
                LookForRivals();
                var b = new StringBuilder("TAMAM\n");
                Action<string, string> add = (k, v) => b.Append(k).Append('\t').Append(v.Replace('\n', ' ').Replace('\r', ' ')).Append('\n');
                add("acik", config.Enabled ? "1" : "0");
                add("calisiyor", Engine.Running ? "1" : "0");
                add("discord", config.Discord ? "1" : "0");
                add("roblox", config.Roblox ? "1" : "0");
                add("otomatik", config.AutoStart ? "1" : "0");
                add("discord-cakisma", Domains.Discord.Any(conflicts.Contains) ? "1" : "0");
                add("roblox-cakisma", Domains.Roblox.Any(conflicts.Contains) ? "1" : "0");
                add("rakip", rivals);
                add("cakisma-sahibi", siteHolder);
                add("kopru", config.Bridge ? "1" : "0");
                add("kopru-calisiyor", bridge.Running ? "1" : "0");
                add("kopru-hata", bridgeError);
                add("hata", error);
                add("yontem", config.Method);
                add("yontem-simdi", Engine.Dialer.Current);
                add("surum", Updater.Current.ToString());
                Updater.Release next = updater.Available;
                add("yeni-surum", next == null ? "" : next.Version.ToString());
                add("guncelleme", updater.State);
                foreach (string s in config.Sites) add("site", s + "\t" + (conflicts.Contains(s) ? "1" : "0"));
                return b.ToString();
            }
        }

        /// <summary>Cevabın ilk satırı TAMAM veya HATA'dır.</summary>
        public string Execute(string line)
        {
            string[] p = line.Split('\t');
            string arg = p.Length > 1 ? p[1] : "";
            try
            {
                switch (p[0])
                {
                    case "DURUM": return Status();
                    case "YENILE": lock (gate) { Apply(); return Status(); }
                    case "AC": return Change(() => { config.Enabled = true; TuneSoon(3000); });
                    case "KAPAT": return Change(() => config.Enabled = false);
                    case "DISCORD": return Change(() => config.Discord = arg == "1");
                    case "ROBLOX": return Change(() => config.Roblox = arg == "1");
                    case "OTOMATIK": return Change(() => config.AutoStart = arg == "1");
                    case "YONTEM":
                        if (arg != "" && Strategy.Find(arg) == null) throw new FormatException("Böyle bir yöntem yok.");
                        return Change(() => { config.Method = arg; Engine.Dialer.Fixed = Strategy.Find(arg); TuneSoon(1000); });
                    case "KOPRU": return Change(() => config.Bridge = arg == "1");
                    case "EKLE": return Change(() => Add(Domains.Normalize(arg)));
                    case "SIL": return Change(() => config.Sites.Remove(arg));
                    case "DENETLE": return Check(Domains.Normalize(arg));
                    case "GUNCELLEME-BAK": updater.CheckAsync().GetAwaiter().GetResult(); return Status();
                    case "GUNCELLE": Resolver.Forget(Update()); return Status();
                    case "TEST": return Test();
                    case "GUNLUK": return "TAMAM\n" + Log.Tail(300);
                    default: return "HATA\nBilinmeyen komut.";
                }
            }
            catch (FormatException e) { return "HATA\n" + e.Message; }
        }

        string Change(Action a)
        {
            lock (gate)
            {
                if (stopped) return "HATA\nHizmet kapanıyor.";
                a();
                Save();
                Apply();
                return Status();
            }
        }

        void Add(string site)
        {
            string covered = Domains.Match(site, Domains.Discord.Concat(Domains.Roblox).Concat(config.Sites));
            if (covered != null) throw new FormatException(covered == site ? site + " zaten listede." : site + " zaten " + covered + " ile birlikte kapsanıyor.");
            if (config.Sites.Count >= Config.MaxSites) throw new FormatException("En fazla " + Config.MaxSites + " site eklenebilir.");
            config.Sites.RemoveAll(s => Domains.Match(s, new[] { site }) != null); // yeni ad eskileri kapsıyor
            config.Sites.Add(site);
        }

        string Check(string site)
        {
            CheckResult r = checker.CheckAsync(site, Domains.Match(site, Engine.Domains) == null).GetAwaiter().GetResult();
            return "TAMAM\n" + Line(site, r);
        }

        static string Line(string site, CheckResult r)
        {
            return r.Kind + "\t" + site + "\t" + r.Message + "\t" + (r.Strategy == null ? "" : r.Strategy.Name) + "\t" + r.Ms;
        }

        string Test()
        {
            string[] hosts;
            lock (gate)
                hosts = (config.Discord ? new[] { "discord.com", "gateway.discord.gg", "updates.discord.com" } : new string[0])
                    .Concat(config.Roblox ? new[] { "www.roblox.com", "clientsettingscdn.roblox.com" } : new string[0])
                    .Concat(config.Sites.Take(20)).ToArray();
            Engine.Dialer.Forget(); // yöntem sıfırdan bulunsun
            var jobs = hosts.Select(h => checker.CheckAsync(h, false)).ToArray();
            System.Threading.Tasks.Task.WaitAll(jobs);
            var lines = hosts.Select((h, i) => Line(h, jobs[i].Result)).ToList();
            int update = Array.IndexOf(hosts, "updates.discord.com");
            if (bridge.Running)
            {
                DateTime began = DateTime.UtcNow;
                try { Bridge.SelfTest(); lines.Add("CanOpen\tGüncelleme köprüsü\t\tTLS 1.3\t" + (int)(DateTime.UtcNow - began).TotalMilliseconds); }
                catch (Exception e) { lines.Add("Blocked\tGüncelleme köprüsü\t" + e.Message + "\t\t0"); }
            }
            else if (update >= 0 && jobs[update].Result.Kind == CheckKind.CanOpen && !jobs[update].Result.Verified)
                lines.Add("Blocked\tDiscord güncellemesi\tBu hat güncelleyicinin bağlantısını kesiyor olabilir. Güncelleme köprüsünü aç.\t\t0");
            return "TAMAM\n" + string.Join("\n", lines);
        }
    }
}
