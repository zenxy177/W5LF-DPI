using System;
using System.ServiceProcess;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace W5lf
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0] : "";
            switch (mode)
            {
                case "--service": ServiceBase.Run(new DpiService()); return 0;
                case "--install": return Admin(() => Installer.Install(args[1]));
                case "--uninstall": return Admin(Installer.Uninstall);
                case "--guncelle": // ekranı olmayan hizmet oturumunda çalışır, ileti kutusu açamaz
                    Log.FilePath = System.IO.Path.Combine(Installer.DataDir, "gunluk.txt");
                    try { Installer.Update(); Log.Write("Güncelleme: " + Updater.Current + " kuruldu."); return 0; }
                    catch (Exception e) { Log.Write("Güncelleme kurulamadı: " + e.Message); return 1; }
                case "--migrate": return Admin(Migration.Run);
            }

            // Güncellenen panel kendini yeniden açar; eskisinin kapanmasını bekle.
            if (mode == "--yeniden" && args.Length > 2)
            {
                try { using (var old = System.Diagnostics.Process.GetProcessById(int.Parse(args[1]))) old.WaitForExit(10000); }
                catch (ArgumentException) { }
                mode = args[2];
            }

            // --kanal: geliştirirken paneli kurulum olmadan deneme hizmetine bağlar.
            string pipe = mode == "--kanal" && args.Length > 1 ? args[1] : PipeServer.DefaultName;
            bool first;
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + pipe + ".Panel", out first))
            {
                if (!first) { show.Set(); return 0; }
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var panel = new Panel(pipe);
                RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(show,
                    (o, t) => app.Dispatcher.BeginInvoke(new Action(panel.ShowWindow)), null, Timeout.Infinite, false);
                app.Startup += delegate { panel.Start(mode == "--tray"); };
                app.Run();
                wait.Unregister(null);
            }
            return 0;
        }

        static int Admin(Action a)
        {
            try { a(); return 0; }
            catch (Exception e)
            {
                MessageBox.Show("İşlem tamamlanamadı.\n\n" + e.Message, "W5LF DPI", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }
    }
}
