using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

namespace W5lf
{
    /// <summary>Panel ile hizmet arasındaki yerel kanal. Ağdan erişilemez; yalnızca kuran kullanıcı ve yöneticiler.</summary>
    public sealed class PipeServer
    {
        public const string DefaultName = "W5LF.DPI";
        readonly string name;
        readonly Func<string, string> execute;
        readonly PipeSecurity security = new PipeSecurity();
        volatile bool stopped;
        NamedPipeServerStream waiting;

        public PipeServer(string name, SecurityIdentifier owner, Func<string, string> execute)
        {
            this.name = name;
            this.execute = execute;
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
            if (owner != null && owner != WindowsIdentity.GetCurrent().User) security.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        }

        public void Start() { Resolver.Forget(Loop()); }

        public void Stop()
        {
            stopped = true;
            NamedPipeServerStream w = waiting;
            if (w != null) w.Dispose();
        }

        async Task Loop()
        {
            while (!stopped)
            {
                bool failed = false;
                try
                {
                    var p = new NamedPipeServerStream(name, PipeDirection.InOut, 16, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security);
                    waiting = p;
                    await Task.Factory.FromAsync(p.BeginWaitForConnection, p.EndWaitForConnection, null).ConfigureAwait(false);
                    Resolver.Forget(Task.Run(() => Serve(p)));
                }
                catch (ObjectDisposedException) { failed = true; }
                catch (IOException) { failed = true; }
                catch (UnauthorizedAccessException) { failed = true; }
                if (failed && !stopped) await Task.Delay(500).ConfigureAwait(false);
            }
        }

        async Task Serve(NamedPipeServerStream p)
        {
            using (p)
            {
                byte[] buf = new byte[2048];
                int len = 0;
                while (len == 0 || buf[len - 1] != '\n')
                {
                    if (len == buf.Length) return;
                    Task<int> t = p.ReadAsync(buf, len, buf.Length - len);
                    if (await Task.WhenAny(t, Task.Delay(5000)).ConfigureAwait(false) != t) { Resolver.Forget(t); return; }
                    int n = await t.ConfigureAwait(false);
                    if (n == 0) return;
                    len += n;
                }
                string reply;
                try { reply = execute(Encoding.UTF8.GetString(buf, 0, len).TrimEnd('\r', '\n')); }
                catch (Exception e) { Log.Write("Komut hatası: " + e); reply = "HATA\nBeklenmeyen bir hata oluştu, günlüğe bak."; }
                byte[] b = Encoding.UTF8.GetBytes(reply);
                await p.WriteAsync(b, 0, b.Length).ConfigureAwait(false);
                p.WaitForPipeDrain();
            }
        }
    }

    public static class PipeClient
    {
        /// <summary>Komutu gönderir. Hizmet yoksa TimeoutException atar, HATA cevabında InvalidOperationException.</summary>
        public static string Send(string command, string name = PipeServer.DefaultName)
        {
            using (var p = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                p.Connect(2000);
                byte[] b = Encoding.UTF8.GetBytes(command.Replace("\r", " ").Replace("\n", " ") + "\n");
                p.Write(b, 0, b.Length);
                string text = new StreamReader(p, Encoding.UTF8).ReadToEnd();
                int nl = text.IndexOf('\n');
                string head = nl < 0 ? text : text.Substring(0, nl), body = nl < 0 ? "" : text.Substring(nl + 1);
                if (head == "HATA") throw new InvalidOperationException(body);
                if (head != "TAMAM") throw new IOException("Hizmetten cevap alınamadı.");
                return body;
            }
        }
    }
}
