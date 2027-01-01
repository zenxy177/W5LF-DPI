using System;
using System.IO;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32;

namespace W5lf
{
    public sealed class DpiService : ServiceBase
    {
        Controller controller;
        PipeServer pipe;

        public DpiService()
        {
            ServiceName = Installer.ServiceId;
            CanShutdown = true;
            CanHandleSessionChangeEvent = true;
            AutoLog = false;
        }

        protected override void OnStart(string[] args)
        {
            Log.FilePath = Path.Combine(Installer.DataDir, "gunluk.txt");
            SecurityIdentifier owner = null;
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(Installer.SettingsKey))
            {
                var sid = k == null ? null : k.GetValue("Owner") as string;
                if (sid != null) owner = new SecurityIdentifier(sid);
            }
            controller = new Controller(Installer.DataDir, new NrptRules());
            pipe = new PipeServer(PipeServer.DefaultName, owner, controller.Execute);
            Log.Write("Hizmet açıldı.");
            // DNS hizmetine sc.exe ile haber verilir. Bilgisayar açılırken bu çağrı, Windows bu hizmetin açılmasını
            // beklediği için dakikalarca sürebilir; bu yüzden OnStart bekletilmez.
            new System.Threading.Thread(controller.Start) { IsBackground = true, Name = "baslangic" }.Start();
            pipe.Start();
            controller.WatchUpdates();
            Installer.DeleteOld();
        }

        protected override void OnStop()
        {
            if (pipe != null) pipe.Stop();
            if (controller != null) controller.Stop();
        }

        protected override void OnShutdown() { OnStop(); }

        protected override void OnSessionChange(SessionChangeDescription c)
        {
            if (c.Reason == SessionChangeReason.SessionLogoff && controller != null) controller.LoggedOff();
        }
    }
}
