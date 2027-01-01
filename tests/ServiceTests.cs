using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace W5lf
{
    public static partial class Tests
    {
        sealed class FakeRules : IRules
        {
            public string[] Now = { "kalinti.com" };
            public HashSet<string> Taken = new HashSet<string>();
            public void Apply(string[] d) { Now = d; }
            public void Remove() { Now = null; }
            public HashSet<string> Conflicts(IEnumerable<string> d) { return new HashSet<string>(d.Where(Taken.Contains)); }
        }

        /// Paneli ve motoru kurulum yapmadan denemek için; Windows kurallarına dokunmaz. --sure saniye sonra kapanır.
        static void FakeService(string[] args)
        {
            string dir = Path.Combine(Path.GetTempPath(), "w5lf-deneme-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            Log.FilePath = Path.Combine(dir, "gunluk.txt");
            var rules = new FakeRules();
            if (args.Contains("--cakisma")) { rules.Taken.Add("discord.com"); rules.Taken.Add("roblox.com"); }
            if (args.Contains("--rakip")) Rivals.ProcessNames = () => new[] { "explorer", "goodbyedpi", "winws", "winws2" };
            var c = new Controller(dir, rules);
            var pipe = new PipeServer("W5LF.DENEME", null, c.Execute);
            c.Start(); pipe.Start();
            if (args.Contains("--kopru")) c.Execute("KOPRU\t1");
            c.Execute("EKLE\twattpad.com"); c.Execute("EKLE\texample.com");
            int at = Array.IndexOf(args, "--sure");
            System.Threading.Thread.Sleep(1000 * (at < 0 ? 50 : int.Parse(args[at + 1])));
            Console.WriteLine(Log.Tail(40));
            pipe.Stop(); c.Stop(); Directory.Delete(dir, true);
        }

        static void Test_RivalNames()
        {
            Func<string[]> old = Rivals.ProcessNames;
            try
            {
                Rivals.ProcessNames = () => new[] { "explorer", "WINWS", "winws2", "GoodbyeDPI", "warp-svc", "W5LF DPI" };
                Eq("GoodbyeDPI, zapret", string.Join(", ", Rivals.Running()));
                Rivals.ProcessNames = () => new[] { "explorer", "chrome" };
                Eq(0, Rivals.Running().Length);
            }
            finally { Rivals.ProcessNames = old; }
            Ok(Rivals.ProcessNames().Length > 5, "gerçek süreç listesi okunmalı");
        }

        static void Test_PortHolder()
        {
            var at = System.Net.IPAddress.Parse("127.87.99.5");
            int port = 20000 + new Random().Next(20000);
            Eq(null, Rivals.Holder(false, port, at));
            foreach (bool udp in new[] { false, true })
            {
                string make = udp ? "$s=New-Object Net.Sockets.UdpClient (New-Object Net.IPEndPoint ([Net.IPAddress]'127.87.99.5'),PORT)"
                    : "$s=New-Object Net.Sockets.TcpListener ([Net.IPAddress]'127.87.99.5'),PORT; $s.Start()";
                using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe",
                    "-NoProfile -Command \"" + make.Replace("PORT", port.ToString()) + "; 'hazir'; Start-Sleep 20\"") { UseShellExecute = false, RedirectStandardOutput = true }))
                {
                    try
                    {
                        Eq("hazir", p.StandardOutput.ReadLine());
                        Eq("powershell", Rivals.Holder(udp, port, at));
                        Eq(null, Rivals.Holder(udp, port, System.Net.IPAddress.Parse("127.87.99.6")));
                    }
                    finally { p.Kill(); p.WaitForExit(); }
                }
            }
        }

        static void Test_RetryWhenPortBusy()
        {
            string dir = Path.Combine(Path.GetTempPath(), "w5lf-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var busy = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(Engine.DnsAddress, 53));
            var rules = new FakeRules();
            var c = new Controller(dir, rules);
            try
            {
                c.Start();
                Ok(!c.Engine.Running && rules.Now == null, "port doluyken kural yazılmamalı");
                busy.Close();
                for (int i = 0; i < 50 && !c.Engine.Running; i++) System.Threading.Thread.Sleep(100);
                Ok(c.Engine.Running && rules.Now != null, "port boşalınca birkaç saniyede başlamalı");
            }
            finally { busy.Close(); c.Stop(); Directory.Delete(dir, true); }
        }

        static void Test_RemoveWhileOpen()
        {
            string dir = Path.Combine(Path.GetTempPath(), "w5lf sil " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "W5LF DPI.exe.1.eski"), "x");
            using (File.Open(Path.Combine(dir, "W5LF DPI.exe"), FileMode.Create, FileAccess.Write, FileShare.None))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", Installer.RemoveCommand(dir)) { CreateNoWindow = true, UseShellExecute = false }).Dispose();
                System.Threading.Thread.Sleep(1000);
                Ok(Directory.Exists(dir), "açık dosya silinmemeli");
            }
            for (int i = 0; i < 60 && Directory.Exists(dir); i++) System.Threading.Thread.Sleep(100);
            Ok(!Directory.Exists(dir), "dosya kapanınca klasör silinmeli");
        }

        static void Test_Config()
        {
            var c = new Config { Enabled = false, Roblox = false, AutoStart = false, BootTime = 5, Method = "ters-sni" };
            c.Sites.Add("ornek.com");
            Config d = Config.Parse(c.ToString());
            Eq(c.ToString(), d.ToString());
            Config bad = Config.Parse("\0\0çöp\nsite=com\nsite=../../x\nacilis=abc\n=");
            Ok(bad.Enabled && bad.Discord && bad.Sites.Count == 0, "bozuk ayar varsayılana dönmeli");
        }

        static void Test_Hosts()
        {
            string[] all = Domains.Discord.Concat(Domains.Roblox).ToArray();
            string text = "# not\r\n127.0.0.1 localhost\r\n127.0.0.1\tdiscord.com\r\n127.0.0.1\twww.roblox.com # x\r\n127.53.53.56 wattpad.com\r\n127.0.0.1 is.yeri discord.com\r\n10.0.0.5 discord.gg\r\n0.0.0.0 reklam.com";
            Eq("# not\r\n127.0.0.1 localhost\r\n127.0.0.1 is.yeri discord.com\r\n10.0.0.5 discord.gg\r\n0.0.0.0 reklam.com", Hosts.Clean(text, all));
            Ok(Hosts.Redirected(text, all).SetEquals(new[] { "discord.com", "roblox.com", "discord.gg" }), "çakışma");
        }

        static void Test_ControllerAndPipe()
        {
            string dir = Path.Combine(Path.GetTempPath(), "w5lf-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string name = "W5LF.TEST." + Guid.NewGuid().ToString("N");
            var rules = new FakeRules();
            rules.Taken.Add("discord.gg"); // EMYDPI Discord'u tutuyor
            var c = new Controller(dir, rules);
            var pipe = new PipeServer(name, null, c.Execute);
            try
            {
                c.Start();
                pipe.Start();
                Func<string, string> send = x => PipeClient.Send(x, name);
                string s = send("DURUM");
                Ok(s.Contains("calisiyor\t1") && s.Contains("discord-cakisma\t1") && s.Contains("roblox-cakisma\t0"), s);
                Ok(!rules.Now.Contains("discord.com") && rules.Now.Contains("roblox.com"), "çakışan servis devralınmamalı");
                send("EKLE\thttps://www.örnek.com/x");
                Ok(rules.Now.Any(r => r.StartsWith("xn--")), "site kurala girmeli");
                send("EKLE\talt.ornek.net"); send("EKLE\tornek.net");
                Ok(rules.Now.Contains("ornek.net") && !rules.Now.Contains("alt.ornek.net"), "kapsayan ad eskisinin yerini almalı");
                Throws<InvalidOperationException>(() => send("EKLE\tcdn.discord.com"), "zaten kapsanıyor");
                Throws<InvalidOperationException>(() => send("EKLE\tcom.tr"), "uzantı");
                Ok(send("YONTEM\tacil-ters").Contains("yontem\tacil-ters") && c.Engine.Dialer.Fixed.Name == "acil-ters", "elle yöntem");
                Throws<InvalidOperationException>(() => send("YONTEM\tyok"), "olmayan yöntem");
                send("YONTEM\t");
                Ok(c.Engine.Dialer.Fixed == null, "otomatiğe dönmeli");
                Throws<InvalidOperationException>(() => send("SACMA"), "bilinmeyen komut");
                rules.Taken.Clear();
                send("YENILE");
                Ok(rules.Now.Contains("discord.com"), "çakışma bitince devralmalı");
                send("SIL\tornek.net");
                Ok(!rules.Now.Contains("ornek.net"), "silinen site kuralda kalmamalı");
                Ok(send("KOPRU\t1").Contains("kopru-calisiyor\t1"), "köprü açılmalı");
                send("KAPAT");
                Ok(send("DURUM").Contains("kopru-calisiyor\t1"), "köprü program kapalıyken de açık kalmalı");
                Ok(send("KOPRU\t0").Contains("kopru-calisiyor\t0"), "köprü kapanmalı");
                Ok(rules.Now == null && !c.Engine.Running, "kapatınca kural kalmamalı");
                send("AC"); send("OTOMATIK\t0");
                Ok(rules.Now != null, "açılmalı");
                c.LoggedOff();
                Ok(rules.Now == null, "oturum kapanınca kural kalmamalı");
                send("AC");
                c.Stop();
                Ok(rules.Now == null, "durunca kural kalmamalı");
                Config saved = Config.Load(Path.Combine(dir, "ayarlar.txt"));
                Ok(saved.Enabled && !saved.AutoStart && saved.Sites.Count == 1, saved.ToString());

                // Yeni açılış: "ben başlatırım" seçiliyse kapalı gelir.
                saved.BootTime -= 5000;
                saved.Save(Path.Combine(dir, "ayarlar.txt"));
                var again = new Controller(dir, rules);
                again.Start();
                Ok(rules.Now == null && !again.Engine.Running, "açılışta kapalı gelmeli");
                again.Stop();
            }
            finally { pipe.Stop(); c.Stop(); Directory.Delete(dir, true); }
        }
    }
}
