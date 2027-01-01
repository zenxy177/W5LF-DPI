using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace W5lf
{
    public interface IRules
    {
        void Apply(string[] domains);
        void Remove();
        /// <summary>Başka bir programın zaten yönlendirdiği adlar.</summary>
        HashSet<string> Conflicts(IEnumerable<string> domains);
    }

    /// <summary>Seçili adların DNS sorularını yerel DNS'e yollayan Windows kuralı (NRPT).</summary>
    public sealed class NrptRules : IRules
    {
        public const string Root = @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig";
        const string Key = Root + @"\{5B0C7B0E-35D1-4B6B-9C0A-57354C460D01}"; // yalnızca bize ait
        public static readonly string HostsFile = Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts");

        [DllImport("dnsapi.dll")]
        static extern bool DnsFlushResolverCache();

        public void Apply(string[] domains)
        {
            if (domains.Length == 0) { Remove(); return; }
            string[] names = domains.SelectMany(d => new[] { d, "." + d }).ToArray();
            using (RegistryKey old = Registry.LocalMachine.OpenSubKey(Key))
            {
                var had = old == null ? null : old.GetValue("Name") as string[];
                if (had != null && had.SequenceEqual(names)) return;
            }
            using (RegistryKey k = Registry.LocalMachine.CreateSubKey(Key))
            {
                k.SetValue("Version", 2, RegistryValueKind.DWord);
                k.SetValue("ConfigOptions", 8, RegistryValueKind.DWord);
                k.SetValue("GenericDNSServers", Engine.DnsAddress.ToString(), RegistryValueKind.String);
                k.SetValue("DisplayName", "W5LF DPI", RegistryValueKind.String);
                k.SetValue("Comment", "W5LF DPI", RegistryValueKind.String);
                k.SetValue("IPSECCARestriction", "", RegistryValueKind.String);
                k.SetValue("Name", names, RegistryValueKind.MultiString);
            }
            Reload();
        }

        public void Remove()
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(Key)) if (k == null) return;
            Registry.LocalMachine.DeleteSubKeyTree(Key, false);
            Reload();
        }

        public static void Reload()
        {
            Run("sc.exe", "control dnscache paramchange");
            DnsFlushResolverCache();
        }

        public static string Run(string exe, string args)
        {
            string path = exe == "powershell.exe" ? Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe") : Path.Combine(Environment.SystemDirectory, exe);
            var info = new ProcessStartInfo(path, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (Process p = Process.Start(info))
            {
                string text = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(30000)) return text;
                return p.ExitCode == 0 ? text : text + "\n(hata " + p.ExitCode + ")";
            }
        }

        public HashSet<string> Conflicts(IEnumerable<string> domains)
        {
            string[] list = domains.ToArray();
            var found = new HashSet<string>();
            using (RegistryKey root = Registry.LocalMachine.OpenSubKey(Root))
            {
                if (root != null)
                    foreach (string sub in root.GetSubKeyNames())
                    {
                        if (Key.EndsWith(sub, StringComparison.OrdinalIgnoreCase)) continue;
                        using (RegistryKey k = root.OpenSubKey(sub))
                        {
                            var names = k == null ? null : k.GetValue("Name") as string[];
                            if (names == null) continue;
                            foreach (string n in names)
                            {
                                string bare = n.TrimStart('.').ToLowerInvariant();
                                foreach (string d in list) if (bare == d) found.Add(d);
                            }
                        }
                    }
            }
            try { found.UnionWith(Hosts.Redirected(File.ReadAllText(HostsFile, Encoding.GetEncoding(28591)), list)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return found;
        }
    }

    /// <summary>hosts dosyasının metni üzerinde işlemler.</summary>
    public static class Hosts
    {
        static string[] Fields(string line)
        {
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line.Substring(0, hash);
            return line.ToLowerInvariant().Split(new[] { ' ', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
        }

        public static HashSet<string> Redirected(string text, string[] domains)
        {
            var set = new HashSet<string>(domains);
            var found = new HashSet<string>();
            foreach (string line in text.Split('\n'))
                foreach (string h in Fields(line).Skip(1))
                {
                    string bare = h.StartsWith("www.", StringComparison.Ordinal) ? h.Substring(4) : h;
                    if (set.Contains(bare)) found.Add(bare);
                }
            return found;
        }

        /// <summary>EMYDPI'ın satırlarını ve yerel adrese giden Discord/Roblox satırlarını çıkarır; gerisine dokunmaz.</summary>
        public static string Clean(string text, string[] domains)
        {
            var keep = new List<string>();
            foreach (string line in text.Split('\n'))
            {
                string[] f = Fields(line);
                bool emy = f.Length > 1 && f[0].StartsWith("127.53.53.", StringComparison.Ordinal);
                bool ours = f.Length > 1 && f[0].StartsWith("127.", StringComparison.Ordinal) && f.Skip(1).All(h => Domains.Match(h, domains) != null);
                if (!emy && !ours) keep.Add(line);
            }
            return string.Join("\n", keep);
        }
    }
}
