using System;
using System.IO;
using System.Text;

namespace W5lf
{
    /// <summary>Boyutu sınırlı günlük. Yalnızca bu bilgisayarda durur.</summary>
    public static class Log
    {
        const int Limit = 512 * 1024;
        static readonly object gate = new object();
        public static string FilePath;
        public static bool Echo;

        public static void Write(string line)
        {
            line = DateTime.Now.ToString("dd.MM HH:mm:ss") + "  " + line;
            lock (gate)
            {
                if (Echo) Console.WriteLine(line);
                if (FilePath == null) return;
                try
                {
                    var f = new FileInfo(FilePath);
                    if (f.Exists && f.Length > Limit)
                    {
                        string old = File.ReadAllText(FilePath, Encoding.UTF8);
                        File.WriteAllText(FilePath, old.Substring(old.Length / 2), Encoding.UTF8);
                    }
                    File.AppendAllText(FilePath, line + "\r\n", Encoding.UTF8);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public static string Tail(int lines)
        {
            lock (gate)
            {
                if (FilePath == null || !File.Exists(FilePath)) return "";
                string[] all = File.ReadAllLines(FilePath, Encoding.UTF8);
                int from = Math.Max(0, all.Length - lines);
                return string.Join("\n", all, from, all.Length - from);
            }
        }
    }
}
