using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;

namespace W5lf
{
    /// <summary>Hazır servislerin adları ve kullanıcının yazdığı adreslerin temizlenmesi.</summary>
    public static class Domains
    {
        public static readonly string[] Discord =
        {
            "discord.com", "discord.gg", "discord.media", "discord.co", "discord.dev", "discord.new",
            "discord.gift", "discord.gifts", "discordapp.com", "discordapp.net", "discordcdn.com", "discordstatus.com"
        };

        public static readonly string[] Roblox = { "roblox.com", "rbxcdn.com", "rbx.com", "ro.blox.com" };

        /// <summary>Panelde tek tıkla eklenen siteler: görünen ad, adres. Ocak 2027'de operatör DNS'inde engelli oldukları ölçüldü.</summary>
        public static readonly string[][] Suggested =
        {
            new[] { "Wattpad", "wattpad.com" }, new[] { "Pastebin", "pastebin.com" },
            new[] { "TuneIn", "tunein.com" }, new[] { "4shared", "4shared.com" }
        };

        // com.tr, co.uk gibi: iki harfli ülke uzantısının önünde gelince tek başına site adı değildir.
        static readonly HashSet<string> SecondLevel = new HashSet<string>(StringComparer.Ordinal)
        {
            "com", "net", "org", "gov", "edu", "co", "ac", "gen", "web", "bel", "k12", "av", "dr", "pol",
            "mil", "tsk", "bbs", "name", "tel", "info", "biz", "tv", "or", "ne", "go", "gob", "nom"
        };

        static readonly HashSet<string> LocalSuffix = new HashSet<string>(StringComparer.Ordinal)
        {
            "local", "localhost", "lan", "home", "internal", "arpa", "test", "invalid", "onion"
        };

        public static string Normalize(string input)
        {
            string s = (input ?? "").Trim();
            int scheme = s.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) s = s.Substring(scheme + 3);
            int cut = s.IndexOfAny(new[] { '/', '?', '#', '\\' });
            if (cut >= 0) s = s.Substring(0, cut);
            int at = s.LastIndexOf('@');
            if (at >= 0) s = s.Substring(at + 1);
            int colon = s.IndexOf(':');
            if (colon >= 0) s = s.Substring(0, colon);
            s = s.ToLowerInvariant().Trim().TrimEnd('.');
            if (s.StartsWith("*.", StringComparison.Ordinal)) s = s.Substring(2);
            if (s.Length == 0) throw new FormatException("Bir site adresi yaz, örneğin ornek.com.");

            try { s = new IdnMapping().GetAscii(s).ToLowerInvariant(); }
            catch (ArgumentException) { throw new FormatException("Bu geçerli bir site adresi değil."); }

            if (!IsHostName(s)) throw new FormatException("Bu geçerli bir site adresi değil.");
            IPAddress ip;
            if (IPAddress.TryParse(s, out ip)) throw new FormatException("IP adresi değil, site adı yaz (örneğin ornek.com).");

            string[] parts = s.Split('.');
            if (parts.Length > 2 && parts[0] == "www" && !IsPublicSuffix(s.Substring(4))) s = s.Substring(4);
            parts = s.Split('.');
            string last = parts[parts.Length - 1];
            if (parts.Length < 2) throw new FormatException("Adresin sonunu da yaz, örneğin ornek.com.");
            if (LocalSuffix.Contains(last) || IsDigits(last)) throw new FormatException("Yerel ağ adresleri eklenemez.");
            if (IsPublicSuffix(s)) throw new FormatException("\"" + s + "\" bir uzantı, site adı değil.");
            return s;
        }

        static bool IsPublicSuffix(string s)
        {
            string[] p = s.Split('.');
            return p.Length == 1 || (p.Length == 2 && p[1].Length == 2 && SecondLevel.Contains(p[0]));
        }

        static bool IsDigits(string s)
        {
            foreach (char c in s) if (c < '0' || c > '9') return false;
            return true;
        }

        public static bool IsHostName(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 253) return false;
            foreach (string label in s.Split('.'))
            {
                if (label.Length == 0 || label.Length > 63 || label[0] == '-' || label[label.Length - 1] == '-') return false;
                foreach (char c in label)
                    if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_')) return false;
            }
            return true;
        }

        /// <summary>host'u kapsayan listedeki kök adı döndürür, yoksa null.</summary>
        public static string Match(string host, IEnumerable<string> roots)
        {
            if (string.IsNullOrEmpty(host)) return null;
            string best = null;
            foreach (string r in roots)
                if ((host == r || host.EndsWith("." + r, StringComparison.Ordinal)) && (best == null || r.Length > best.Length)) best = r;
            return best;
        }
    }

    public static class Net
    {
        /// <summary>İnternette gerçekten bulunabilecek bir IPv4 adresi mi?</summary>
        public static bool IsPublic(IPAddress ip)
        {
            if (ip == null) return false;
            byte[] b = ip.GetAddressBytes();
            if (b.Length != 4) return false;
            if (b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224) return false;
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false;
            if (b[0] == 169 && b[1] == 254) return false;
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
            if (b[0] == 192 && b[1] == 168) return false;
            if (b[0] == 192 && b[1] == 0 && (b[2] == 0 || b[2] == 2)) return false;
            if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return false;
            return true;
        }
    }
}
