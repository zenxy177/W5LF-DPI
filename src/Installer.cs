using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using Microsoft.Win32;

namespace W5lf
{
    /// <summary>Kurma ve kaldırma. Yönetici izniyle çalışır.</summary>
    public static class Installer
    {
        public const string ServiceId = "W5lfDpi";
        public const string SettingsKey = @"SOFTWARE\W5LF DPI";
        public static readonly string ProgramDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "W5LF DPI");
        public static readonly string ExePath = Path.Combine(ProgramDir, "W5LF DPI.exe");
        public static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "W5LF DPI");
        static string Shortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "W5LF DPI.lnk"); } }

        public static bool Installed
        {
            get { using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + ServiceId)) return k != null; }
        }

        /// <summary>İndirilen yeni sürüm bunu sistem yetkisiyle çalıştırır; kuran kullanıcı aynı kalır.</summary>
        public static void Update()
        {
            string sid;
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(SettingsKey)) sid = k == null ? null : k.GetValue("Owner") as string;
            if (sid == null || !Installed) throw new InvalidOperationException("W5LF DPI kurulu değil.");
            Install(sid);
        }

        public static void DeleteOld()
        {
            if (!Directory.Exists(ProgramDir)) return;
            foreach (string old in Directory.GetFiles(ProgramDir, "*.eski")) try { File.Delete(old); } catch (UnauthorizedAccessException) { } catch (IOException) { }
        }

        static void StartService()
        {
            using (var s = new ServiceController(ServiceId))
            {
                s.Start();
                s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
        }

        public static void Install(string ownerSid)
        {
            var owner = new SecurityIdentifier(ownerSid);
            bool fresh = !Installed;
            string backup = null;
            StopService();
            try
            {
                Directory.CreateDirectory(ProgramDir);
                string self = Assembly.GetExecutingAssembly().Location;
                if (!string.Equals(self, ExePath, StringComparison.OrdinalIgnoreCase))
                {
                    DeleteOld();
                    // Çalışan bir .exe silinemez ama adı değiştirilebilir.
                    if (File.Exists(ExePath))
                    {
                        string aside = ExePath + "." + DateTime.Now.Ticks + ".eski";
                        File.Move(ExePath, aside);
                        backup = aside;
                    }
                    File.Copy(self, ExePath);
                }
                PrepareDataDir(owner);
                using (RegistryKey k = Registry.LocalMachine.CreateSubKey(SettingsKey)) k.SetValue("Owner", owner.Value);

                if (fresh) Sc("create " + ServiceId + " binPath= \"\\\"" + ExePath + "\\\" --service\" start= auto DisplayName= \"W5LF DPI\"");
                Sc("description " + ServiceId + " \"Seçilen sitelerin bağlantılarını bu bilgisayarda hazırlar.\"");
                Sc("failure " + ServiceId + " reset= 86400 actions= restart/1000/restart/5000/restart/30000");
                CreateShortcut();
                StartService();
            }
            catch
            {
                if (fresh) { try { Uninstall(); } catch (Exception) { } throw; }
                // Yeni sürüm açılamadıysa eskisine dön.
                try
                {
                    StopService();
                    if (backup != null)
                    {
                        if (File.Exists(ExePath)) File.Move(ExePath, ExePath + "." + DateTime.Now.Ticks + ".eski");
                        File.Move(backup, ExePath);
                    }
                    StartService();
                }
                catch (Exception e) { Log.Write("Güncelleme: eski sürüme dönülemedi. " + e.Message); }
                throw;
            }
        }

        static void Sc(string args)
        {
            string r = NrptRules.Run("sc.exe", args);
            if (r.Contains("(hata ")) throw new InvalidOperationException("Windows hizmeti ayarlanamadı: " + r.Trim());
        }

        static void PrepareDataDir(SecurityIdentifier owner)
        {
            var dir = new DirectoryInfo(DataDir);
            if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(DataDir + " beklenmeyen bir bağlantı klasörü.");
            dir.Create();
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            const InheritanceFlags all = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var acl = new DirectorySecurity();
            acl.SetOwner(admins);
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.ReadAndExecute, all, PropagationFlags.None, AccessControlType.Allow));
            dir.SetAccessControl(acl);
        }

        static void CreateShortcut()
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            object link = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { Shortcut });
            link.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { ExePath });
            link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }

        static void StopService()
        {
            if (!Installed) return;
            using (var s = new ServiceController(ServiceId))
            {
                if (s.Status == ServiceControllerStatus.Stopped) return;
                if (s.Status != ServiceControllerStatus.StopPending) s.Stop();
                s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            }
        }

        // Panel açıksa dosya kilitlidir; kapanana kadar (en çok birkaç dakika) yeniden dener.
        public static string RemoveCommand(string dir)
        {
            return "/c for /l %i in (1,1,150) do @if exist \"" + dir + "\" (del /q \"" + dir + "\\W5LF DPI.exe*\" & rmdir \"" + dir + "\" & ping -n 3 127.0.0.1 >nul)";
        }

        public static void Uninstall()
        {
            StopService();
            new NrptRules().Remove(); // hizmet zorla kapandıysa kural kalmış olabilir
            if (Installed) Sc("delete " + ServiceId);
            Registry.LocalMachine.DeleteSubKeyTree(SettingsKey, false);
            if (File.Exists(Shortcut)) File.Delete(Shortcut);
            // hosts yedekleri kullanıcıya aittir, silinmez.
            foreach (string f in new[] { "ayarlar.txt", "ayarlar.txt.yeni", "gunluk.txt", "yontemler.txt" })
                File.Delete(Path.Combine(DataDir, f));
            new Updater(DataDir).Clean();
            if (Directory.Exists(DataDir) && !Directory.EnumerateFileSystemEntries(DataDir).Any()) Directory.Delete(DataDir);
            if (!Directory.Exists(ProgramDir)) return;
            // Çalışan dosya kendini silemez; program kapandıktan sonra silinir.
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                RemoveCommand(ProgramDir))
                { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory });
        }
    }
}
