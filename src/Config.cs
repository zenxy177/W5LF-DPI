using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace W5lf
{
    /// <summary>Ayarlar. Bozuk veya eksik satırlar varsayılana döner.</summary>
    public sealed class Config
    {
        public const int MaxSites = 200;
        public bool Enabled = true, Discord = true, Roblox = true, AutoStart = true, Bridge;
        public string Method = ""; // boş: otomatik
        public long BootTime; // son açılışın zamanı, yeni açılışı ayırt etmek için
        public List<string> Sites = new List<string>();

        public static Config Parse(string text)
        {
            var c = new Config();
            foreach (string line in (text ?? "").Split('\n'))
            {
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "acik": c.Enabled = v != "0"; break;
                    case "discord": c.Discord = v != "0"; break;
                    case "roblox": c.Roblox = v != "0"; break;
                    case "otomatik": c.AutoStart = v != "0"; break;
                    case "kopru": c.Bridge = v == "1"; break;
                    case "yontem": c.Method = Strategy.Find(v) != null ? v : ""; break;
                    case "acilis": long.TryParse(v, out c.BootTime); break;
                    case "site":
                        try
                        {
                            string s = Domains.Normalize(v);
                            if (!c.Sites.Contains(s) && c.Sites.Count < MaxSites) c.Sites.Add(s);
                        }
                        catch (FormatException) { }
                        break;
                }
            }
            return c;
        }

        public override string ToString()
        {
            var b = new StringBuilder();
            b.AppendLine("acik=" + (Enabled ? 1 : 0)).AppendLine("discord=" + (Discord ? 1 : 0)).AppendLine("roblox=" + (Roblox ? 1 : 0));
            b.AppendLine("otomatik=" + (AutoStart ? 1 : 0)).AppendLine("kopru=" + (Bridge ? 1 : 0)).AppendLine("yontem=" + Method).AppendLine("acilis=" + BootTime);
            foreach (string s in Sites) b.AppendLine("site=" + s);
            return b.ToString();
        }

        public static Config Load(string file)
        {
            try { return Parse(File.ReadAllText(file, Encoding.UTF8)); }
            catch (IOException) { return new Config(); }
        }

        public void Save(string file)
        {
            string temp = file + ".yeni";
            File.WriteAllText(temp, ToString(), Encoding.UTF8);
            if (File.Exists(file)) File.Replace(temp, file, null); else File.Move(temp, file);
        }
    }
}
