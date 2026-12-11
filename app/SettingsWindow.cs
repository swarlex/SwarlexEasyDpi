// SPDX-License-Identifier: GPL-3.0-or-later
// Ayarlar penceresi: kendi baslik cubugu (ortada logo), solda sayfalar (Genel, Baglanti, Sorun giderme, Hakkinda),
// sagda her ayar bir kartta, basliklar altinda gruplu ve hemen uygulanir (Kaydet yok). Windows 11 Ayarlar'i gibi;
// duzen ve yapi taslari SwarlexBattery'nin ayarlar penceresinden (ayni yazar, GPL-3.0).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace SwarlexEasyDpi
{
    internal sealed partial class TrayApp
    {
        SettingsView settingsView;

        void OpenSettings(string page)
        {
            if (settingsView == null) settingsView = new SettingsView(this, settings);
            settingsView.Show(page);
        }

        // app null: onizleme (testler PNG cizer; eylemler calismaz)
        internal sealed class SettingsView
        {
            readonly TrayApp app;
            readonly Settings s;
            Window win; IntPtr hwnd;
            Grid root; Border contentBox, indicator; StackPanel nav; ScrollViewer body; Canvas navCanvas;
            string page = "general", shownPage;
            double indicatorTop = -1;
            Popup openList;     // acik bir acilir liste: yeniden cizim onu kaybettirmesin
            bool switching;     // anahtar kayiyor: yeniden cizim ve ikinci tiklama beklesin
            bool pending;       // bu arada gelen yenileme: liste kapaninca / anahtar bitince yapilir
            bool? light;
            Brush bg, content, card, line, control, fg, muted, hover, selected, accent, knob, onAccent;
            readonly FontFamily iconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            const string Repo = "https://github.com/swarlex/SwarlexEasyDpi";
            const double ItemH = 40, ItemGap = 4;

            static readonly string[][] Pages = {
                new[] { "general", "E713", "pgGeneral" }, new[] { "connection", "E774", "pgConnection" },
                new[] { "trouble", "E90F", "pgTrouble" }, new[] { "about", "E946", "pgAbout" } };

            public SettingsView(TrayApp app, Settings s) { this.app = app; this.s = s; }

            bool Animate { get { return s.Animation; } }
            bool Ready { get { return app != null && app.ready; } }
            bool Busy { get { return app == null || app.fixing; } }

            public void Show(string p)
            {
                if (p != null) page = p;
                ReadDefender();
                if (win == null) Create();
                Theme(); Render();
                if (!win.IsVisible) win.Show();
                if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
                win.Activate(); Win.ForceForeground(hwnd);
            }

            // durum ya da ayar degisti (menu, panel, arka plan isi)
            public void Refresh()
            {
                if (win == null || !win.IsVisible) return;
                if (switching || (openList != null && openList.IsOpen)) { pending = true; return; }
                pending = false;
                Theme(); Render();
            }

            public void Close() { if (win != null) win.Close(); }

            // ---------------------------------------------------------------- pencere
            void Create()
            {
                win = new Window { Width = 900, Height = 640, MinWidth = 680, MinHeight = 460, WindowStartupLocation = WindowStartupLocation.CenterScreen,
                                   FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), UseLayoutRounding = true };
                // kendi baslik cubugumuz: Windows pencereyi yine onunla tasir, yaslar, boyutlandirir
                WindowChrome.SetWindowChrome(win, new WindowChrome { CaptionHeight = 48, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0),
                                                                      CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
                win.SourceInitialized += (o, e) => { hwnd = new WindowInteropHelper(win).Handle; Win.FlyoutFrame(hwnd, light != true); };
                // kapaninca bellekte bir sey kalmasin: sonraki acilista bastan kurulur
                win.Closed += (o, e) => { win = null; hwnd = IntPtr.Zero; light = null; switching = false; shownPage = null; indicatorTop = -1; };
                win.StateChanged += (o, e) =>
                {
                    var f = SystemParameters.WindowResizeBorderThickness;   // buyutulunce Windows cerceveyi ekran disina koyar
                    root.Margin = win.WindowState == WindowState.Maximized ? new Thickness(f.Left + 4, f.Top + 4, f.Right + 4, f.Bottom + 4) : new Thickness(0);
                };
                root = new Grid();
                root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
                root.RowDefinitions.Add(new RowDefinition());
                root.Children.Add(TitleBar());
                var main = new Grid(); Grid.SetRow(main, 1);
                main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                main.ColumnDefinitions.Add(new ColumnDefinition());
                // sayfa listesi; secilinin vurgusu arkada (kayabilsin diye ayri)
                var navGrid = new Grid();
                navCanvas = new Canvas();
                indicator = new Border { Height = ItemH, Width = 230, CornerRadius = new CornerRadius(6) };
                indicator.Child = new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left };
                navCanvas.Children.Add(indicator);
                nav = new StackPanel();
                navGrid.Children.Add(navCanvas); navGrid.Children.Add(nav);
                main.Children.Add(new Border { Width = 250, Padding = new Thickness(10, 4, 10, 10), Child = navGrid });
                body = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
                contentBox = new Border { CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 8, 8), Child = body, ClipToBounds = true };
                Grid.SetColumn(contentBox, 1); main.Children.Add(contentBox);
                root.Children.Add(main);
                win.Content = root;
            }

            Grid TitleBar()
            {
                var g = new Grid();
                var name = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var logo = Logo(20); logo.Margin = new Thickness(0, 0, 6, 0); name.Children.Add(logo);
                name.Children.Add(new TextBlock { Text = "Swarlex", FontSize = 15, FontWeight = FontWeights.SemiBold, Tag = "fg" });
                name.Children.Add(new TextBlock { Text = "EasyDpi", FontSize = 15, FontWeight = FontWeights.SemiBold, Tag = "accent" });
                g.Children.Add(name);
                var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
                right.Children.Add(CaptionButton("E921", false, () => win.WindowState = WindowState.Minimized));
                right.Children.Add(CaptionButton("E922", false, () => win.WindowState = win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized));
                right.Children.Add(CaptionButton("E8BB", true, () => win.Close()));
                g.Children.Add(right);
                return g;
            }

            Border CaptionButton(string glyph, bool close, Action click)
            {
                var t = new TextBlock { Text = Char(glyph), FontFamily = iconFont, FontSize = 10, Tag = "fg", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var b = new Border { Width = 46, Height = 32, Child = t, Background = Brushes.Transparent };
                WindowChrome.SetIsHitTestVisibleInChrome(b, true);
                b.MouseEnter += (o, e) => { b.Background = close ? B(0xC42B1C) : hover; if (close) t.Foreground = Brushes.White; };
                bool down = false;   // basma burada baslamali (ustune birakilan degil)
                b.MouseLeftButtonDown += (o, e) => down = true;
                b.MouseLeave += (o, e) => { b.Background = Brushes.Transparent; t.Foreground = fg; down = false; };
                b.MouseLeftButtonUp += (o, e) => { if (down) { down = false; click(); } };
                return b;
            }

            static BitmapImage logo;
            static Image Logo(double size)
            {
                if (logo == null)
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit(); bmp.StreamSource = new MemoryStream(Art.Png(64, Art.Green)); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.EndInit(); bmp.Freeze();
                    logo = bmp;
                }
                var img = new Image { Source = logo, Width = size, Height = size };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                return img;
            }

            static string Char(string hex) { return ((char)Convert.ToInt32(hex, 16)).ToString(); }

            static Brush B(int rgb) { var b = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); b.Freeze(); return b; }
            static Brush A(byte a, int rgb) { var b = new SolidColorBrush(Color.FromArgb(a, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)); b.Freeze(); return b; }

            // panel gibi acik ya da koyu (tercih, yoksa gorev cubugu)
            void Theme()
            {
                bool l = s.Theme == "light" || (s.Theme == "auto" && Art.LightTaskbar());
                if (light == l) return;
                if (l) { bg = B(0xEEEEEE); content = B(0xF9F9F9); card = B(0xFFFFFF); line = B(0xE5E5E5); control = B(0xF6F6F6); fg = B(0x1B1B1B); muted = B(0x5D5D5D); hover = A(0x0D, 0); selected = A(0x12, 0); accent = B(0x1E9646); knob = B(0xFFFFFF); onAccent = B(0xFFFFFF); }
                else { bg = B(0x202020); content = B(0x1A1A1A); card = B(0x2B2B2B); line = B(0x323232); control = B(0x363636); fg = B(0xF2F2F2); muted = B(0xA0A0A0); hover = A(0x0F, 0xFFFFFF); selected = A(0x15, 0xFFFFFF); accent = B(0x3FD16A); knob = B(0x1B1B1B); onAccent = B(0x0B1A10); }
                light = l;
                win.Background = bg; win.Foreground = fg; contentBox.Background = content;
                indicator.Background = selected; ((Border)indicator.Child).Background = accent;
                foreach (var t in Find<TextBlock>(root.Children[0])) t.Foreground = (string)t.Tag == "accent" ? accent : fg;
                if (hwnd != IntPtr.Zero) Win.FlyoutFrame(hwnd, !l);
                // WPF'nin acik gri kaydirma cubugu yerine temanin renginde ince bir cubuk (panel gibi)
                const string bar = "<Style xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" TargetType=\"ScrollBar\">" +
                    "<Setter Property=\"Width\" Value=\"6\"/><Setter Property=\"MinWidth\" Value=\"6\"/><Setter Property=\"Margin\" Value=\"0,4,4,4\"/>" +
                    "<Setter Property=\"Template\"><Setter.Value><ControlTemplate TargetType=\"ScrollBar\">" +
                    "<Track x:Name=\"PART_Track\" IsDirectionReversed=\"True\" Orientation=\"Vertical\"><Track.Thumb><Thumb><Thumb.Template>" +
                    "<ControlTemplate TargetType=\"Thumb\"><Border CornerRadius=\"3\" Background=\"{0}\"/></ControlTemplate>" +
                    "</Thumb.Template></Thumb></Track.Thumb></Track></ControlTemplate></Setter.Value></Setter></Style>";
                win.Resources[typeof(ScrollBar)] = System.Windows.Markup.XamlReader.Parse(bar.Replace("{0}", l ? "#40000000" : "#50FFFFFF"));
            }

            static IEnumerable<T> Find<T>(DependencyObject o) where T : DependencyObject
            {
                var p = o as Panel;
                if (p != null) foreach (UIElement c in p.Children) foreach (var x in Find<T>(c)) yield return x;
                var d = o as Decorator;
                if (d != null && d.Child != null) foreach (var x in Find<T>(d.Child)) yield return x;
                if (o is T) yield return (T)o;
            }

            void Render()
            {
                win.Title = "SwarlexEasyDpi - " + Strings.T("settingsTitle");
                nav.Children.Clear();
                int index = Array.FindIndex(Pages, x => x[0] == page);
                if (index < 0) { index = 0; page = Pages[0][0]; }
                foreach (var pg in Pages) nav.Children.Add(NavItem(pg[0], pg[1], Strings.T(pg[2])));
                double top = index * (ItemH + ItemGap);
                if (indicatorTop >= 0 && indicatorTop != top && Animate)
                    indicator.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(indicatorTop, top, TimeSpan.FromMilliseconds(240)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
                else { indicator.BeginAnimation(Canvas.TopProperty, null); Canvas.SetTop(indicator, top); }
                indicatorTop = top;

                var box = new StackPanel { Margin = new Thickness(40, 26, 40, 36), MaxWidth = 820 };
                box.Children.Add(new TextBlock { Text = Strings.T(Pages[index][2]), Foreground = fg, FontSize = 30, FontWeight = FontWeights.SemiBold,
                                                 FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"), Margin = new Thickness(0, 0, 0, 14) });
                switch (page)
                {
                    case "connection": ConnectionPage(box); break;
                    case "trouble": TroublePage(box); break;
                    case "about": AboutPage(box); break;
                    default: GeneralPage(box); break;
                }
                bool fresh = shownPage != page;
                double offset = body.VerticalOffset;
                body.Content = box;
                if (fresh)
                {
                    body.ScrollToTop();
                    if (Animate)   // yeni sayfa asagidan gelir
                    {
                        var move = new TranslateTransform(); box.RenderTransform = move;
                        var d = TimeSpan.FromMilliseconds(220);
                        move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, d) { EasingFunction = new CubicEase() });
                        box.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d));
                    }
                }
                else body.ScrollToVerticalOffset(offset);   // yeniden cizim yeri korur
                shownPage = page;
            }

            void GoTo(string id) { Keyboard.ClearFocus(); if (page == id) return; page = id; ReadDefender(); Render(); }

            // Defender istisnasinin durumu: Sorun giderme sayfasi ilk acilinca bir kez, arka planda (cizim sirasinda degil)
            void ReadDefender() { if (app != null && page == "trouble") app.ReadDefenderState(); }

            // ---------------------------------------------------------------- sayfalar
            void GeneralPage(StackPanel p)
            {
                Section(p, Strings.T("secApp"));
                p.Children.Add(Card("F2B7", Strings.T("langLabel"), null, Choice(Strings.Languages.Select(x => new[] { x[0], x[1] }), Strings.Lang,
                    code => Do(a => a.SetLanguage(code)))));
                if (!Paths.Portable)   // tasinabilir: Windows ile baslatma yok (bkz. TrayApp)
                    p.Children.Add(Card("E7E8", Strings.T("startWithWindows"), Strings.T("startWithWindowsSub"), Switch(app != null && app.autostart, Ready, () => Do(a => a.ToggleAutostart()))));
                p.Children.Add(Card("E718", Strings.T("keepIcon"), Strings.T("keepIconSub"), Switch(s.KeepIcon, true, () => Do(a => { s.KeepIcon = !s.KeepIcon; s.Save(); a.tray.SetPromoted(s.KeepIcon); }))));
                Section(p, Strings.T("secLook"));
                p.Children.Add(Card("E771", Strings.T("themeLabel"), null, Choice(new[] { new[] { "auto", Strings.T("themeAuto") }, new[] { "dark", Strings.T("themeDark") }, new[] { "light", Strings.T("themeLight") } },
                    s.Theme == "dark" || s.Theme == "light" ? s.Theme : "auto", m => Do(a => { s.Theme = m; s.Save(); a.flyout.ThemeMode = m; a.flyout.Retheme(); }))));
                p.Children.Add(Card("E7B5", Strings.T("animation"), Strings.T("animationSub"), Switch(s.Animation, true, () => Do(a => { s.Animation = !s.Animation; s.Save(); a.flyout.Animate = s.Animation; }))));
                if (Paths.Portable) return;   // tasinabilir surum kendini guncellemez
                Section(p, Strings.T("secUpdates"));
                p.Children.Add(Card("E72C", Strings.T("autoUpdate"), Strings.T("autoUpdateSub"), Switch(s.AutoUpdate, true, () => Do(a =>
                {
                    s.AutoUpdate = !s.AutoUpdate; s.Save();
                    if (s.AutoUpdate) { a.updateTimer.Interval = TimeSpan.FromSeconds(2); a.updateTimer.Start(); } else a.updateTimer.Stop();
                }))));
                string busy = app == null ? null : app.updateBusy, res = app == null ? null : app.lastResult;
                var upd = app == null ? null : app.update;
                string st = busy == "check" ? Strings.T("checking") : busy == "install" && upd != null ? Strings.T("downloading", upd.Version) : upd != null ? Strings.T("update", upd.Version)
                          : res == "uptodate" ? Strings.T("upToDateRow", Updater.Current) : res == "error" ? Strings.T("checkFailedRow") : null;
                UIElement act = upd != null ? Button(Strings.T("installNow"), busy == null, () => Do(a => a.InstallUpdate()), true)
                                            : Button(Strings.T("checkNow"), busy == null, () => Do(a => a.CheckUpdates(true)));
                p.Children.Add(Card("E896", Strings.T("versionLabel", Updater.Current), st, act));
            }

            void ConnectionPage(StackPanel p)
            {
                State st = app == null ? State.Off : app.state;
                Info inf = app == null ? new Info() : app.info;
                bool active = app != null && app.engine.Active;
                p.Children.Add(Card("E7E8", Strings.T("stateLabel"), Flyout.Tip(st, inf) + (inf.Config != null ? " · " + Strings.T("cfgActive", inf.Config) : ""),
                    Button(Strings.T(active ? "disconnect" : "connect"), app != null && !app.starting && !Busy, () => Do(a => a.Toggle()), !active)));
                Section(p, Strings.T("secConnection"));
                p.Children.Add(Card("E895", Strings.T("autoConnect"), Strings.T("autoConnectSub"), Switch(s.AutoConnect, true, () => { s.AutoConnect = !s.AutoConnect; s.Save(); Render(); })));
                var modes = new List<string[]> { new[] { "-1", Strings.T("modeAuto") } };
                for (int i = 0; i < Configs.List.Length; i++) modes.Add(new[] { i.ToString(), Strings.T(Configs.NameKey(i)) + (Configs.Doh[i] ? " + DoH" : "") + "  (" + Configs.List[i] + ")" });
                p.Children.Add(Card("E9E9", Strings.T("modeLabel"), s.Mode < 0 ? Strings.T("modeAutoSub") : Configs.List[s.Mode], Choice(modes, s.Mode.ToString(), v => Do(a => a.SetMode(int.Parse(v))))));
                var dns = new List<string[]>();
                for (int i = 0; i < Configs.DnsProviders.Length; i++) dns.Add(new[] { i.ToString(), Configs.DnsProviders[i] });
                p.Children.Add(Card("E72E", Strings.T("dnsLabel"), Strings.T("dnsSub" + s.Dns), Choice(dns, s.Dns.ToString(), v => Do(a => a.SetDns(int.Parse(v))))));
                Section(p, Strings.T("secGames"));
                p.Children.Add(Card("E7FC", Strings.T("acGuard"), Strings.T("acGuardSub"), Switch(s.AntiCheatGuard, true, () => Do(a => { s.AntiCheatGuard = !s.AntiCheatGuard; s.Save(); a.CheckAntiCheat(); }))));
                var lan = app == null ? null : app.lan;
                p.Children.Add(Card("E8EA", Strings.T("lanShare"), lan != null ? Strings.T("lanShareSubOn", lan.ProxyText) : Strings.T("lanShareSub"),
                    Switch(s.LanShare, Ready && !app.lanBusy, () => Do(a => a.ToggleLan()))));
            }

            void TroublePage(StackPanel p)
            {
                bool testing = app != null && app.testing;
                p.Children.Add(Card("E721", Strings.T(testing ? "siteTesting" : "siteTest"), app != null && app.lastTest != null ? app.lastTest : Strings.T("siteTestSub"),
                    Button(Strings.T("runBtn"), Ready && !testing && app.engine.Current != State.Connecting, () => Do(a => a.SiteTest()))));
                p.Children.Add(Card("E90F", Strings.T("repair"), Strings.T("repairSub"), Button(Strings.T("runBtn"), Ready && !Busy, () => Do(a => a.RepairInternet()))));
                p.Children.Add(Card("E83D", Strings.T("defender"), Strings.T("defenderSub"),
                    Switch(app != null && app.defenderExcluded, Ready && !Busy && app.defenderKnown, () => Do(a => a.ToggleDefender()))));
                p.Children.Add(Card("E9D9", Strings.T("diagLabel"), Strings.T("diagSub"), Button(Strings.T("openBtn"), true, () => Do(a => a.OpenLog()))));
            }

            void AboutPage(StackPanel p)
            {
                var head = Card(null, "SwarlexEasyDpi", Strings.T("versionLabel", Updater.Current) + (Paths.Portable ? " (portable)" : ""), null);
                var logo = Logo(36); logo.Margin = new Thickness(0, 0, 14, 0); ((Grid)head.Child).Children.Add(logo);
                p.Children.Add(head);
                p.Children.Add(Note(Strings.T("aboutText")));
                Section(p, Strings.T("secLinks"));
                p.Children.Add(Card("E946", Strings.T("linkChanges"), null, Button(Strings.T("openBtn"), true, () => Open(Repo + "/blob/main/docs/CHANGELOG.md"))));
                p.Children.Add(Card("E943", Strings.T("linkSource"), null, Button(Strings.T("openBtn"), true, () => Open(Repo))));
                p.Children.Add(Card("EBE8", Strings.T("linkReport"), null, Button(Strings.T("openBtn"), true, () => Open(Repo + "/issues"))));
                p.Children.Add(Card("E8F1", Strings.T("linkLicense"), "GPL-3.0-or-later", Button(Strings.T("openBtn"), true, () => Open(Repo + "/blob/main/LICENSE"))));
                var exit = Button(Strings.T("exit"), app != null, () => Do(a => { Close(); a.Shutdown(); if (a.Exit != null) a.Exit(); }));
                exit.HorizontalAlignment = HorizontalAlignment.Right; exit.Margin = new Thickness(0, 22, 0, 0);
                p.Children.Add(exit);
            }

            // Sabit adresler, kullanicinin tarayicisinda: yonetici surecten kabukla acilan tarayici da yonetici olurdu;
            // explorer.exe adresi oturumdaki (yonetici olmayan) Gezgin'e verir.
            static void Open(string url)
            {
                try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + url + "\"") { UseShellExecute = false }).Dispose(); }
                catch (Exception e) { Log.Write("Baglanti acilamadi: " + e.Message); }
            }

            // eylem (onizlemede yok), sonra yeniden ciz
            void Do(Action<TrayApp> act)
            {
                if (app == null) return;
                try { act(app); } catch (Exception e) { Log.Write("Ayarlar: " + e.Message); }
                if (win != null) Render();
            }

            // ---------------------------------------------------------------- yapi taslari
            TextBlock Text(string t, Brush b, double size, bool bold = false)
            {
                return new TextBlock { Text = t, Foreground = b, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap };
            }

            TextBlock Glyph(string code, Brush b, double size)
            {
                return new TextBlock { Text = Char(code), FontFamily = iconFont, FontSize = size, Foreground = b, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            }

            TextBlock Note(string t) { var x = Text(t, muted, 13); x.Margin = new Thickness(2, 4, 0, 8); return x; }

            void Section(StackPanel p, string t) { var x = Text(t, fg, 14, true); x.Margin = new Thickness(2, p.Children.Count > 1 ? 18 : 4, 0, 8); p.Children.Add(x); }

            Border NavItem(string id, string glyph, string text)
            {
                var r = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var gl = Glyph(glyph, fg, 16); gl.Width = 20; r.Children.Add(gl);
                var t = Text(text, fg, 14); t.Margin = new Thickness(14, 0, 0, 0); t.TextWrapping = TextWrapping.NoWrap; r.Children.Add(t);
                var b = new Border { Child = r, Height = ItemH, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 0, ItemGap),
                                     Cursor = Cursors.Hand, Background = Brushes.Transparent };
                if (id != page) { b.MouseEnter += (o, e) => b.Background = hover; b.MouseLeave += (o, e) => b.Background = Brushes.Transparent; }
                b.MouseLeftButtonUp += (o, e) => GoTo(id);
                return b;
            }

            // bir ayar: solda simgesi, adi (ve altinda bir satir), sagda denetimi
            Border Card(string glyph, string title, string sub, UIElement control)
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                if (glyph != null) { var gl = Glyph(glyph, fg, 16); gl.Margin = new Thickness(2, 0, 18, 0); g.Children.Add(gl); }
                var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                texts.Children.Add(Text(title, fg, 14));
                if (!string.IsNullOrEmpty(sub)) texts.Children.Add(Text(sub, muted, 12));
                Grid.SetColumn(texts, 1); g.Children.Add(texts);
                if (control != null)
                {
                    var fe = control as FrameworkElement; if (fe != null) { fe.VerticalAlignment = VerticalAlignment.Center; if (fe.Margin == new Thickness(0)) fe.Margin = new Thickness(16, 0, 0, 0); }
                    Grid.SetColumn(control, 2); g.Children.Add(control);
                }
                return new Border { Child = g, Background = card, BorderBrush = line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                                    Padding = new Thickness(18, 12, 18, 12), Margin = new Thickness(0, 0, 0, 6), MinHeight = 62 };
            }

            // Acik / Kapali ve Windows'unki gibi bir anahtar; dugme kayar
            UIElement Switch(bool on, bool enabled, Action flip)
            {
                var label = Text(Strings.T(on ? "onLabel" : "offLabel"), fg, 14); label.VerticalAlignment = VerticalAlignment.Center; label.Margin = new Thickness(0, 0, 12, 0);
                var move = new TranslateTransform(on ? 20 : 0, 0);
                var dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = on ? knob : muted, HorizontalAlignment = HorizontalAlignment.Left,
                                       Margin = new Thickness(4, 0, 0, 0), RenderTransform = move };
                var pill = new Border { Width = 40, Height = 20, CornerRadius = new CornerRadius(10), Background = on ? accent : Brushes.Transparent,
                                        BorderBrush = on ? accent : muted, BorderThickness = new Thickness(1), Child = dot };
                var r = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Transparent, Cursor = enabled ? Cursors.Hand : Cursors.Arrow, Opacity = enabled ? 1 : 0.45 };
                r.Children.Add(label); r.Children.Add(pill);
                if (!enabled) return r;
                r.MouseLeftButtonUp += (o, e) =>
                {
                    if (switching) return;
                    if (!Animate) { flip(); return; }
                    // once dugme kayar, sonra ayar degisir (yeniden cizim onu yeni yerinde gosterir)
                    switching = true;
                    var a = new DoubleAnimation(on ? 0 : 20, TimeSpan.FromMilliseconds(120)) { EasingFunction = new CubicEase() };
                    a.Completed += (o2, e2) => { if (!switching || win == null) return; switching = false; flip(); if (pending) Refresh(); };
                    move.BeginAnimation(TranslateTransform.XProperty, a);
                };
                return r;
            }

            Border Button(string text, bool enabled, Action click, bool primary = false)
            {
                var b = new Border { Child = Text(text, primary ? onAccent : fg, 13, primary), Padding = new Thickness(14, 6, 14, 7), CornerRadius = new CornerRadius(6),
                                     Background = primary ? accent : control, BorderBrush = primary ? accent : line, BorderThickness = new Thickness(1),
                                     Cursor = enabled ? Cursors.Hand : Cursors.Arrow, Opacity = enabled ? 1 : 0.45 };
                if (!enabled) return b;
                b.MouseEnter += (o, e) => b.Opacity = 0.85; b.MouseLeave += (o, e) => b.Opacity = 1;
                b.MouseLeftButtonUp += (o, e) => { Keyboard.ClearFocus(); click(); };
                return b;
            }

            // acilir liste: secili deger ve ok; tiklayinca hepsi altinda listelenir
            Border Choice(IEnumerable<string[]> options, string value, Action<string> pick)
            {
                var opts = options.ToList();
                var cur = opts.FirstOrDefault(o => o[0] == value);
                var g = new Grid { MinWidth = 180 };
                g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var t = Text(cur != null ? cur[1] : value, fg, 13); t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; t.MaxWidth = 300;
                g.Children.Add(t);
                var chev = Glyph("E70D", muted, 10); chev.Margin = new Thickness(12, 0, 0, 0); Grid.SetColumn(chev, 1); g.Children.Add(chev);
                var box = new Border { Child = g, Padding = new Thickness(12, 6, 10, 7), CornerRadius = new CornerRadius(6), Background = control, BorderBrush = line,
                                       BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
                box.MouseEnter += (o, e) => box.Opacity = 0.85; box.MouseLeave += (o, e) => box.Opacity = 1;
                box.MouseLeftButtonUp += (o, e) =>
                {
                    Keyboard.ClearFocus();
                    var list = new StackPanel();
                    var pop = openList = new Popup { PlacementTarget = box, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 4,
                                                     PopupAnimation = Animate ? PopupAnimation.Fade : PopupAnimation.None };
                    foreach (var opt in opts)
                    {
                        var v = opt[0];
                        var r = new Border { Child = Text(opt[1], fg, 13), Padding = new Thickness(10, 6, 14, 7), CornerRadius = new CornerRadius(4), Cursor = Cursors.Hand,
                                             Background = v == value ? selected : Brushes.Transparent };
                        var normal = r.Background;
                        r.MouseEnter += (o2, e2) => r.Background = hover; r.MouseLeave += (o2, e2) => r.Background = normal;
                        r.MouseLeftButtonUp += (o2, e2) => { pop.IsOpen = false; openList = null; if (v != value) pick(v); };
                        list.Children.Add(r);
                    }
                    pop.Child = new Border { Background = card, BorderBrush = line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(4),
                                             MinWidth = box.ActualWidth, Child = new ScrollViewer { Content = list, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
                    pop.Closed += (o2, e2) => { if (openList == pop) openList = null; if (pending) Refresh(); };
                    pop.IsOpen = true;
                };
                return box;
            }

            // Testler: her sayfayi PNG olarak cizer (pencere gosterilmeden).
            public void RenderPages(string dir)
            {
                foreach (var pg in Pages)
                {
                    page = pg[0];
                    if (win == null) Create();
                    light = null; Theme(); Render();
                    root.Measure(new Size(win.Width, win.Height)); root.Arrange(new Rect(0, 0, win.Width, win.Height)); root.UpdateLayout();
                    var rtb = new RenderTargetBitmap((int)win.Width, (int)win.Height, 96, 96, PixelFormats.Pbgra32);
                    var dv = new DrawingVisual();
                    using (var dc = dv.RenderOpen()) dc.DrawRectangle(bg, null, new Rect(0, 0, win.Width, win.Height));
                    rtb.Render(dv); rtb.Render(root);
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
                    using (var f = File.Create(Path.Combine(dir, "settings-" + pg[0] + ".png"))) enc.Save(f);
                    win.Close();
                }
            }
        }
    }
}
