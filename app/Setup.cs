// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace SwarlexEasyDpi
{
    internal sealed class SetupOptions
    {
        public bool DesktopShortcut = true, StartMenuShortcut = true, Autostart = true, Launch = true;
        public string Lang;   // sihirbazda dil secildiyse (yoksa Windows dili izlenir)
    }

    // Kurulum/kaldirma: Program Files'a kopya (Program.cs), Program Ekle/Kaldir kaydi, kisayollar, Windows ile
    // baslatma; kaldirici bunlari ve guvenlik duvari kurali, Defender istisnasi, surucu ve klasoru temizler.
    internal static class Installer
    {
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SwarlexEasyDpi";
        static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "SwarlexEasyDpi.lnk"); } }
        static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "SwarlexEasyDpi.lnk"); } }

        // Kopyalamadan sonra: kayit, kisayollar, gorev. Hata metni ya da null (kopya zaten yapildi).
        public static string AfterCopy(SetupOptions o)
        {
            var errors = new List<string>();
            try { WriteUninstallEntry(); } catch (Exception ex) { errors.Add("uninstall: " + ex.Message); }
            // isaretli olanlar kurulur, isareti kaldirilanlar (yeniden kurulumda) kaldirilir
            try { if (o.StartMenuShortcut) CreateShortcut(StartMenuLink, Paths.InstalledExe); else if (File.Exists(StartMenuLink)) File.Delete(StartMenuLink); } catch (Exception ex) { errors.Add("start menu: " + ex.Message); }
            try { if (o.DesktopShortcut) CreateShortcut(DesktopLink, Paths.InstalledExe); else if (File.Exists(DesktopLink)) File.Delete(DesktopLink); } catch (Exception ex) { errors.Add("desktop: " + ex.Message); }
            try { if (o.Autostart) { if (TrayApp.CreateAutostartTask() != 0) errors.Add("autostart"); } else TrayApp.DeleteAutostartTask(); } catch (Exception ex) { errors.Add("autostart: " + ex.Message); }
            if (errors.Count > 0) Log.Write("Kurulum uyarilari: " + string.Join("; ", errors.ToArray()));
            return errors.Count > 0 ? string.Join("\n", errors.ToArray()) : null;
        }

        // Sihirbazin baslangic secenekleri: kurulu bir surum varsa onun su anki hali (kisayollar, gorev),
        // yoksa (ilk kurulum) varsayilanlar.
        public static SetupOptions CurrentOptions()
        {
            var o = new SetupOptions();
            try
            {
                if (!File.Exists(Paths.InstalledExe)) return o;
                o.StartMenuShortcut = File.Exists(StartMenuLink);
                o.DesktopShortcut = File.Exists(DesktopLink);
                o.Autostart = TrayApp.AutostartTaskExists();
            }
            catch (Exception) { }
            return o;
        }

        // Kurulu exe'den calisan kopyalari kapatir (ayni adli baska bir program degil). Surucu da kaldirilir:
        // zorla kapatilan surec onu yuklu birakir.
        public static void CloseRunning()
        {
            int me = Process.GetCurrentProcess().Id;
            bool any = false;
            foreach (var p in Process.GetProcessesByName("SwarlexEasyDpi"))
            {
                try
                {
                    if (p.Id != me && string.Equals(p.MainModule.FileName, Paths.InstalledExe, StringComparison.OrdinalIgnoreCase))
                    { p.Kill(); p.WaitForExit(5000); any = true; }
                }
                catch (Exception) { }
                finally { p.Dispose(); }
            }
            if (any) { Log.Write("Calisan surum kapatildi"); try { Engine.StopOwnDriver(); } catch (Exception) { } }
        }

        static void WriteUninstallEntry()
        {
            using (var k = Registry.LocalMachine.CreateSubKey(UninstallKey))
            {
                string exe = Paths.InstalledExe;
                k.SetValue("DisplayName", "SwarlexEasyDpi");
                // kurulu dosyanin surumu (daha yeni bir kurulumun ustune kopyalanmaz)
                k.SetValue("DisplayVersion", (Updater.Norm(FileVersionInfo.GetVersionInfo(exe).ProductVersion) ?? Updater.Current).ToString(3));
                k.SetValue("Publisher", "swarlex");
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", Paths.Dir);
                k.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                k.SetValue("QuietUninstallString", "\"" + exe + "\" --uninstall --quiet");
                k.SetValue("URLInfoAbout", "https://github.com/swarlex/SwarlexEasyDpi");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                try { k.SetValue("EstimatedSize", (int)(new FileInfo(exe).Length / 1024) + 1024, RegistryValueKind.DWord); } catch (Exception) { }
            }
        }

        // Kurulu surum basladiginda (guncellemeden sonra da): kayit varsa surumu guncel tut.
        public static void RefreshUninstallEntry()
        {
            try
            {
                // 1.1.5 ve oncesinden guncelleyenlerde kayit yok: olustur (Program Ekle/Kaldir'da gorunsun)
                using (var k = Registry.LocalMachine.OpenSubKey(UninstallKey, true))
                    if (k == null) { WriteUninstallEntry(); return; }
                using (var k = Registry.LocalMachine.OpenSubKey(UninstallKey, true))
                    if (k != null && (k.GetValue("DisplayVersion") as string) != Updater.Current.ToString(3)) k.SetValue("DisplayVersion", Updater.Current.ToString(3));
            }
            catch (Exception) { }
        }

        // WScript.Shell ile .lnk (COM, gec baglama: ek referans gerekmez).
        static void CreateShortcut(string lnk, string target)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object sh = Activator.CreateInstance(t), s = null;
            try
            {
                s = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                Type st = s.GetType();
                st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, s, new object[] { target });
                st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, s, new object[] { Path.GetDirectoryName(target) });
                st.InvokeMember("IconLocation", BindingFlags.SetProperty, null, s, new object[] { target + ",0" });
                st.InvokeMember("Description", BindingFlags.SetProperty, null, s, new object[] { "SwarlexEasyDpi" });
                st.InvokeMember("Save", BindingFlags.InvokeMethod, null, s, null);
            }
            finally
            {
                if (s != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(s);
                System.Runtime.InteropServices.Marshal.ReleaseComObject(sh);
            }
        }

        // Kaldir: calisan kopyalari kapat, surucu/gorev/kural/istisna/kisayol/kayit temizle, klasoru sil
        // (calisan exe kendini silemez: kapandiktan sonra cmd siler). 0 = tamam, 1 = vazgecildi.
        public static int Uninstall(bool quiet)
        {
            if (!quiet && System.Windows.Forms.MessageBox.Show(Strings.T("unConfirm"), "SwarlexEasyDpi",
                    System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Question) != System.Windows.Forms.DialogResult.Yes)
                return 1;
            Log.Write("Kaldiriliyor");
            CloseRunning();
            try { Engine.StopOwnDriver(); } catch (Exception) { }
            try { TrayApp.DeleteAutostartTask(); } catch (Exception) { }
            try { LanShare.RemoveFirewall(); } catch (Exception) { }
            try { string o; TrayApp.RunPowerShell("Remove-MpPreference -ExclusionPath $env:SEDPI_PATH -EA SilentlyContinue", Paths.Dir, out o); } catch (Exception) { }
            foreach (var l in new[] { StartMenuLink, DesktopLink }) try { if (File.Exists(l)) File.Delete(l); } catch (Exception) { }
            try { Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false); } catch (Exception) { }
            // once mesaj: acik kaldigi surece exe kilitli olur; silme ondan sonra baslar
            if (!quiet) System.Windows.Forms.MessageBox.Show(Strings.T("unDone"), "SwarlexEasyDpi",
                System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
            // klasor (ayarlar, kayit, motor dosyalari ve bu exe): bu surec kapandiktan ~3 sn sonra. Yol sabit Program Files.
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    "/c ping 127.0.0.1 -n 4 >nul & rmdir /s /q \"" + Paths.Dir + "\"")
                { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory };
                Process.Start(psi).Dispose();
            }
            catch (Exception ex) { Log.Write("Klasor silinemedi: " + ex.Message); }
            return 0;
        }
    }

    // Kurulum sihirbazi: Hos geldin (dil) > Secenekler > Bitti. Kurulum "Kur"a basinca install ile yapilir.
    internal sealed class SetupWindow : Window
    {
        readonly Func<SetupOptions, string> install;   // hata metni ya da null
        SetupOptions opts = new SetupOptions();
        readonly Version installed;   // kurulu surum (guncelleme) ya da null
        readonly bool light;
        readonly Brush bg, fg, muted, card, accent;
        readonly Border body;
        readonly StackPanel buttons;
        int page;
        bool busy;   // kurulum suruyor: pencere kapatilamaz
        public bool Installed { get; private set; }
        public SetupOptions Options { get { return opts; } }

        // installed: kurulu surum (guncelleme/yeniden kurulum) ya da null (ilk kurulum); start: baslangic secenekleri.
        public SetupWindow(Func<SetupOptions, string> install, Version installed = null, SetupOptions start = null)
        {
            this.install = install;
            this.installed = installed;
            if (start != null) opts = start;
            light = AppsLight();
            bg = Solid(light ? 0xF3F3F3 : 0x202020); fg = Solid(light ? 0x1B1B1B : 0xF2F2F2);
            muted = Solid(light ? 0x5F5F5F : 0xA8A8A8); card = Solid(light ? 0xFFFFFF : 0x2B2B2B);
            accent = Solid(0x3FD16A);
            Title = "SwarlexEasyDpi";
            Width = 560; Height = 430; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = bg; FontFamily = new FontFamily("Segoe UI"); FontSize = 13.5; Foreground = fg;
            try { Icon = Logo(64); } catch (Exception) { }
            var root = new DockPanel { Margin = new Thickness(28, 24, 28, 20) };
            buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);
            body = new Border();
            root.Children.Add(body);
            Content = root;
            ShowPage(0);
        }

        static bool AppsLight()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                { var v = k == null ? null : k.GetValue("AppsUseLightTheme"); return !(v is int) || (int)v == 1; }
            }
            catch (Exception) { return true; }
        }

        static SolidColorBrush Solid(int rgb) { var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); b.Freeze(); return b; }

        static BitmapSource Logo(int size)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = new MemoryStream(Art.Png(size, Art.Green));
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit(); bmp.Freeze();
            return bmp;
        }

        TextBlock Text(string s, double size, bool bold, Brush color)
        {
            return new TextBlock { Text = s, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = color, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        }

        Button Btn(string s, bool primary, RoutedEventHandler click)
        {
            var b = new Button { Content = s, MinWidth = 96, Height = 32, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(14, 0, 14, 0),
                Background = primary ? accent : card, Foreground = primary ? Solid(0x0B2414) : fg, BorderBrush = primary ? accent : Solid(light ? 0xD0D0D0 : 0x3A3A3A),
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal, Cursor = System.Windows.Input.Cursors.Hand };
            b.Click += click;
            return b;
        }

        CheckBox Check(string s, bool on, Action<bool> set)
        {
            var c = new CheckBox { Content = new TextBlock { Text = s, Foreground = fg, TextWrapping = TextWrapping.Wrap }, IsChecked = on, Margin = new Thickness(0, 6, 0, 6), VerticalContentAlignment = VerticalAlignment.Center };
            c.Checked += delegate { set(true); }; c.Unchecked += delegate { set(false); };
            return c;
        }

        void ShowPage(int p)
        {
            page = p;
            buttons.Children.Clear();
            var s = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
            head.Children.Add(new Image { Source = Logo(64), Width = 40, Height = 40, Margin = new Thickness(0, 0, 12, 0) });
            var ht = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            ht.Children.Add(new TextBlock { Text = "SwarlexEasyDpi", FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = fg });
            ht.Children.Add(new TextBlock { Text = Strings.T("suVersion", Updater.Current.ToString(3)), Foreground = muted, FontSize = 12 });
            head.Children.Add(ht);
            s.Children.Add(head);

            if (p == 0)
            {
                s.Children.Add(Text(Strings.T(installed != null ? "suWelcomeUpdate" : "suWelcome"), 15, true, fg));
                if (installed != null) s.Children.Add(Text(Strings.T(installed < Updater.Current ? "suUpgrade" : installed > Updater.Current ? "suNewerInstalled" : "suReinstall", installed.ToString(3), Updater.Current.ToString(3)), 13.5, true, accent));
                s.Children.Add(Text(Strings.T("suIntro"), 13.5, false, fg));
                s.Children.Add(Text(Strings.T("suAv"), 12.5, false, muted));
                var langs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
                langs.Children.Add(new TextBlock { Text = Strings.T("suLanguage"), Foreground = muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                foreach (var l in Strings.Languages)
                {
                    string code = l[0];
                    var b = Btn(l[1], Strings.Lang == code, delegate { Strings.Load(code); opts.Lang = code; ShowPage(0); });
                    b.Margin = new Thickness(0, 0, 8, 0); b.Height = 28; b.MinWidth = 80;
                    langs.Children.Add(b);
                }
                s.Children.Add(langs);
                buttons.Children.Add(Btn(Strings.T("suCancel"), false, delegate { Close(); }));
                buttons.Children.Add(Btn(Strings.T("suNext"), true, delegate { ShowPage(1); }));
            }
            else if (p == 1)
            {
                s.Children.Add(Text(Strings.T("suOptions"), 15, true, fg));
                s.Children.Add(Check(Strings.T("suDesktop"), opts.DesktopShortcut, delegate(bool v) { opts.DesktopShortcut = v; }));
                s.Children.Add(Check(Strings.T("suStartMenu"), opts.StartMenuShortcut, delegate(bool v) { opts.StartMenuShortcut = v; }));
                s.Children.Add(Check(Strings.T("suAutostart"), opts.Autostart, delegate(bool v) { opts.Autostart = v; }));
                s.Children.Add(Check(Strings.T("suLaunch"), opts.Launch, delegate(bool v) { opts.Launch = v; }));
                s.Children.Add(Text(Strings.T("suFolder", Paths.Dir), 12.5, false, muted));
                buttons.Children.Add(Btn(Strings.T("suBack"), false, delegate { ShowPage(0); }));
                buttons.Children.Add(Btn(Strings.T(installed != null && installed < Updater.Current ? "suUpdate" : "suInstall"), true, delegate { DoInstall(); }));
            }
            else
            {
                s.Children.Add(Text(Strings.T("suDone"), 15, true, fg));
                s.Children.Add(Text(Strings.T(opts.Launch ? "suDoneLaunch" : "suDoneNoLaunch"), 13.5, false, fg));
                s.Children.Add(Text(Strings.T("suUninstallHint"), 12.5, false, muted));
                buttons.Children.Add(Btn(Strings.T("suFinish"), true, delegate { Close(); }));
            }
            body.Child = s;
        }

        // Kurulum arka planda (calisan surumu kapatmak ve surucuyu durdurmak saniyeler surebilir; pencere donmasin).
        // install istisna atarsa kopya yapilamadi (kurulum basarisiz); dondurdugu metin yalniz uyaridir.
        void DoInstall()
        {
            buttons.IsEnabled = false;
            busy = true;
            Cursor = System.Windows.Input.Cursors.Wait;
            var t = new System.Threading.Thread(delegate()
            {
                string err = null, fail = null;
                try { err = install(opts); }
                catch (Exception ex) { fail = ex.Message; Log.Write("Kurulum basarisiz: " + ex.Message); }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    busy = false;
                    Cursor = null;
                    buttons.IsEnabled = true;
                    if (fail != null)
                    {
                        MessageBox.Show(this, Strings.T("suFailed", fail), "SwarlexEasyDpi", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }
                    Installed = true;
                    if (err != null) MessageBox.Show(this, Strings.T("suWarnings", err), "SwarlexEasyDpi", MessageBoxButton.OK, MessageBoxImage.Warning);
                    ShowPage(2);
                }));
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);   // kisayollar icin COM (WScript.Shell)
            t.Start();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (busy) e.Cancel = true;   // yarim kurulum birakilmasin
            base.OnClosing(e);
        }

        // Testler: sayfayi PNG olarak cizer.
        public void RenderPage(int p, string path)
        {
            ShowPage(p);
            var root = (FrameworkElement)Content;
            root.Measure(new Size(Width - 16, Height - 39));
            root.Arrange(new Rect(0, 0, Width - 16, Height - 39));
            root.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)(Width - 16), (int)(Height - 39), 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) dc.DrawRectangle(bg, null, new Rect(0, 0, Width, Height));
            rtb.Render(dv); rtb.Render(root);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var f = File.Create(path)) enc.Save(f);
        }
    }
}
