using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace W5lf
{
    /// <summary>Panel ve saat yanı simgesi. Bütün işi hizmet yapar, burası yalnızca komut gönderir.</summary>
    public sealed class Panel
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        readonly string pipe;
        readonly Window window;
        readonly WinForms.NotifyIcon tray;
        readonly DispatcherTimer timer;
        readonly UIElement installView, mainView, conflictBox, updateBox, rivalBox;
        readonly FrameworkElement eyeLeft, eyeRight;
        readonly System.Windows.Shapes.Shape moon;
        readonly Style quiet, row;
        readonly Button power, installButton, migrateButton, addButton, checkButton, testButton, logButton, uninstallButton, updateButton, updateCheckButton;
        readonly CheckBox discord, roblox, autoStart, bridgeBox;
        readonly TextBlock stateText, stateHint, installNote, conflictText, rivalText, siteHint, siteNote, bridgeNote, errorText, updateText, versionText;
        readonly TextBox siteBox, output;
        readonly TextBlock verifyNote;
        readonly TextBox hashBox;
        readonly Button verifyButton;
        readonly ComboBox method;
        readonly TextBlock methodNote;
        readonly StackPanel sites;
        readonly UIElement restartBox, suggestBox;
        readonly TextBlock restartText;
        readonly WrapPanel suggest;
        string sitesShown, force; // force: denetimi geçmeyen ama "Yine de ekle" denebilecek adres
        bool? eyesOpen;
        bool enabled, showing, quitting, toldTray, polling;
        int busy, misses;
        bool? bridgeWas;
        DateTime discordChecked;
        string toldVersion = "", rivalsNow = "", rivalsSeen = "", toldRivals = "";

        T Get<T>(string name) where T : class { return (T)window.FindName(name); }

        public Panel(string pipe)
        {
            this.pipe = pipe;
            Assembly me = Assembly.GetExecutingAssembly();
            using (Stream s = me.GetManifestResourceStream("Panel.xaml")) window = (Window)XamlReader.Load(s);
            using (Stream s = me.GetManifestResourceStream("w5lf.ico")) window.Icon = BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);

            installView = Get<UIElement>("InstallView"); mainView = Get<UIElement>("MainView"); conflictBox = Get<UIElement>("ConflictBox");
            eyeLeft = Get<FrameworkElement>("EyeLeft"); eyeRight = Get<FrameworkElement>("EyeRight"); moon = Get<System.Windows.Shapes.Shape>("Moon");
            quiet = (Style)window.FindResource("Quiet"); row = (Style)window.FindResource("Row"); errorText = Get<TextBlock>("ErrorText");
            window.SourceInitialized += delegate { DarkTitleBar(); };
            power = Get<Button>("Power"); installButton = Get<Button>("InstallButton"); migrateButton = Get<Button>("MigrateButton");
            addButton = Get<Button>("AddButton"); checkButton = Get<Button>("CheckButton"); testButton = Get<Button>("TestButton");
            logButton = Get<Button>("LogButton"); uninstallButton = Get<Button>("UninstallButton");
            discord = Get<CheckBox>("Discord"); roblox = Get<CheckBox>("Roblox"); autoStart = Get<CheckBox>("AutoStart"); bridgeBox = Get<CheckBox>("BridgeBox"); bridgeNote = Get<TextBlock>("BridgeNote");
            stateText = Get<TextBlock>("StateText"); stateHint = Get<TextBlock>("StateHint"); installNote = Get<TextBlock>("InstallNote");
            conflictText = Get<TextBlock>("ConflictText"); siteHint = Get<TextBlock>("SiteHint"); siteNote = Get<TextBlock>("SiteNote");
            siteBox = Get<TextBox>("SiteBox"); output = Get<TextBox>("Output"); sites = Get<StackPanel>("Sites");
            restartBox = Get<UIElement>("RestartBox"); restartText = Get<TextBlock>("RestartText"); suggestBox = Get<UIElement>("SuggestBox"); suggest = Get<WrapPanel>("Suggest");
            Get<Button>("RestartOk").Click += delegate { restartBox.Visibility = Visibility.Collapsed; };

            power.Click += async delegate { await Change(enabled ? "KAPAT" : "AC"); };
            rivalBox = Get<UIElement>("RivalBox"); rivalText = Get<TextBlock>("RivalText");
            Get<Button>("RivalOk").Click += delegate { rivalsSeen = rivalsNow; rivalBox.Visibility = Visibility.Collapsed; };
            updateBox = Get<UIElement>("UpdateBox"); updateText = Get<TextBlock>("UpdateText"); versionText = Get<TextBlock>("VersionText");
            updateButton = Get<Button>("UpdateButton"); updateCheckButton = Get<Button>("UpdateCheckButton");
            updateButton.Click += async delegate { updateButton.IsEnabled = false; await Change("GUNCELLE"); };
            updateCheckButton.Click += async delegate { updateCheckButton.IsEnabled = false; await Change("GUNCELLEME-BAK"); updateCheckButton.IsEnabled = true; };
            method = Get<ComboBox>("Method"); methodNote = Get<TextBlock>("MethodNote");
            method.Items.Add("Otomatik (önerilen)");
            foreach (Strategy s in Strategy.All) if (s != Strategy.Direct) method.Items.Add(s.Name);
            method.SelectionChanged += async delegate { if (!showing) await Change("YONTEM\t" + (method.SelectedIndex <= 0 ? "" : (string)method.SelectedItem)); };
            OnToggle(discord, async on => { await Change("DISCORD\t" + (on ? 1 : 0)); });
            OnToggle(roblox, async on => { await Change("ROBLOX\t" + (on ? 1 : 0)); });
            OnToggle(bridgeBox, async on =>
            {
                if (!on) await SetDiscord(false); // önce Discord'un ayarı, sonra köprü
                await Change("KOPRU\t" + (on ? 1 : 0));
            });
            OnToggle(autoStart, async on => { if (await Change("OTOMATIK\t" + (on ? 1 : 0)) && pipe == PipeServer.DefaultName) SetRun(on); });
            siteBox.TextChanged += delegate { SetForce(null); siteHint.Visibility = siteBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
            siteBox.KeyDown += async (o, e) => { if (e.Key == Key.Enter && addButton.IsEnabled) await Add(siteBox.Text); };
            addButton.Click += async delegate { await Add(siteBox.Text); };
            checkButton.Click += async delegate { await Check(); };
            verifyNote = Get<TextBlock>("VerifyNote"); hashBox = Get<TextBox>("HashBox"); verifyButton = Get<Button>("VerifyButton");
            verifyButton.Click += async delegate { await Verify(); };
            Get<Button>("SourceButton").Click += delegate { Open("https://github.com/" + UpdateKey.Repo); };
            Get<Button>("SecurityButton").Click += delegate { Open("https://github.com/" + UpdateKey.Repo + "/blob/main/SECURITY.md"); };
            testButton.Click += async delegate { await Test(); };
            logButton.Click += async delegate { await ShowLog(); };
            installButton.Click += async delegate { await Install(); };
            uninstallButton.Click += async delegate { await Uninstall(); };
            migrateButton.Click += async delegate { await Migrate(); };

            tray = new WinForms.NotifyIcon { Text = "W5LF DPI" };
            using (Stream s = me.GetManifestResourceStream("w5lf.ico")) tray.Icon = new System.Drawing.Icon(s, WinForms.SystemInformation.SmallIconSize);
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("Paneli aç", null, delegate { ShowWindow(); });
            menu.Items.Add("Aç / kapat", null, async delegate { await Change(enabled ? "KAPAT" : "AC"); });
            menu.Items.Add("Simgeyi kapat", null, delegate { Quit(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowWindow(); };
            tray.Visible = true;

            window.Closing += (o, e) =>
            {
                if (quitting) return;
                if (mainView.Visibility != Visibility.Visible) { Quit(); return; }
                e.Cancel = true;
                window.Hide();
                if (!toldTray) tray.ShowBalloonTip(4000, "W5LF DPI", "Saatin yanında duruyorum. Açmak için simgeye çift tıkla.", WinForms.ToolTipIcon.None);
                toldTray = true;
            };
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            timer.Tick += async delegate { if (busy == 0) await Refresh(); };
            timer.Start();
        }

        public async void Start(bool hidden)
        {
            if (!hidden) ShowWindow();
            await Refresh();
        }

        public void ShowWindow()
        {
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        // Click değil Checked/Unchecked: ekran okuyucular anahtarı Click oluşturmadan çevirir.
        void OnToggle(CheckBox box, Func<bool, Task> act)
        {
            RoutedEventHandler h = async delegate { if (!showing) await act(box.IsChecked == true); };
            box.Checked += h;
            box.Unchecked += h;
        }

        /// <summary>Hizmet güncellendiyse paneli de kurulu yeni sürümle yeniden açar.</summary>
        void Restart()
        {
            if (quitting || !File.Exists(Installer.ExePath)) return;
            using (Process me = Process.GetCurrentProcess())
                Process.Start(new ProcessStartInfo(Installer.ExePath, "--yeniden " + me.Id + " " + (window.IsVisible ? "--panel" : "--tray")) { UseShellExecute = false });
            Quit();
        }

        void Quit()
        {
            quitting = true;
            tray.Visible = false;
            tray.Dispose();
            Application.Current.Shutdown();
        }

        Task<string> Send(string cmd) { return Task.Run(() => PipeClient.Send(cmd, pipe)); }

        async Task Refresh()
        {
            if (polling) return;
            polling = true;
            string error = null;
            try { Show(await Send("DURUM")); misses = 0; }
            catch (Exception e) { error = e.Message; }
            polling = false;
            if (error == null) return;
            // Hizmet uzun süre yoksa Discord'u olmayan bir köprüye bakar bırakma.
            if (++misses == 8) { bridgeWas = null; await SetDiscord(false); }
            if (!Installer.Installed && pipe == PipeServer.DefaultName)
            {
                installView.Visibility = Visibility.Visible;
                mainView.Visibility = Visibility.Collapsed;
                SetEye(false);
                SetPower(null, false);
                stateText.Text = "W5LF DPI";
                stateHint.Text = "Henüz kurulu değil.";
                return;
            }
            installView.Visibility = Visibility.Collapsed;
            mainView.Visibility = Visibility.Visible;
            SetEye(false);
            SetPower(null, false);
            stateText.Text = "Hizmete ulaşılamıyor";
            stateHint.Text = "Birkaç saniye içinde düzelmezse bilgisayarı yeniden başlat.";
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        void DarkTitleBar()
        {
            int on = 1;
            IntPtr h = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            try { if (DwmSetWindowAttribute(h, 20, ref on, 4) != 0) DwmSetWindowAttribute(h, 19, ref on, 4); } // 19: eski Windows 10
            catch (DllNotFoundException) { }
        }

        /// <summary>Kurdun gözlerini açar ya da kapatır. Windows'ta animasyonlar kapalıysa hemen geçer.</summary>
        void SetEye(bool open)
        {
            if (eyesOpen == open) return;
            bool animate = eyesOpen != null && SystemParameters.ClientAreaAnimation;
            eyesOpen = open;
            double to = open ? 1 : 0;
            foreach (FrameworkElement eye in new[] { eyeLeft, eyeRight })
            {
                var scale = (ScaleTransform)eye.RenderTransform;
                if (scale.IsFrozen) eye.RenderTransform = scale = scale.Clone();
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(animate ? 280 : 0))
                    { EasingFunction = new System.Windows.Media.Animation.CubicEase() });
            }
            moon.Fill = new SolidColorBrush(open ? Color.FromRgb(0x33, 0x40, 0x74) : Color.FromRgb(0x1E, 0x28, 0x4A));
        }

        void SetPower(string text, bool primary)
        {
            power.Content = text;
            power.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            power.Style = (Style)window.FindResource(primary ? (object)"Primary" : typeof(Button));
        }

        void ShowError(string text)
        {
            errorText.Text = text ?? "";
            errorText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        void Show(string status)
        {
            string[][] rows = status.Split('\n').Select(l => l.Split('\t')).Where(r => r.Length > 1).ToArray();
            Func<string, string> v = k => { var r = rows.FirstOrDefault(x => x[0] == k); return r == null ? "" : r[1]; };
            installView.Visibility = Visibility.Collapsed;
            mainView.Visibility = Visibility.Visible;
            enabled = v("acik") == "1";
            bool running = v("calisiyor") == "1";
            SetEye(running);
            SetPower(enabled ? "Kapat" : "Aç", !enabled);
            stateText.Text = running ? "Çalışıyor" : enabled ? "Başlatılamadı" : "Kapalı";
            stateHint.Text = running ? "Yalnızca seçtiğin siteler buradan geçer." : enabled ? v("hata") : "Siteler normal yoldan gidiyor.";
            bool bridgeOn = v("kopru") == "1", bridgeUp = bridgeOn && v("kopru-calisiyor") == "1";
            bridgeNote.Text = bridgeOn && !bridgeUp ? v("kopru-hata") : bridgeUp ? "Açık. Discord'u tamamen kapatıp yeniden aç." : "Discord güncelleme ekranında takılıyorsa aç.";
            // Discord kapanırken ayar dosyasını kendi bildiğiyle yeniden yazabilir; arada bir yeniden bak.
            if (bridgeWas != bridgeUp || (DateTime.UtcNow - discordChecked).TotalSeconds > 30) { bridgeWas = bridgeUp; Resolver.Forget(SetDiscord(bridgeUp)); }
            tray.Text = "W5LF DPI: " + stateText.Text;
            showing = true;
            discord.IsChecked = v("discord") == "1";
            roblox.IsChecked = v("roblox") == "1";
            autoStart.IsChecked = v("otomatik") == "1";
            bridgeBox.IsChecked = v("kopru") == "1";
            if (!method.IsDropDownOpen) method.SelectedItem = v("yontem").Length > 0 ? v("yontem") : method.Items[0];
            showing = false;
            methodNote.Text = v("yontem").Length > 0 ? "Yalnızca bu yöntem kullanılır. Bir site açılmazsa Otomatik yap."
                : "Çalışmayan yöntemin yerine kendiliğinden başkasına geçer." + (v("yontem-simdi").Length > 0 ? " Şu an: " + v("yontem-simdi") : "");
            var taken = new[] { v("discord-cakisma") == "1" ? "Discord" : null, v("roblox-cakisma") == "1" ? "Roblox" : null }.Where(x => x != null).ToArray();
            conflictBox.Visibility = taken.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            // Geçiş düğmesi yalnızca EMYDPI'ı durdurur; başka program açıkken işe yaramaz, hosts satırları geri gelir.
            string holder = v("cakisma-sahibi");
            bool other = holder.Length > 0 && holder != "EMYDPI";
            migrateButton.Visibility = other ? Visibility.Collapsed : Visibility.Visible;
            conflictText.Text = string.Join(" ve ", taken) + (other
                ? " şu an başka bir programdan geçiyor: " + holder + ". W5LF DPI'ın devralması için önce o programı kapat ya da kaldır."
                : " şu an EMYDPI ya da eski bir hosts kaydı tarafından yönlendiriliyor. W5LF DPI onlara dokunmuyor, eklediğin siteler çalışır.");

            rivalsNow = v("rakip");
            if (rivalsNow.Length == 0) rivalsSeen = ""; // kapanıp yeniden açılırsa yine uyar
            rivalBox.Visibility = rivalsNow.Length > 0 && rivalsNow != rivalsSeen ? Visibility.Visible : Visibility.Collapsed;
            rivalText.Text = "Aynı işi yapan başka program açık: " + rivalsNow + ". Siteler yavaşlar ya da açılmazsa onu kapat.";
            if (rivalsNow.Length > 0 && rivalsNow != toldRivals && !window.IsVisible)
                tray.ShowBalloonTip(5000, "W5LF DPI", "Aynı işi yapan başka program açık: " + rivalsNow + ". İkisi çakışabilir.", WinForms.ToolTipIcon.None);
            toldRivals = rivalsNow;

            string next = v("yeni-surum"), state = v("guncelleme");
            bool working = state.EndsWith("…", StringComparison.Ordinal);
            updateBox.Visibility = next.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            updateText.Text = working || state.Length > 0 ? state : "Yeni sürüm hazır: " + next;
            updateButton.IsEnabled = !working;
            versionText.Text = "Sürüm " + v("surum") + (next.Length == 0 && state.Length > 0 ? ". " + state : "");
            if (next.Length > 0 && next != toldVersion) { toldVersion = next; tray.ShowBalloonTip(5000, "W5LF DPI", "Yeni sürüm hazır: " + next + ". Güncellemek için paneli aç.", WinForms.ToolTipIcon.None); }
            if (v("surum") != Updater.Current.ToString() && pipe == PipeServer.DefaultName) { Restart(); return; }

            // Yalnızca değişince yeniden kur; yoksa klavye odağı her yenilemede kaybolur.
            string[][] mine = rows.Where(x => x[0] == "site").ToArray();
            string key = string.Join("\n", mine.Select(r => string.Join("\t", r)));
            if (key == sitesShown) return;
            sitesShown = key;
            sites.Children.Clear();
            foreach (string[] r in mine) sites.Children.Add(SiteRow(r[1], r.Length > 2 && r[2] == "1"));
            suggest.Children.Clear();
            foreach (string[] s in Domains.Suggested.Where(s => Domains.Match(s[1], mine.Select(r => r[1])) == null)) suggest.Children.Add(SuggestButton(s[0], s[1]));
            suggestBox.Visibility = suggest.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        UIElement SuggestButton(string name, string site)
        {
            var b = new Button { Content = name, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 8), ToolTip = site };
            System.Windows.Automation.AutomationProperties.SetName(b, name + " ekle");
            b.Click += async delegate { if (addButton.IsEnabled) { siteBox.Text = site; await Add(site); } };
            return b;
        }

        UIElement SiteRow(string site, bool conflict)
        {
            var line = new DockPanel();
            var del = new Button { Content = "Sil", Style = quiet, Margin = new Thickness(12, 0, -2, 0) };
            System.Windows.Automation.AutomationProperties.SetName(del, site + " sitesini sil");
            del.Click += async delegate { await Change("SIL\t" + site); };
            DockPanel.SetDock(del, Dock.Right);
            line.Children.Add(del);
            string shown = site;
            try { shown = new System.Globalization.IdnMapping().GetUnicode(site); } catch (ArgumentException) { }
            line.Children.Add(new TextBlock
            {
                Text = shown + (conflict ? "  (başka program yönlendiriyor)" : ""),
                FontSize = 15,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            return new Border { Style = row, Padding = new Thickness(0, 8, 0, 8), Child = line };
        }

        async Task<bool> Change(string cmd)
        {
            busy++;
            string error = null;
            ShowError(null);
            try { Show(await Send(cmd)); }
            catch (InvalidOperationException e) { error = e.Message; }
            catch (Exception) { error = "Hizmete ulaşılamıyor."; }
            busy--;
            if (error != null)
            {
                if (cmd.StartsWith("EKLE", StringComparison.Ordinal)) siteNote.Text = error; else ShowError(error);
                await Refresh();
            }
            return error == null;
        }

        void SetForce(string text)
        {
            force = text;
            addButton.Content = text == null ? "Ekle" : "Yine de ekle";
        }

        /// <summary>Önce denetler. Site zaten açılıyorsa ya da açılamıyorsa eklemez; ikinci tıklama yine de ekler.</summary>
        async Task Add(string text)
        {
            bool forced = force != null && force == text;
            string name = text.Trim();
            restartBox.Visibility = Visibility.Collapsed;
            siteNote.Text = forced ? "" : "Denetleniyor…";
            addButton.IsEnabled = checkButton.IsEnabled = false;
            busy++;
            try
            {
                if (!forced)
                {
                    string[] r = (await Send("DENETLE\t" + text.Replace("\t", " "))).Split('\t');
                    name = r[1];
                    if (siteBox.Text != text) { siteNote.Text = ""; return; } // denetim sürerken adres değişti
                    if (r[0] != "CanOpen")
                    {
                        siteNote.Text = r[2] + " Eklenmedi.";
                        SetForce(text);
                        return;
                    }
                }
                if (!await Change("EKLE\t" + text.Replace("\t", " "))) return;
                siteBox.Clear();
                siteNote.Text = "";
                restartText.Text = (forced ? "Site" : name) + " eklendi. Tarayıcının bütün pencerelerini kapatıp yeniden aç; yoksa eski engel sayfası görünebilir.";
                restartBox.Visibility = Visibility.Visible;
            }
            catch (InvalidOperationException e) { siteNote.Text = e.Message; }
            catch (Exception) { siteNote.Text = "Hizmete ulaşılamıyor."; }
            finally { busy--; addButton.IsEnabled = checkButton.IsEnabled = true; }
        }

        async Task Check()
        {
            busy++;
            checkButton.IsEnabled = false;
            siteNote.Text = "Denetleniyor…";
            try { siteNote.Text = (await Send("DENETLE\t" + siteBox.Text.Replace("\t", " "))).Split('\t')[2]; }
            catch (InvalidOperationException e) { siteNote.Text = e.Message; }
            catch (Exception) { siteNote.Text = "Hizmete ulaşılamıyor."; }
            checkButton.IsEnabled = true;
            busy--;
        }

        async Task Test()
        {
            busy++;
            testButton.IsEnabled = false;
            output.Visibility = Visibility.Visible;
            output.Text = "Test ediliyor…";
            try
            {
                var b = new StringBuilder();
                foreach (string line in (await Send("TEST")).Split('\n'))
                {
                    string[] p = line.Split('\t');
                    if (p.Length < 5) continue;
                    b.AppendLine(p[0] == "CanOpen" ? "✓ " + p[1] + ": açılıyor, " + p[4] + " ms (" + p[3] + ")" : "✗ " + p[1] + ": " + p[2]);
                }
                output.Text = b.Length == 0 ? "Seçili site yok." : b.ToString().TrimEnd();
            }
            catch (Exception) { output.Text = "Test tamamlanamadı, hizmete ulaşılamıyor."; }
            testButton.IsEnabled = true;
            busy--;
        }

        void Open(string url)
        {
            try { using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })) { } } // tarayıcı zaten açıksa null döner
            catch (Win32Exception) { ShowError("Tarayıcı açılamadı. Adres: " + url); }
        }

        async Task Verify()
        {
            verifyButton.IsEnabled = false;
            verifyNote.Text = "Doğrulanıyor…";
            try
            {
                string hash = await Task.Run(() => FileCheck.Hash(Assembly.GetExecutingAssembly().Location));
                hashBox.Text = "SHA-256: " + hash;
                hashBox.Visibility = Visibility.Visible;
                FileCheck.Result r = await FileCheck.RunAsync(hash, Updater.Current);
                verifyNote.Text = r.Message;
                verifyNote.Foreground = (Brush)window.FindResource(r.Ok ? "Snow" : "Amber");
            }
            catch (IOException e) { verifyNote.Text = "Dosya okunamadı: " + e.Message; }
            finally { verifyButton.IsEnabled = true; }
        }

        async Task ShowLog()
        {
            output.Visibility = Visibility.Visible;
            try { output.Text = await Send("GUNLUK"); if (output.Text.Length == 0) output.Text = "Günlük boş."; }
            catch (Exception) { output.Text = "Günlük okunamadı."; }
            output.ScrollToEnd();
        }

        /// <summary>Kendini yönetici izniyle çalıştırır. İzin verilmezse false.</summary>
        async Task<bool> Elevated(string args)
        {
            busy++;
            bool ok = false;
            try
            {
                var info = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, args) { UseShellExecute = true, Verb = "runas" };
                ok = await Task.Run(() => { using (Process p = Process.Start(info)) { p.WaitForExit(); return p.ExitCode == 0; } });
            }
            catch (Win32Exception) { }
            busy--;
            return ok;
        }

        async Task Install()
        {
            installButton.IsEnabled = false;
            installNote.Text = "Kuruluyor…";
            bool ok = await Elevated("--install " + WindowsIdentity.GetCurrent().User.Value);
            installNote.Text = ok ? "" : "Kurulum tamamlanmadı.";
            installButton.IsEnabled = true;
            if (ok) SetRun(true);
            await Refresh();
        }

        async Task Uninstall()
        {
            if (MessageBox.Show(window, "W5LF DPI kaldırılsın mı? Ayarların ve site listen de silinir.", "W5LF DPI", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!await Elevated("--uninstall")) { await Refresh(); return; }
            SetRun(false);
            await SetDiscord(false);
            MessageBox.Show(window, "W5LF DPI kaldırıldı.", "W5LF DPI");
            Quit();
        }

        async Task Migrate()
        {
            string text = "Discord ve Roblox'u W5LF DPI devralsın mı?\n\n" +
                "• EMYDPI durdurulur ve otomatik başlaması kapatılır.\n" +
                "• EMYDPI'ın hosts satırları ve DNS kuralı kaldırılır, önce yedekleri alınır.\n" +
                "• EMYDPI'ın dosyaları silinmez.\n\nDiscord ve Roblox bağlantısı kısa süre kesilebilir.";
            if (MessageBox.Show(window, text, "W5LF DPI", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            migrateButton.IsEnabled = false;
            if (await Elevated("--migrate")) await Change("YENILE");
            migrateButton.IsEnabled = true;
        }

        Task SetDiscord(bool on)
        {
            discordChecked = DateTime.UtcNow;
            if (pipe != PipeServer.DefaultName) return Task.FromResult(0); // deneme hizmeti gerçek Discord'a dokunmaz
            return Task.Run(() => DiscordSettings.Set(on));
        }

        static void SetRun(bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (on) k.SetValue("W5LF DPI", "\"" + Installer.ExePath + "\" --tray"); else k.DeleteValue("W5LF DPI", false);
        }
    }
}
