using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace W5lf
{
    /// <summary>
    /// Discord'un güncelleme adresini köprüye çevirir veya geri alır. Kullanıcının dosyaları olduğu için panel yapar, hizmet değil.
    /// Başkasının yazdığı bir adrese dokunmaz; yalnızca çalışmayan EMYDPI köprüsünün adresini değiştirir.
    /// </summary>
    public static class DiscordSettings
    {
        const string JsonKey = "NEW_UPDATE_ENDPOINT", EmyUrl = "http://127.0.0.1:44380";
        static readonly Regex JsonEntry = new Regex("\"" + JsonKey + "\"\\s*:\\s*\"(?:[^\"\\\\]|\\\\.)*\"");
        static readonly Regex TomlEntry = new Regex("^[ \\t]*new_update_endpoint[ \\t]*=[ \\t]*(?:\"([^\"\\r\\n]*)\"|'([^'\\r\\n]*)')[ \\t]*(?:#[^\\r\\n]*)?(\\r?\\n|\\z)", RegexOptions.Multiline);

        static bool MayReplace(string current, bool on, bool emyDead)
        {
            if (string.IsNullOrEmpty(current) || current == Bridge.Url) return true;
            return on && emyDead && current.TrimEnd('/') == EmyUrl;
        }

        static Dictionary<string, object> Parse(string text)
        {
            try { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text) as Dictionary<string, object>; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        /// <summary>Yeni metni döndürür; değişiklik gerekmiyorsa veya güvenli yapılamıyorsa null.</summary>
        public static string EditJson(string text, bool on, bool emyDead)
        {
            Dictionary<string, object> was = Parse(text);
            if (was == null) return null;
            object value;
            bool has = was.TryGetValue(JsonKey, out value);
            string current = value as string;
            if (on ? current == Bridge.Url : !has) return null;
            if (has && (current == null || !MayReplace(current, on, emyDead) || JsonEntry.Matches(text).Count != 1)) return null;
            if (!on && current != Bridge.Url) return null;

            string entry = "\"" + JsonKey + "\": \"" + Bridge.Url + "\"", result;
            if (!on)
            {
                result = new Regex("\\s*" + JsonEntry + "\\s*,").Replace(text, "", 1);
                if (result == text) result = new Regex(",?\\s*" + JsonEntry).Replace(text, "", 1);
            }
            else if (has) result = JsonEntry.Replace(text, entry, 1);
            else
            {
                int brace = text.IndexOf('{');
                result = text.Substring(0, brace + 1) + "\n  " + entry + (was.Count > 0 ? "," : "\n") + text.Substring(brace + 1);
            }

            // Öteki ayarların aynen kaldığından emin olmadan yazma.
            Dictionary<string, object> now = Parse(result);
            if (now == null) return null;
            object after;
            if (on ? !now.TryGetValue(JsonKey, out after) || (after as string) != Bridge.Url : now.ContainsKey(JsonKey)) return null;
            was.Remove(JsonKey);
            now.Remove(JsonKey);
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            return js.Serialize(was) == js.Serialize(now) ? result : null;
        }

        public static string EditToml(string text, bool on, bool emyDead)
        {
            MatchCollection all = TomlEntry.Matches(text);
            if (all.Count > 1 || (all.Count == 0 && text.Contains("new_update_endpoint"))) return null;
            string line = "new_update_endpoint = \"" + Bridge.Url + "\"";
            if (all.Count == 0) return on ? line + "\n" + text : null;
            Match m = all[0];
            string current = m.Groups[1].Value + m.Groups[2].Value;
            // Bir [bölüm] içindeki aynı adlı satır bize ait değildir.
            if (Regex.IsMatch(text.Substring(0, m.Index), "^[ \\t]*\\[", RegexOptions.Multiline)) return null;
            if (on ? current == Bridge.Url || !MayReplace(current, true, emyDead) : current != Bridge.Url) return null;
            return text.Substring(0, m.Index) + (on ? line + m.Groups[3].Value : "") + text.Substring(m.Index + m.Length);
        }

        /// <summary>Kurulu Discord sürümlerinin ayarlarını istenen duruma getirir. Değişen dosya sayısını döndürür.</summary>
        public static int Set(bool on)
        {
            bool emyDead = !IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == 44380);
            int changed = 0;
            foreach (string name in new[] { "Discord", "DiscordPTB", "DiscordCanary" })
            {
                changed += Edit(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), name.ToLowerInvariant(), "settings.json"), t => EditJson(t, on, emyDead));
                changed += Edit(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name, "launcher_settings.toml"), t => EditToml(t, on, emyDead));
            }
            return changed;
        }

        static int Edit(string file, Func<string, string> edit)
        {
            try
            {
                if (!File.Exists(file)) return 0;
                string result = edit(File.ReadAllText(file, Encoding.UTF8));
                if (result == null) return 0;
                string temp = file + ".w5lf";
                File.WriteAllText(temp, result, new UTF8Encoding(false));
                File.Replace(temp, file, null);
                return 1;
            }
            catch (IOException) { return 0; } // Discord o an yazıyor olabilir, sonra yeniden denenir
            catch (UnauthorizedAccessException) { return 0; }
        }
    }
}
