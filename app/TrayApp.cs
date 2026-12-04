// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Threading;
using Microsoft.Win32;

namespace SwarlexEasyDpi
{
    // Tepsi simgesi + panel/menu + motor + guncelleme.
    internal sealed class TrayApp : IDisposable
    {
        const string TaskName = "SwarlexEasyDpi";

        readonly System.Windows.Threading.Dispatcher ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        readonly Settings settings = Settings.Load();
        readonly Engine engine;
        readonly Flyout flyout;
        readonly Tray tray;
        readonly System.Windows.Threading.DispatcherTimer updateTimer, netTimer, acTimer;
        bool ready, starting, exiting, autostart;
        bool defenderExcluded;   // Windows Defender istisnasi var mi (acilista okunur)
        readonly ManualResetEvent quit = new ManualResetEvent(false);
        Thread waiter;
        DateTime lastToggle = DateTime.MinValue;
        State state = State.Connecting;
        Info info = new Info { Error = "prep" };

        // guncelleme durumu
        ReleaseInfo update;               // daha yeni surum varsa
        string updateBusy;                // null | "check" | "install"
        string lastResult;                // null | "uptodate" | "error"
        DateTime? lastCheck;

        public event Action Exit;

        // showSignal null olabilir: baska bir surec "goster" olayini onceden olusturduysa kullanilmaz.
        public TrayApp(bool silent, EventWaitHandle showSignal)
        {
            Strings.Load(settings.Lang ?? Strings.Default());
            engine = new Engine(settings);
            flyout = new Flyout();
            tray = new Tray();
            engine.Changed += delegate(State st, Info i) { Ui(delegate { OnState(st, i); }); };
            flyout.ToggleClicked += Toggle;
            flyout.MenuItems = MenuItems;
            flyout.SideItems = SideItems;
            flyout.Animate = settings.Animation;
            flyout.ThemeMode = settings.Theme;
            tray.LeftClick += delegate { flyout.TogglePanel(IconPoint(true)); };
            tray.RightClick += delegate { flyout.ToggleMenu(IconPoint(true)); };
            // cift tikta ikinci basis paneli kapatir: acik birak
            tray.DoubleClick += delegate { if (flyout.Open != "panel") flyout.ShowPanel(IconPoint(true)); };

            // Iptal edilebilen SessionEnding degil, kesinlesen kapanis.
            SystemEvents.SessionEnded += delegate { Shutdown(); };
            // Uykudan uyaninca ya da ag degisince baglantiyi dogrula (otomatik baglan aciksa).
            SystemEvents.PowerModeChanged += delegate(object s, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) Ui(NetChanged); };
            NetworkChange.NetworkAddressChanged += delegate { Ui(NetChanged); };
            netTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            netTimer.Tick += delegate
            {
                netTimer.Stop();
                if (!ready) return;
                if (settings.LanShare) CheckLanAddress();   // ag degisti: LAN adresi degistiyse paylasim yeni adreste
                if (!settings.AutoConnect) return;
                if (engine.Current == State.Connecting) { netTimer.Start(); return; } // baglanti bitince yeniden dene
                if (engine.Active) ThreadPool.QueueUserWorkItem(delegate { if (!exiting) engine.Recheck(); });
            };

            updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            updateTimer.Tick += delegate { updateTimer.Interval = TimeSpan.FromHours(6); CheckUpdates(false); };
            // Tasinabilir surum kendini guncellemez (Program Files'taki kopyayi degistiren guncelleyici).
            if (settings.AutoUpdate && !Paths.Portable) updateTimer.Start();
            acTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            acTimer.Tick += delegate { CheckAntiCheat(); };
            acTimer.Start();

            if (showSignal != null)
            {
                // Dispose'ta durdurulur: olay tutamaci acik kalirsa guncellenen yeni surum olayi olusturamaz.
                var handles = new WaitHandle[] { quit, showSignal };
                waiter = new Thread(delegate()
                {
                    while (WaitHandle.WaitAny(handles) == 1)
                    {
                        Ui(delegate { flyout.ShowPanel(IconPoint(false)); });
                        if (quit.WaitOne(500)) break; // surekli isaretli birakilan olay paneli sel gibi acmasin
                    }
                }) { IsBackground = true };
                waiter.Start();
            }

            Log.Write("SwarlexEasyDpi v" + Updater.Current + " basladi" + (silent ? " (tepside)" : "") + (Paths.Portable ? " (tasinabilir)" : ""));
            OnState(State.Connecting, info);
            // simge tepsiye yerlestikten sonra (konumu okunabilsin) paneli ac
            if (!silent) ui.BeginInvoke(new Action(delegate { flyout.ShowPanel(IconPoint(false)); }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            StartupAsync(false);
            // Explorer simge kaydini olusturduktan sonra: saatin yaninda tut
            var promote = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            promote.Tick += delegate { promote.Stop(); if (settings.KeepIcon) tray.SetPromoted(true); };
            promote.Start();
        }

        void Ui(Action a)
        {
            if (exiting) return;
            ui.BeginInvoke(a);
        }

        // Panel simgenin tam ustunde: simgenin gercek yeri. Okunamazsa (simge tasma alaninda): tiklamada
        // imlec, tiklamasiz acilista (baslangic, ikinci baslatma) bildirim alani.
        System.Drawing.Point IconPoint(bool click)
        {
            System.Drawing.Point p;
            if (tray.Center(out p)) return p;
            if (!click && Win.NotifyAreaCenter(out p)) return p;
            return System.Windows.Forms.Cursor.Position;
        }

        void OnState(State st, Info i)
        {
            state = st; info = i ?? new Info();
            tray.Set(st, Flyout.Tip(st, info));
            flyout.SetState(st, info);
            flyout.RefreshMenu();
        }

        void NetChanged() { netTimer.Stop(); netTimer.Start(); }

        // ---------------------------------------------------------------- acilis

        // connect: kullanici "Bagla" dedi (otomatik baglanma kapali olsa da baglan)
        void StartupAsync(bool connect)
        {
            starting = true;
            ThreadPool.QueueUserWorkItem(delegate { Startup(connect); });
        }

        void Startup(bool connect)
        {
            try
            {
                Engine.ConfigureNet();
                Engine.StopForeign();      // eski GoodbyeDPI servisi WinDivert'i tutmasin
                Engine.InstallBinaries();
                if (!Paths.Portable) Installer.RefreshUninstallEntry();   // guncellemeden sonra Program Ekle/Kaldir surumu
                bool auto = !Paths.Portable && AutostartEnabled();
                Ui(delegate { autostart = auto; ready = true; starting = false; if (settings.LanShare) StartLan(false); });
            }
            catch (Exception ex)
            {
                Log.Write("Hazirlik hatasi: " + ex);
                Ui(delegate { starting = false; OnState(State.Error, new Info { Error = Strings.T("errPrepare", ex.Message) }); });
                return;
            }
            if (exiting) return;
            // oyun anti-hilesi zaten calisiyorsa surucuyu hic yukleme (kullanici elle baglanmadikca)
            string ac = settings.AntiCheatGuard && !connect ? Engine.AntiCheatRunning() : null;
            if (ac != null)
            {
                // surucu yuklenmez; onceki bir calismadan (or. guncelleme sonrasi) kalmissa kaldirilir
                Log.Write("Oyun anti-hilesi calisiyor (" + ac + "): baglanilmadi" + (settings.AutoConnect ? ", oyun kapaninca baglanilacak" : ""));
                bool reconnect = settings.AutoConnect;
                Ui(delegate { acPausedBy = ac; acWasActive = reconnect; });
                engine.Stop(ac);
                if (Engine.DriverLoaded()) Engine.StopOwnDriver();
            }
            else if (settings.AutoConnect || connect) engine.Connect(true);
            else engine.Stop();
        }

        // ---------------------------------------------------------------- anti-hile korumasi

        // Easy Anti-Cheat / BattlEye / EA Javelin calisirken WinDivert surucusu yuklu kalirsa oyun "anti-hile" diye
        // atabiliyor (surucu paket degistirebilen araclar listesinde; oyun trafigine dokunulmasa da). Calismaya
        // baslayinca motor durdurulur ve surucu kaldirilir; oyun kapaninca (acikti ise) yeniden baglanilir.
        // Not: 3 sn'lik yoklama ve durdurma suresi yuzunden anti-hilenin ilk saniyelerinde surucu hala yuklu
        // olabilir; riski azaltir, kesin onlemez.
        string acPausedBy;   // bunun yuzunden duraklatildi
        string acOverride;   // kullanici duraklatmayi elle asti: bu anti-hile kapanana kadar karisma
        bool acWasActive;    // duraklatildiginda acikti: anti-hile kapaninca yeniden baglan

        void CheckAntiCheat()
        {
            if (!ready || exiting || fixing) return;
            if (!settings.AntiCheatGuard)
            {
                // koruma kapatildi: duraklatmayi birak ama oyun ortasinda kendiliginden baglanma
                acOverride = null;
                if (acPausedBy != null) { acPausedBy = null; OnState(engine.Current, engine.LastInfo.Paused != null ? new Info() : engine.LastInfo); }
                return;
            }
            string ac = Engine.AntiCheatRunning();
            if (ac == null)
            {
                acOverride = null;
                if (acPausedBy == null) return;
                Log.Write("Oyun anti-hilesi kapandi (" + acPausedBy + ")" + (acWasActive ? "; yeniden baglaniliyor" : ""));
                acPausedBy = null;
                if (acWasActive && engine.Current == State.Off) ThreadPool.QueueUserWorkItem(delegate { if (!exiting) engine.Connect(true); });
                else OnState(engine.Current, engine.LastInfo.Paused != null ? new Info() : engine.LastInfo);   // "duraklatildi" kalksin
                return;
            }
            if (acPausedBy != null || acOverride != null) return;
            bool active = engine.Current != State.Off;
            // motor kapali olsa da surucu yuklu kalmis olabilir (baska calisma/program): yine kaldir
            if (!active && !Engine.DriverLoaded()) return;
            acPausedBy = ac; acWasActive = engine.Active;
            fixing = true;   // durdurma bitene kadar baglan/ayar/onar beklesin (yarismasin)
            flyout.RefreshMenu();
            Log.Write("Oyun anti-hilesi basladi (" + ac + "): motor durduruluyor, surucu kaldiriliyor");
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { engine.Stop(ac); Engine.StopOwnDriver(); }
                catch (Exception ex) { Log.Write("Anti-hile duraklatma hatasi: " + ex.Message); }
                Ui(delegate { fixing = false; flyout.RefreshMenu(); });
            });
        }


        void Toggle()
        {
            if (fixing) return;   // sorun giderme suruyor (onar kendisi yeniden baglanir)
            if ((DateTime.Now - lastToggle).TotalMilliseconds < 700) return; // cift tiklama kapat-ac yapmasin
            lastToggle = DateTime.Now;
            if (!ready) { if (!starting) StartupAsync(true); return; }   // hazirlik basarisizdi: yeniden dene ve bagla
            // anti-hile yuzunden duraklatilmisken elle baglanma: bu anti-hile kapanana kadar bir daha durdurma
            if (acPausedBy != null) { acOverride = acPausedBy; acPausedBy = null; acWasActive = false; }
            if (engine.Active) ThreadPool.QueueUserWorkItem(delegate { engine.Stop(); });
            else ThreadPool.QueueUserWorkItem(delegate { if (!exiting) engine.Connect(true); });
        }

        // ---------------------------------------------------------------- menu

        // Sag tik menusu (SwarlexBattery duzeni): ust satirda ana eylem, Dil ve Tercihler yan pencerede.
        List<MenuItem> MenuItems()
        {
            var l = new List<MenuItem>();
            if (update != null)
                l.Add(new MenuItem { Glyph = "E896", Marked = true, Disabled = updateBusy == "install",
                    Text = updateBusy == "install" ? Strings.T("downloading", update.Version) : Strings.T("update", update.Version), Action = InstallUpdate });
            l.Add(new MenuItem { Glyph = "E7E8", Text = Strings.T(engine.Active ? "disconnect" : "connect"), Disabled = starting, Action = Toggle });
            l.Add(MenuItem.Line());
            l.Add(new MenuItem { Glyph = "E774", Text = Strings.T("language"), Side = "lang" });
            l.Add(new MenuItem { Glyph = "E713", Text = Strings.T("prefs"), Side = "prefs" });
            l.Add(new MenuItem { Glyph = "E9E9", Text = Strings.T("modeMenu", settings.Mode < 0 ? Strings.T("modeAuto") : Strings.T(Configs.NameKey(settings.Mode)) + (Configs.Doh[settings.Mode] ? " + DoH" : "")), Side = "mode" });
            l.Add(new MenuItem { Glyph = "E72E", Text = Strings.T("dnsMenu", Configs.DnsProviders[settings.Dns]), Side = "dns" });
            l.Add(new MenuItem { Glyph = "E90F", Text = Strings.T("fixMenu"), Side = "fix" });
            string sub = lastCheck.HasValue ? Strings.T("lastChecked", Ago(lastCheck.Value)) : null;
            if (Paths.Portable) { }   // guncelleme satiri yok: tasinabilir surum kendini guncellemez
            else if (updateBusy == "check") l.Add(new MenuItem { Glyph = "E895", Text = Strings.T("checking"), Disabled = true });
            else if (lastResult == "uptodate") l.Add(new MenuItem { Glyph = "E895", Text = Strings.T("upToDateRow", Updater.Current), Check = true, Sub = sub, KeepOpen = true, Action = delegate { CheckUpdates(true); } });
            else if (lastResult == "error") l.Add(new MenuItem { Glyph = "E7BA", Text = Strings.T("checkFailedRow"), Sub = sub, KeepOpen = true, Action = delegate { CheckUpdates(true); } });
            else l.Add(new MenuItem { Glyph = "E895", Text = Strings.T("checkUpdates", Updater.Current), Sub = sub, KeepOpen = true, Action = delegate { CheckUpdates(true); } });
            // Bağlanırken kapalı: ayar test sırasında değişir ve sonuç hiçbir ayarı anlatmaz. Son sonuç alt satırda (balon kaçabilir).
            l.Add(new MenuItem { Glyph = "E721", Text = Strings.T(testing ? "siteTesting" : "siteTest"), Sub = lastTest, Disabled = testing || !ready || engine.Current == State.Connecting, KeepOpen = true, Action = SiteTest });
            // LAN paylasimi aciksa: telefon/konsola girilecek adres (tiklayinca panoya)
            if (lan != null)
                l.Add(new MenuItem { Glyph = "E8EA", Text = Strings.T("lanRow", lan.ProxyText), Sub = "PAC: " + lan.PacUrl, KeepOpen = true, Action = CopyLanAddress });
            l.Add(new MenuItem { Glyph = "E9D9", Text = Strings.T("diagnostics"), Action = OpenLog });
            l.Add(new MenuItem { Glyph = "E8BB", Text = Strings.T("exit"), Action = delegate { Shutdown(); if (Exit != null) Exit(); } });
            return l;
        }

        // Yan pencere: "lang" = diller, "prefs" = tercihler (her satirda kisa aciklama).
        List<MenuItem> SideItems(string kind)
        {
            var l = new List<MenuItem>();
            if (kind == "mode" || kind == "dns" || kind == "fix") return MoreSideItems(kind);
            if (kind == "lang")
            {
                foreach (var lang in Strings.Languages)
                {
                    string code = lang[0];
                    l.Add(new MenuItem { Text = lang[1], Check = Strings.Lang == code, KeepOpen = true, Action = delegate { SetLanguage(code); } });
                }
                return l;
            }
            l.Add(new MenuItem { Text = Strings.T("autoConnect"), Sub = Strings.T("autoConnectSub"), Check = settings.AutoConnect, KeepOpen = true,
                Action = delegate { settings.AutoConnect = !settings.AutoConnect; settings.Save(); } });
            // Tasinabilir: Windows ile baslatma yok (gorev, kullanicinin yazabildigi klasordeki exe'yi
            // her oturumda yonetici olarak UAC sormadan calistirirdi).
            if (!Paths.Portable)
                l.Add(new MenuItem { Text = Strings.T("startWithWindows"), Sub = Strings.T("startWithWindowsSub"), Check = autostart, Disabled = !ready, KeepOpen = true, Action = ToggleAutostart });
            l.Add(new MenuItem { Text = Strings.T("keepIcon"), Sub = Strings.T("keepIconSub"), Check = settings.KeepIcon, KeepOpen = true,
                Action = delegate { settings.KeepIcon = !settings.KeepIcon; settings.Save(); tray.SetPromoted(settings.KeepIcon); } });
            l.Add(new MenuItem { Text = Strings.T("acGuard"), Sub = Strings.T("acGuardSub"), Check = settings.AntiCheatGuard, KeepOpen = true,
                Action = delegate { settings.AntiCheatGuard = !settings.AntiCheatGuard; settings.Save(); CheckAntiCheat(); } });
            l.Add(new MenuItem { Text = Strings.T("lanShare"), Sub = lan != null ? Strings.T("lanShareSubOn", lan.ProxyText) : Strings.T("lanShareSub"),
                Check = settings.LanShare, Disabled = !ready || lanBusy, KeepOpen = true, Action = ToggleLan });
            l.Add(MenuItem.Line());
            l.Add(new MenuItem { Text = Strings.T("animation"), Sub = Strings.T("animationSub"), Check = settings.Animation, KeepOpen = true,
                Action = delegate { settings.Animation = !settings.Animation; settings.Save(); flyout.Animate = settings.Animation; } });
            string th = settings.Theme == "dark" ? "themeDark" : settings.Theme == "light" ? "themeLight" : "themeAuto";
            l.Add(new MenuItem { Text = Strings.T("theme", Strings.T(th)), Sub = Strings.T(th + "Sub"), KeepOpen = true,
                Action = delegate
                {
                    settings.Theme = settings.Theme == "auto" ? "dark" : settings.Theme == "dark" ? "light" : "auto";
                    settings.Save(); flyout.ThemeMode = settings.Theme; flyout.Retheme();
                } });
            if (Paths.Portable) return l;
            l.Add(MenuItem.Line());
            l.Add(new MenuItem { Text = Strings.T("autoUpdate"), Sub = Strings.T("autoUpdateSub"), Check = settings.AutoUpdate, KeepOpen = true,
                Action = delegate
                {
                    settings.AutoUpdate = !settings.AutoUpdate; settings.Save();
                    if (settings.AutoUpdate) { updateTimer.Interval = TimeSpan.FromSeconds(2); updateTimer.Start(); } else updateTimer.Stop();
                } });
            return l;
        }

        void SetLanguage(string code)
        {
            settings.Lang = code; settings.Save();
            Strings.Load(code);
            OnState(state, info);
            flyout.Relabel();
        }

        static string Ago(DateTime t)
        {
            int m = (int)(DateTime.Now - t).TotalMinutes;
            return m < 1 ? Strings.T("justNow") : m < 60 ? Strings.T("minutesAgo", m) : Strings.T("hoursAgo", m / 60);
        }

        bool testing;
        string lastTest;   // son site testinin özeti (menüde)

        // Tanilama: Discord/Roblox/Google/YouTube'a o anki ayarla baglanmayi dener; ozet balonda,
        // ayrinti kayitta (Tanilama ile acilir; hata bildiriminde gonderilebilir).
        void SiteTest()
        {
            if (testing) return;
            testing = true;
            flyout.RefreshMenu();
            State st = engine.Current; Info inf = info;   // UI is parcaciginda yakala
            ThreadPool.QueueUserWorkItem(delegate
            {
              // beklenmeyen bir hata yonetici surecini dusurmesin; "test ediliyor" takili kalmasin
              try
              {
                string[] res = Engine.RunSiteTest();
                bool poisoned = Engine.DnsPoisoned();
                string vpn = Engine.ActiveVpn();
                var log = new System.Text.StringBuilder("Site testi (durum: " + st + (inf.Config != null ? ", ayar: " + inf.Config : "") +
                    (inf.Dns != null ? ", DNS: " + inf.Dns : "") + ", sistem DNS'i zehirli: " + (poisoned ? "evet" : "hayir") +
                    (vpn != null ? ", VPN: " + vpn : "") + ")");
                var groups = new List<string>();
                var seen = new Dictionary<string, bool>();
                for (int i = 0; i < res.Length; i++)
                {
                    string name = Engine.TestSites[i][0];
                    log.Append(Environment.NewLine + "    " + name + ": " + res[i]);
                    string g = name.Split(' ')[0];
                    bool ok = res[i] == "ok";
                    if (!seen.ContainsKey(g)) { seen[g] = ok; groups.Add(g); } else seen[g] &= ok;
                }
                // gecikme: site istekleri bittikten sonra (yuk olcumu bozmasin)
                int[] pg = Engine.PingTest();
                int added = pg[0] >= 0 && pg[3] >= 0 ? Math.Max(0, pg[3] - pg[0]) : -1;
                log.Append(Environment.NewLine + "    Ping 1.1.1.1: ortanca " + pg[0] + " ms, en yuksek " + pg[1] + " ms, kayip " + pg[2] +
                    "/10; TCP 443 (motordan gecer): ortanca " + pg[3] + " ms");
                Log.Write(log.ToString());
                var parts = new List<string>();
                foreach (var g in groups) parts.Add(g + (seen[g] ? " ✓" : " ✗"));
                // "eklenen gecikme" yalniz motor acikken ve VPN yokken anlamli (VPN'in gecikmesi uygulamaya yazilmasin)
                if (st != State.On && st != State.Unverified || vpn != null) added = -1;
                string ping = pg[0] < 0 ? Strings.T("pingNone") : Strings.T("pingLine", pg[0], pg[1], pg[2]) + Environment.NewLine +
                    (added < 0 ? "" : added <= 5 ? Strings.T("pingNoAdd") : Strings.T("pingAdds", added));
                string summary = string.Join("  ·  ", parts.ToArray()) + Environment.NewLine + ping.TrimEnd() + Environment.NewLine + Strings.T("siteDetails");
                string shortSum = string.Join("  ", parts.ToArray()) + (pg[0] >= 0 ? "  ·  " + pg[0] + " ms" : "");
                Ui(delegate { testing = false; lastTest = shortSum; tray.Balloon(summary); flyout.RefreshMenu(); });
              }
              catch (Exception ex)
              {
                Log.Write("Site testi hatasi: " + ex);
                Ui(delegate { testing = false; flyout.RefreshMenu(); });
              }
            });
        }

        // ---------------------------------------------------------------- ayar, DNS, sorun giderme

        // Yan pencereler: "mode" = otomatik ya da elle ayar, "dns" = sifreli DNS saglayicisi, "fix" = sorun giderme.
        List<MenuItem> MoreSideItems(string kind)
        {
            var l = new List<MenuItem>();
            if (kind == "mode")
            {
                l.Add(new MenuItem { Text = Strings.T("modeAuto"), Sub = Strings.T("modeAutoSub"), Check = settings.Mode < 0, KeepOpen = true, Action = delegate { SetMode(-1); } });
                l.Add(MenuItem.Line());
                for (int i = 0; i < Configs.List.Length; i++)
                {
                    int c = i;
                    l.Add(new MenuItem { Text = Strings.T(Configs.NameKey(c)) + (Configs.Doh[c] ? " + DoH" : ""), Sub = Configs.List[c],
                        Check = settings.Mode == c, KeepOpen = true, Action = delegate { SetMode(c); } });
                }
            }
            else if (kind == "dns")
            {
                for (int p = 0; p < Configs.DnsProviders.Length; p++)
                {
                    int q = p;
                    l.Add(new MenuItem { Text = Configs.DnsProviders[q], Sub = Strings.T("dnsSub" + q), Check = settings.Dns == q, KeepOpen = true, Action = delegate { SetDns(q); } });
                }
            }
            else
            {
                ReadDefenderState();   // ilk acilista arka planda okunur
                l.Add(new MenuItem { Text = Strings.T("defender"), Sub = Strings.T("defenderSub"), Check = defenderExcluded, Disabled = !ready || fixing || !defenderKnown, KeepOpen = true, Action = ToggleDefender });
                l.Add(new MenuItem { Text = Strings.T("repair"), Sub = Strings.T("repairSub"), Disabled = !ready || fixing, KeepOpen = true, Action = RepairInternet });
            }
            return l;
        }

        // Elle ayar / DNS degisince aciksa yeniden baglan (yeni ayar hemen gecerli olsun).
        void SetMode(int m)
        {
            if (fixing || settings.Mode == m) return;
            settings.Mode = m; settings.Save();
            Log.Write("Ayar secimi: " + (m < 0 ? "otomatik" : Configs.Describe(m)));
            Reconnect();
        }

        void SetDns(int p)
        {
            if (fixing || settings.Dns == p) return;
            settings.Dns = p; settings.Save();
            Log.Write("Sifreli DNS saglayicisi: " + Configs.DnsProviders[p]);
            Reconnect();   // acik ya da baglaniyorsa: yeni saglayici hemen gecerli (DoH'suz ayarda zararsiz)
        }

        void Reconnect()
        {
            flyout.RefreshMenu();
            if (ready && engine.Active) ThreadPool.QueueUserWorkItem(delegate { if (!exiting) engine.Connect(true); });
        }

        bool fixing;          // sorun giderme suruyor: baglan/ayar/DNS degisiklikleri beklesin
        bool defenderKnown;   // istisna durumu okundu mu (ilk kez sorun giderme acilinca, arka planda)

        // Windows Defender istisnasi: WinDivert surucusu "HackTool" diye silinmesin. Yalniz motor dosyalarinin
        // bulundugu ve yalniz yoneticinin yazabildigi klasor, joker yok (kurulu: Program Files; tasinabilir:
        // ProgramData'daki veri klasoru). Exe'nin kendisi istisna edilmez: tasinabilir exe kullanicinin
        // yazabildigi bir yerde olabilir, yerine konan dosya taranmazdi.
        static string DefenderPath() { return Paths.Dir; }

        // PowerShell (System32'deki) ile sabit bir komut; yol gibi degerler komut metnine degil ortam degiskenine
        // konur ($env:SEDPI_PATH): tirnak kacisi gerekmez. Cikis kodu ve cikti; 20 sn'de bitmezse -1.
        internal static int RunPowerShell(string command, string path, out string output)
        {
            output = "";
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                    "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command " + Engine.Quote(command))
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                psi.EnvironmentVariables["SEDPI_PATH"] = path ?? "";
                using (var p = Process.Start(psi))
                {
                    var outT = p.StandardOutput.ReadToEndAsync();
                    var errT = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(20000)) { try { p.Kill(); } catch (Exception) { } Log.Write("PowerShell zaman asimi"); return -1; }
                    if (outT.Wait(2000)) output = outT.Result.Trim();
                    if (p.ExitCode != 0 && errT.Wait(1000)) Log.Write("PowerShell: " + errT.Result.Trim());
                    return p.ExitCode;
                }
            }
            catch (Exception ex) { Log.Write("PowerShell calistirilamadi: " + ex.Message); return -1; }
        }

        static bool DefenderExcluded()
        {
            string o;
            return RunPowerShell("if ((Get-MpPreference).ExclusionPath -contains $env:SEDPI_PATH) { 'yes' } else { 'no' }", DefenderPath(), out o) == 0 && o == "yes";
        }

        // Istisna durumunu arka planda okur (acilisi geciktirmesin); menu sonra guncellenir.
        void ReadDefenderState()
        {
            if (defenderKnown || fixing) return;
            fixing = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool now = DefenderExcluded();
                Ui(delegate { fixing = false; defenderKnown = true; defenderExcluded = now; flyout.RefreshMenu(); });
            });
        }

        void ToggleDefender()
        {
            if (fixing || !defenderKnown) return;
            fixing = true;
            bool add = !defenderExcluded;
            flyout.RefreshMenu();
            ThreadPool.QueueUserWorkItem(delegate
            {
                string o;
                int rc = RunPowerShell((add ? "Add-MpPreference" : "Remove-MpPreference") + " -ExclusionPath $env:SEDPI_PATH", DefenderPath(), out o);
                bool now = DefenderExcluded();
                Log.Write("Defender istisnasi " + (add ? "eklendi" : "kaldirildi") + ": " + (rc == 0 ? "tamam" : "basarisiz (" + rc + ")"));
                Ui(delegate
                {
                    fixing = false; defenderExcluded = now;
                    tray.Balloon(Strings.T(rc != 0 || now != add ? "defenderFail" : add ? "defenderAdded" : "defenderRemoved"));
                    flyout.RefreshMenu();
                });
            });
        }

        // Interneti onar: motoru durdur, WinDivert surucusunu kaldir, DNS onbellegini temizle; kapali degilse
        // (acik, baglaniyor ya da hata) yeniden baglan.
        void RepairInternet()
        {
            if (fixing) return;
            fixing = true;
            bool reconnect = engine.Current != State.Off;
            flyout.RefreshMenu();
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok = false;
                try
                {
                    engine.Stop();
                    ok = Engine.StopOwnDriver();
                    Engine.FlushDns();
                    Log.Write("Interneti onar: motor durduruldu, surucu " + (ok ? "kaldirildi" : "KALDIRILAMADI") + ", DNS onbellegi temizlendi");
                }
                catch (Exception ex) { Log.Write("Interneti onar hatasi: " + ex.Message); }
                Ui(delegate
                {
                    fixing = false;
                    tray.Balloon(Strings.T(ok ? "repaired" : "repairFailed"));
                    flyout.RefreshMenu();
                    if (reconnect && ready && !exiting) ThreadPool.QueueUserWorkItem(delegate { if (!exiting) engine.Connect(true); });
                });
            });
        }

        // ---------------------------------------------------------------- LAN paylasimi

        LanShare lan;          // acikken proxy (UI is parcaciginda atanir; kapanista Interlocked ile alinir)
        bool lanBusy;          // acma arka planda suruyor
        string lanWarnedNet;   // "baska ag" uyarisi bu ag icin verildi mi
        // Butun acma/kapama ve guvenlik duvari isleri bu kilit altinda, sirayla; lanGen her acma/kapamada artar:
        // gec kalan bir "kurali sil" isi sonradan acilan paylasimin kuralini silmesin.
        readonly object lanOp = new object();
        int lanGen;

        void ToggleLan()
        {
            if (lanBusy) return;
            if (lan != null || settings.LanShare)
            {
                settings.LanShare = false; settings.Save();
                StopLan();
                flyout.RefreshMenu();
            }
            else StartLan(true);
        }

        // Arka planda: guvenlik duvari kurali (dinlemeden once), dinleme, agin kimligi ve turu.
        // userAsked: kullanici acti; sonuc balonla soylenir, ayar ve ag kimligi yalniz basariliysa kaydedilir.
        // Kendiliginden (baslangic, ag degisimi): yalniz kullanicinin actigi agda (agecidi MAC) acilir.
        void StartLan(bool userAsked)
        {
            if (lan != null || lanBusy || exiting) return;
            lanBusy = true;
            int gen = Interlocked.Increment(ref lanGen);
            flyout.RefreshMenu();
            string savedNet = settings.LanNet;
            ThreadPool.QueueUserWorkItem(delegate
            {
                LanShare l = null; string err = null, net = null, category = null;
                lock (lanOp)
                {
                    try
                    {
                        var li = LanShare.FindLan();
                        net = LanShare.NetworkId(li);
                        if (li == null) err = "noLan";
                        else if (!userAsked && savedNet == null) err = "otherNet";           // hicbir aga baglanmamis
                        else if (!userAsked && net == null) err = "unknownNet";              // ARP henuz cevap vermedi
                        else if (!userAsked && net != savedNet) err = "otherNet";
                        else if (!LanShare.AllowFirewall()) err = "firewall";
                        else
                        {
                            l = LanShare.Start(li, out err);
                            string o;
                            if (l != null && RunPowerShell("(Get-NetConnectionProfile -InterfaceAlias $env:SEDPI_PATH -EA SilentlyContinue).NetworkCategory", li.Name, out o) == 0) category = o;
                        }
                    }
                    catch (Exception ex) { err = ex.Message; Log.Write("LAN paylasimi acilamadi: " + ex); }
                    // kapanis ya da arada kapatma/yeniden acma: bu sonuc gecersiz, kendi kuralini kendisi kaldirir
                    if (l != null && (exiting || gen != Volatile.Read(ref lanGen))) { l.Dispose(); l = null; err = "cancelled"; }
                    if (l == null && gen == Volatile.Read(ref lanGen)) LanShare.RemoveFirewall();
                }
                if (exiting) return;
                Ui(delegate
                {
                    lanBusy = false;
                    if (l != null && gen != lanGen) { l.Dispose(); l = null; }
                    if (l != null)
                    {
                        lan = l;
                        if (userAsked) { settings.LanShare = true; settings.LanNet = net; settings.Save(); }   // net null olabilir: kendiliginden acilmaz
                        if (category == "Public") tray.Balloon(Strings.T("lanPublic"));
                        else if (userAsked) tray.Balloon(Strings.T("lanOn", l.ProxyText));
                        else Log.Write("LAN paylasimi yeniden acildi: " + l.ProxyText);
                    }
                    else
                    {
                        Log.Write("LAN paylasimi acilmadi: " + err);
                        if (userAsked && err != "cancelled") tray.Balloon(Strings.T(err == "noLan" ? "lanNoLan" : err == "noPort" ? "lanNoPort" : "lanFail"));
                        else if (err == "otherNet" && lanWarnedNet != net) { lanWarnedNet = net; tray.Balloon(Strings.T("lanOtherNet")); }
                        else if (err == "unknownNet") { netTimer.Stop(); netTimer.Start(); }   // biraz sonra tekrar dene
                    }
                    flyout.RefreshMenu();
                });
            });
        }

        // Kapanista baska is parcacigindan da cagrilabilir (SessionEnded). Kural sirayla kaldirilir; kapanista beklenir.
        void StopLan()
        {
            int gen = Interlocked.Increment(ref lanGen);   // suren acma isi sonucunu birakir
            var l = Interlocked.Exchange(ref lan, null);
            if (l != null) l.Dispose();
            if (exiting) { lock (lanOp) LanShare.RemoveFirewall(); return; }
            if (l == null) return;
            ThreadPool.QueueUserWorkItem(delegate { lock (lanOp) if (gen == Volatile.Read(ref lanGen)) LanShare.RemoveFirewall(); });
        }

        // Ag degisince (arka planda: ARP birkac sn surebilir): adres, maske ya da ag (agecidi MAC) degistiyse ya da
        // dinleyici olduyse paylasimi kapat; ayar aciksa yeniden ac (yalniz kullanicinin actigi agda).
        void CheckLanAddress()
        {
            if (lanBusy) { netTimer.Stop(); netTimer.Start(); return; }   // degisiklik kaybolmasin
            ThreadPool.QueueUserWorkItem(delegate
            {
                var li = LanShare.FindLan();
                string net = LanShare.NetworkId(li);
                Ui(delegate
                {
                    if (lanBusy) { netTimer.Stop(); netTimer.Start(); return; }
                    var l = lan;
                    bool same = l != null && !l.Dead && li != null && l.Address.Equals(li.Ip) && l.Mask.Equals(li.Mask) &&
                                (net == null || settings.LanNet == null || net == settings.LanNet);
                    if (same) return;
                    StopLan();
                    if (settings.LanShare && li != null) StartLan(false);
                    flyout.RefreshMenu();
                });
            });
        }

        void CopyLanAddress()
        {
            var l = lan;
            if (l == null) return;
            try { System.Windows.Clipboard.SetText(l.ProxyText); tray.Balloon(Strings.T("lanCopied", l.ProxyText, l.PacUrl)); }
            catch (Exception ex) { Log.Write("Panoya kopyalanamadi: " + ex.Message); }
        }

        void OpenLog()
        {
            if (!File.Exists(Paths.LogFile)) return;
            // kabuk uzerinden degil: yonetici surec, kullanicinin HKCU dosya iliskilerini izlemesin
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"), Engine.Quote(Paths.LogFile)) { UseShellExecute = false };
            Process.Start(psi).Dispose();
        }

        // ---------------------------------------------------------------- guncelleme

        void CheckUpdates(bool manual)
        {
            if (updateBusy != null) return;
            updateBusy = "check";
            var started = DateTime.Now;
            ThreadPool.QueueUserWorkItem(delegate
            {
                ReleaseInfo r = null; string err = null;
                try { r = Updater.Check(); } catch (Exception e) { err = e.Message; }
                int wait = 800 - (int)(DateTime.Now - started).TotalMilliseconds;
                if (manual && wait > 0) Thread.Sleep(wait); // tiklamanin bir sey yaptigi gorunsun
                Ui(delegate
                {
                    updateBusy = null; lastCheck = DateTime.Now;
                    if (err != null || r == null || r.Version == null) { lastResult = "error"; Log.Write("Guncelleme denetimi: " + err); }
                    else if (r.Version > Updater.Current)
                    {
                        bool isNew = update == null || update.Version != r.Version;
                        update = r; lastResult = null;
                        Log.Write("Yeni surum: v" + r.Version);
                        if (isNew && flyout.Open != "menu") tray.Balloon(Strings.T("updAvailable", r.Version));
                    }
                    else { update = null; lastResult = "uptodate"; }
                    flyout.RefreshMenu();
                });
            });
        }

        // Program Files'taki kopya, indirilip SHA-256'si dogrulanan yeni exe ile degistirilir ve yeniden baslatilir.
        void InstallUpdate()
        {
            var r = update;
            if (r == null || updateBusy != null) return;
            if (!string.Equals(Path.GetFullPath(System.Windows.Forms.Application.ExecutablePath), Path.GetFullPath(Paths.InstalledExe), StringComparison.OrdinalIgnoreCase))
            { Log.Write("Guncelleme yalniz Program Files'taki kopyada calisir"); return; }
            updateBusy = "install";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string fresh = Paths.InstalledExe + ".new", err = null;
                try { Updater.Download(r, fresh); } catch (Exception e) { err = e.Message; }
                Ui(delegate
                {
                    updateBusy = null;
                    if (err != null) { Log.Write("Guncelleme: " + err); tray.Balloon(Strings.T("updFailed", err)); flyout.RefreshMenu(); return; }
                    string exe = Paths.InstalledExe, old = exe + ".old";
                    try
                    {
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(exe, old);          // calisan exe yeniden adlandirilabilir
                        File.Move(fresh, exe);
                        Log.Write("Guncellendi: v" + Updater.Current + " -> v" + r.Version);
                        var psi = new ProcessStartInfo(exe, "--after-update") { UseShellExecute = false, WorkingDirectory = Paths.Dir };
                        Process.Start(psi).Dispose();  // yeni surum bu ornegin kapanmasini bekler
                        Shutdown();
                        if (Exit != null) Exit();
                    }
                    catch (Exception e)
                    {
                        Log.Write("Guncelleme uygulanamadi: " + e);
                        if (!File.Exists(exe) && File.Exists(old)) try { File.Move(old, exe); } catch (Exception) { }
                        tray.Balloon(Strings.T("updFailed", e.Message));
                    }
                });
            });
        }

        // ---------------------------------------------------------------- Windows ile baslat

        static bool AutostartEnabled() { return RunSchtasks("/Query", "/TN", TaskName) == 0; }
        internal static bool AutostartTaskExists() { return AutostartEnabled(); }   // kurulum sihirbazi

        void ToggleAutostart()
        {
            bool want = !autostart;   // kullanicinin istedigi durum (gorev disaridan degistiyse de)
            autostart = want;         // menu hemen tepki versin; sonuc asagida dogrulanir
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    lock (quit)   // iki hizli tiklama gorev.xml uzerinde yarismasin
                    {
                    bool has = AutostartEnabled();
                    if (!want && has) DeleteAutostartTask();
                    else if (want && !has && CreateAutostartTask() != 0) Ui(delegate { tray.Balloon(Strings.T("taskFailed")); });
                    }
                }
                catch (Exception ex) { Log.Write("Otomatik baslatma hatasi: " + ex.Message); }
                bool now = AutostartEnabled();
                Ui(delegate { autostart = now; flyout.RefreshMenu(); });
            });
        }

        // Kurulum sihirbazi ve kaldirici da kullanir. XML ile: "yalniz prizdeyken baslat / pile geciste durdur /
        // 72 saatte kapat" varsayilanlari kapali. 0 = tamam.
        internal static int CreateAutostartTask()
        {
            Paths.EnsureDir();
            string xml = Path.Combine(Paths.Dir, "gorev.xml");
            File.WriteAllText(xml, TaskXml(), System.Text.Encoding.Unicode);
            int rc = RunSchtasks("/Create", "/TN", TaskName, "/XML", xml, "/F");
            File.Delete(xml);
            Log.Write("Windows ile baslatma acildi (schtasks " + rc + ")");
            return rc;
        }

        internal static void DeleteAutostartTask()
        {
            if (RunSchtasks("/Delete", "/TN", TaskName, "/F") == 0) Log.Write("Windows ile baslatma kapatildi");
        }

        static string TaskXml()
        {
            string user = System.Security.SecurityElement.Escape(System.Security.Principal.WindowsIdentity.GetCurrent().Name);
            string exe = System.Security.SecurityElement.Escape(Paths.InstalledExe);
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<RegistrationInfo><Description>SwarlexEasyDpi oturum acilisinda tepside baslar.</Description></RegistrationInfo>" +
                "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + user + "</UserId><Delay>PT5S</Delay></LogonTrigger></Triggers>" +
                "<Principals><Principal id=\"Author\"><UserId>" + user + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>" +
                "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>" +
                "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>7</Priority><Enabled>true</Enabled></Settings>" +
                "<Actions Context=\"Author\"><Exec><Command>" + exe + "</Command><Arguments>--tray</Arguments></Exec></Actions></Task>";
        }

        static int RunSchtasks(params string[] args)
        {
            var parts = new List<string>();
            foreach (string a in args) parts.Add(Engine.Quote(a));
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), string.Join(" ", parts))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        // ---------------------------------------------------------------- cikis

        void Shutdown()
        {
            if (exiting) return;
            exiting = true;
            updateTimer.Stop(); netTimer.Stop(); acTimer.Stop();
            try { engine.Stop(); } catch (Exception) { }
            try { Engine.UnloadDriverOnExit(); } catch (Exception) { }   // surucu de kalksin (anti-hileler kapaliyken de goruyordu)
            StopLan();
            Log.Write("SwarlexEasyDpi kapandi");
        }

        public void Dispose()
        {
            Shutdown();
            quit.Set();
            if (waiter != null) waiter.Join(2000);
            flyout.Close();
            tray.Dispose();
        }
    }
}
