using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;

namespace W5lf
{
    /// <summary>Aynı işi yapan başka programları tanır. Yalnızca bakar; hiçbirini kapatmaz, değiştirmez.</summary>
    public static class Rivals
    {
        // Süreç adı (küçük harf, .exe'siz) -> panelde görünen ad
        static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "goodbyedpi", "GoodbyeDPI" }, { "winws", "zapret" }, { "winws2", "zapret" }, { "ciadpi", "ByeDPI" },
            { "spoofdpi", "SpoofDPI" }, { "spoof-dpi", "SpoofDPI" }, { "powertunnel", "PowerTunnel" },
            { "green tunnel", "GreenTunnel" }, { "green-tunnel", "GreenTunnel" }
        };

        /// <summary>Çalışan süreçlerin adları; testler değiştirir.</summary>
        public static Func<string[]> ProcessNames = () =>
        {
            var names = new List<string>();
            foreach (Process p in Process.GetProcesses())
                using (p) { try { names.Add(p.ProcessName); } catch (InvalidOperationException) { } } // o sırada kapandı
            return names.ToArray();
        };

        /// <summary>Çalışan bilinen DPI araçlarının adları.</summary>
        public static string[] Running()
        {
            string shown;
            return ProcessNames().Select(n => Known.TryGetValue(n, out shown) ? shown : null).Where(n => n != null).Distinct().OrderBy(n => n).ToArray();
        }

        [DllImport("iphlpapi.dll")]
        static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int kind, int reserved);
        [DllImport("iphlpapi.dll")]
        static extern int GetExtendedUdpTable(IntPtr table, ref int size, bool sort, int family, int kind, int reserved);

        /// <summary>Verilen adresteki portu dinleyen, bizden başka programın adı; yoksa null. 0.0.0.0 her adresi kapsar.</summary>
        public static string Holder(bool udp, int port, IPAddress address)
        {
            int size = 0, row = udp ? 12 : 24, addr = udp ? 0 : 4, self;
            using (Process me = Process.GetCurrentProcess()) self = me.Id;
            IntPtr table = IntPtr.Zero;
            try
            {
                // Tablo iki çağrı arasında büyüyebilir; birkaç kez dene.
                int result = 122;
                for (int i = 0; i < 4 && result == 122; i++)
                {
                    if (size > 0) { Marshal.FreeHGlobal(table); table = IntPtr.Zero; table = Marshal.AllocHGlobal(size); }
                    result = udp ? GetExtendedUdpTable(table, ref size, false, 2, 1, 0) : GetExtendedTcpTable(table, ref size, false, 2, 3, 0);
                }
                if (result != 0 || table == IntPtr.Zero) return null;
                int count = Marshal.ReadInt32(table);
                for (int i = 0; i < count; i++)
                {
                    IntPtr r = IntPtr.Add(table, 4 + i * row);
                    var ip = new IPAddress(BitConverter.GetBytes(Marshal.ReadInt32(r, addr)));
                    int p = Marshal.ReadByte(r, addr + 4) << 8 | Marshal.ReadByte(r, addr + 5);
                    int pid = Marshal.ReadInt32(r, row - 4);
                    if (p != port || pid == self || !(ip.Equals(address) || ip.Equals(IPAddress.Any))) continue;
                    try
                    {
                        using (Process owner = Process.GetProcessById(pid))
                        {
                            string shown;
                            return Known.TryGetValue(owner.ProcessName, out shown) ? shown : owner.ProcessName;
                        }
                    }
                    catch (ArgumentException) { } // o sırada kapandı
                    catch (InvalidOperationException) { }
                }
                return null;
            }
            finally { if (table != IntPtr.Zero) Marshal.FreeHGlobal(table); }
        }

        /// <summary>hosts ile bu bilgisayara yönlendirilen siteleri karşılayan program. EMYDPI PowerShell içinde çalışır.</summary>
        public static string SiteHolder()
        {
            string name = Holder(false, 443, IPAddress.Loopback);
            return name == "powershell" || name == "pwsh" ? "EMYDPI" : name;
        }
    }
}
