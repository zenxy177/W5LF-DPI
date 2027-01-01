using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace W5lf
{
    /// <summary>EMYDPI'dan geçiş. Yalnızca kullanıcı panelde onay verince çalışır; EMYDPI'ın dosyaları silinmez.</summary>
    public static class Migration
    {
        const string StopScript =
            "$ErrorActionPreference='SilentlyContinue';" +
            "Get-ScheduledTask | Where-Object { $_.TaskName -like 'EMYDPI*' } | ForEach-Object { $_ | Stop-ScheduledTask; $_ | Disable-ScheduledTask | Out-Null };" +
            "Get-Service -Name 'EMYDPIProxy' | ForEach-Object { Set-Service -Name $_.Name -StartupType Disabled; Stop-Service -Name $_.Name -Force };" +
            "Get-CimInstance Win32_Process -Filter \\\"Name='powershell.exe'\\\" | Where-Object { $_.ProcessId -ne $PID -and $_.CommandLine -like '*-File*emydpi-proxy.ps1*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }";

        public static void Run()
        {
            // Yedekler önce: yedek alınamazsa hiçbir şey değişmez.
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            Directory.CreateDirectory(Installer.DataDir);
            File.Copy(NrptRules.HostsFile, Path.Combine(Installer.DataDir, "hosts-yedek-" + stamp + ".txt"));
            string reg = Path.Combine(Installer.DataDir, "dns-kurallari-yedek-" + stamp + ".reg");
            NrptRules.Run("reg.exe", "export \"HKLM\\" + NrptRules.Root + "\" \"" + reg + "\" /y");
            if (!File.Exists(reg)) throw new IOException("DNS kuralları yedeklenemedi, hiçbir şey değiştirilmedi.");

            NrptRules.Run("powershell.exe", "-NoProfile -NonInteractive -Command \"" + StopScript + "\"");

            Encoding raw = Encoding.GetEncoding(28591); // baytları olduğu gibi korur
            string text = File.ReadAllText(NrptRules.HostsFile, raw);
            string clean = Hosts.Clean(text, Domains.Discord.Concat(Domains.Roblox).ToArray());
            if (clean != text)
            {
                FileAttributes a = File.GetAttributes(NrptRules.HostsFile);
                File.SetAttributes(NrptRules.HostsFile, a & ~FileAttributes.ReadOnly);
                File.WriteAllText(NrptRules.HostsFile, clean, raw);
                File.SetAttributes(NrptRules.HostsFile, a);
            }

            using (RegistryKey root = Registry.LocalMachine.OpenSubKey(NrptRules.Root, true))
            {
                if (root != null)
                    foreach (string sub in root.GetSubKeyNames())
                    {
                        bool emy;
                        using (RegistryKey k = root.OpenSubKey(sub)) emy = k != null && (k.GetValue("Comment") as string) == "EMYDPI";
                        if (emy) root.DeleteSubKeyTree(sub, false);
                    }
            }
            NrptRules.Reload();
        }
    }
}
