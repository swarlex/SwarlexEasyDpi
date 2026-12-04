// SwarlexEasyDpi testleri: yonetici gerektirmeyen kisimlar. Arguman: cikti klasoru (onizleme PNG'leri).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace SwarlexEasyDpi
{
    static class Tests
    {
        static int fail;
        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)] delegate int AutoTtlFn(int ttl);
        [System.Runtime.InteropServices.UnmanagedFunctionPointer(System.Runtime.InteropServices.CallingConvention.Cdecl)] delegate int MinTtlFn(int ttl, int minhops);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);
        static void Check(string n, bool c) { Console.WriteLine((c ? "PASS " : "FAIL ") + n); if (!c) fail++; }

        [STAThread]
        static int Main(string[] a)
        {
            string outDir = a.Length > 0 ? a[0] : ".";

            // ayar listesi: az ve hizli, yalniz bilinen GoodbyeDPI secenekleri, port 1111 hatasi yok
            Check("configs 6", Configs.List.Length == 6);
            Check("configs unique", Enumerable.Range(0, Configs.List.Length).Select(Configs.Describe).Distinct().Count() == Configs.List.Length);
            Check("doh flags match", Configs.Doh.Length == Configs.List.Length && Configs.Doh.Any(d => d) && Configs.Doh.Any(d => !d));
            Check("no plain DNS redirect", !Configs.List.Any(c => c.Contains("--dns")));
            var known = new[] { "-5", "-9", "-q", "--auto-ttl", "--set-ttl", "--dns-addr", "--dns-port", "--dnsv6-addr", "--dnsv6-port" };
            // QUIC her ayarda engelli (-9 zaten -q icerir): yoksa tarayici/Discord QUIC ile gider, atlatma islemez
            Check("every config blocks QUIC", Configs.List.All(c => c.StartsWith("-9") || c.Split(' ').Contains("-q")));
#if PORTABLE
            // ayar/kayit kullanicinin yazabildigi exe klasorunde degil, ProgramData'daki yonetici klasorunde
            Check("portable: data not next to exe", Paths.Portable && !Paths.Dir.StartsWith(AppDomain.CurrentDomain.BaseDirectory, StringComparison.OrdinalIgnoreCase) &&
                Paths.Dir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), StringComparison.OrdinalIgnoreCase));
            Check("portable: admin-only ACL is protected", Paths.AdminOnly().AreAccessRulesProtected && Paths.AdminOnly().GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier)).Count == 2);
            // motor dosyalari yalniz yoneticinin yazabildigi veri klasorunde (WindowsTemp degil: oraya herkes klasor acabilir)
            Check("portable: engine dir inside the admin-only data dir", Paths.Bin.StartsWith(Paths.Dir + "\\", StringComparison.OrdinalIgnoreCase) && Paths.GdpiDll.StartsWith(Paths.Bin));
#else
            Check("installed: Program Files", !Paths.Portable && Paths.Bin.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase));
#endif
            for (int i = 0; i < Configs.List.Length; i++)
            {
                var args = Configs.Args(i);
                bool ok = args.Count > 0;
                for (int j = 0; j < args.Count; j++)
                {
                    if (args[j].StartsWith("-")) { ok &= known.Contains(args[j]); if (args[j].StartsWith("--") && args[j] != "--auto-ttl") { ok &= j + 1 < args.Count && !args[j + 1].StartsWith("-"); j++; } }
                    else ok = false;
                }
                Check("config " + i + " valid: " + Configs.List[i], ok);
            }
            Check("first config has no DNS redirect", Configs.DnsName(0, 0) == null);
            Check("doh provider names", Configs.DnsName(1, 2) == "DoH (AdGuard)" && Configs.DnsProviders.Length == 5);
            Check("manual setting names", Configs.NameKey(0) == "cfgBalanced" && Configs.NameKey(3) == "cfgStrong" && Configs.NameKey(5) == "cfgLegacy");
            Check("no Yandex 1253", !Configs.List.Any(c => c.Contains("1253")));
            Check("no easydpi port-1111 bug", !Configs.List.Any(c => c.Contains("--dnsv6-port 1111")));
            Check("quote", Engine.Quote(@"C:\Program Files\x.exe") == @"""C:\Program Files\x.exe""" && Engine.Quote("ab") == "ab");

            // diller: her anahtar iki dilde de var
            Strings.Load("en"); string en = Strings.T("stOn"), enLang = Strings.T("language");
            Strings.Load("tr"); string tr = Strings.T("stOn"), trLang = Strings.T("language");
            Check("lang en", en == "On" && enLang.Contains("English"));
            Check("lang tr", tr == "Açık" && trLang.Contains("Türkçe"));
            Check("lang format", Strings.T("subTrying", 2, 4).Contains("2/4"));
            Check("lang fallback key", Strings.T("yok_boyle_anahtar") == "yok_boyle_anahtar");
            // iki dil dosyasinda ayni anahtarlar (eksik ceviri olmasin)
            string langDir = Path.Combine(outDir, @"..\..\lang");
            var js = new System.Web.Script.Serialization.JavaScriptSerializer();
            var kTr = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(langDir, "tr.json"))).Keys.OrderBy(k => k).ToList();
            var kEn = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(langDir, "en.json"))).Keys.OrderBy(k => k).ToList();
            Check("lang same keys (" + kTr.Count + ")", kTr.SequenceEqual(kEn));

            // surum
            Check("version stamped", Updater.Current != null && Updater.Current.Major >= 1);
            Check("norm", Updater.Norm("v1.2.3") == new Version(1, 2, 3) && Updater.Norm("x") == null);

            // simgeler
            foreach (var spin in new[] { -1.0, 0.0, 0.5 })
                using (var b = Art.Ring(32, Art.Green, Color.White, Color.Gray, spin, false)) Check("tray icon spin " + spin, b.Width == 32);
            string ico = Path.Combine(outDir, "test.ico");
            Art.WriteIco(ico);
            Check("ico written", new FileInfo(ico).Length > 1000);
            using (var b = Art.Ring(256, Art.Green, Color.FromArgb(245, 245, 245), Color.FromArgb(36, 255, 255, 255), -1, true)) b.Save(Path.Combine(outDir, "icon-256.png"));

            // panel ve menu onizlemeleri (Turkce)
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            var f = new Flyout();
            f.SetState(State.On, new Info { Dns = "DoH", Config = Configs.List[0] }); f.RenderTo(Path.Combine(outDir, "panel-on.png"), "panel");
            f.SetState(State.Unverified, new Info { Config = Configs.List[4], Partial = true, Vpn = "WireGuard" }); f.RenderTo(Path.Combine(outDir, "panel-partial.png"), "panel");
            f.SetState(State.Error, new Info { Error = "errDriverBlocked" }); f.RenderTo(Path.Combine(outDir, "panel-error.png"), "panel");
            Check("tip partial", Flyout.Tip(State.Unverified, new Info { Partial = true }) == Strings.T("stOn") + " · " + Strings.T("subPartial") && Flyout.Tip(State.Unverified, new Info { Partial = true, Dns = "DoH" }).Length <= 63);
            f.SetState(State.Off, new Info()); f.RenderTo(Path.Combine(outDir, "panel-off.png"), "panel");
            f.SetState(State.Connecting, new Info { Try = 2, Total = 4 }); f.RenderTo(Path.Combine(outDir, "panel-connecting.png"), "panel");
            f.MenuItems = delegate
            {
                return new List<MenuItem> {
                    new MenuItem { Glyph = "E7E8", Text = Strings.T("disconnect") },
                    MenuItem.Line(),
                    new MenuItem { Glyph = "E774", Text = Strings.T("language"), Side = "lang" },
                    new MenuItem { Glyph = "E713", Text = Strings.T("prefs"), Side = "prefs" },
                    new MenuItem { Glyph = "E895", Text = Strings.T("upToDateRow", "1.1.0"), Check = true, Sub = Strings.T("lastChecked", Strings.T("justNow")) },
                    new MenuItem { Glyph = "E9D9", Text = Strings.T("diagnostics") },
                    new MenuItem { Glyph = "E8BB", Text = Strings.T("exit") },
                };
            };
            f.RenderTo(Path.Combine(outDir, "menu.png"), "menu");
            // Tercihler yan penceresi (onizleme icin menu olarak cizilir)
            f.MenuItems = delegate
            {
                return new List<MenuItem> {
                    new MenuItem { Text = Strings.T("autoConnect"), Sub = Strings.T("autoConnectSub"), Check = true },
                    new MenuItem { Text = Strings.T("startWithWindows"), Sub = Strings.T("startWithWindowsSub"), Check = true },
                    new MenuItem { Text = Strings.T("keepIcon"), Sub = Strings.T("keepIconSub"), Check = true },
                    MenuItem.Line(),
                    new MenuItem { Text = Strings.T("animation"), Sub = Strings.T("animationSub"), Check = true },
                    new MenuItem { Text = Strings.T("theme", Strings.T("themeAuto")), Sub = Strings.T("themeAutoSub") },
                    MenuItem.Line(),
                    new MenuItem { Text = Strings.T("autoUpdate"), Sub = Strings.T("autoUpdateSub"), Check = true },
                };
            };
            f.RenderTo(Path.Combine(outDir, "prefs.png"), "menu");
            Check("previews", File.Exists(Path.Combine(outDir, "panel-on.png")) && File.Exists(Path.Combine(outDir, "menu.png")));

            // kurulum sihirbazi sayfalari (onizleme) ve "duraklatildi" paneli

            for (int pg = 0; pg < 3; pg++) new SetupWindow(delegate(SetupOptions o) { return null; }).RenderPage(pg, Path.Combine(outDir, "setup-" + pg + ".png"));
            new SetupWindow(delegate(SetupOptions o) { return null; }, new Version(1, 1, 5)).RenderPage(0, Path.Combine(outDir, "setup-update.png"));
            Check("setup wizard pages", File.Exists(Path.Combine(outDir, "setup-2.png")) && File.Exists(Path.Combine(outDir, "setup-update.png")));
            f.SetState(State.Off, new Info { Paused = "Easy Anti-Cheat" }); f.RenderTo(Path.Combine(outDir, "panel-paused.png"), "panel");
            Check("tip paused", Flyout.Tip(State.Off, new Info { Paused = "BattlEye" }).Contains("BattlEye"));

            // anti-hile algilama Windows hizmetine bakar: sahte bir "EasyAntiCheat.exe" sureci korumayi tetikleyemez
            string acNow = Engine.AntiCheatRunning();
            string fake = Path.Combine(Path.GetTempPath(), "swx-ac-test", "EasyAntiCheat.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(fake));
            File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), fake, true);
            var acp = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fake, "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            System.Threading.Thread.Sleep(500);
            string withFake = Engine.AntiCheatRunning();
            try { acp.Kill(); acp.WaitForExit(5000); } catch (Exception) { }
            try { File.Delete(fake); Directory.Delete(Path.GetDirectoryName(fake)); } catch (Exception) { }
            Console.WriteLine("  anti-cheat service now: " + (acNow ?? "(yok)") + ", driver loaded: " + Engine.DriverLoaded());
            Check("anti-cheat: a fake EasyAntiCheat.exe process does not trigger it", withFake == acNow);

            // uygulama ici motor (gdpi.dll): hatalar sureci kapatmamali, tekrar tekrar calisabilmeli
            Gdpi.DllPath = Path.GetFullPath(Path.Combine(outDir, @"..\gdpi\gdpi.dll"));
            // otomatik TTL: sahte paket hicbir uzaklikta sunucuya ulasmamali (3 atlamada 255 -> 10 tasmasi olmasin)
            IntPtr gm = LoadLibraryEx(Gdpi.DllPath, IntPtr.Zero, 0x100 | 0x800);
            var autoTtl = (AutoTtlFn)System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer(GetProcAddress(gm, "gdpi_test_auto_ttl"), typeof(AutoTtlFn));
            bool ttlOk = true; var ttlLine = new List<string>();
            foreach (int init in new[] { 64, 128 })
                for (int hops = 1; hops <= 30; hops++)
                {
                    int fk = autoTtl(init - hops);
                    if (fk < 0 || (fk > 0 && fk >= hops)) ttlOk = false;
                    if (init == 64 && hops <= 8) ttlLine.Add(hops + ":" + fk);
                }
            Check("auto ttl never reaches the server (" + string.Join(" ", ttlLine) + ")", ttlOk && autoTtl(61) == 2);
            var minTtl = (MinTtlFn)System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer(GetProcAddress(gm, "gdpi_test_min_ttl"), typeof(MinTtlFn));
            Check("--min-ttl check unchanged (far enough -> nonzero)", minTtl(64 - 6, 3) != 0 && minTtl(64 - 2, 3) == 0);
            int rcBad = Gdpi.Run(new[] { "goodbyedpi", "--port", "99999" });
            Check("engine: bad option returns code (" + rcBad + "), process alive", rcBad > 0);
            bool admin = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            if (!admin)
            {
                int rc1 = Gdpi.Run(new[] { "goodbyedpi", "-9", "--set-ttl", "7" });
                int rc2 = Gdpi.Run(new[] { "goodbyedpi", "-5", "--set-ttl", "5" });
                Check("engine: no admin -> filter open fails cleanly (" + rc1 + "," + rc2 + ")", rc1 == 1 && rc2 == 1);
                Check("engine: WinDivert error code recorded (" + Gdpi.OpenError() + ")", Gdpi.OpenError() == 5);
                Gdpi.Prepare();
                Check("engine: prepare resets the error code", Gdpi.OpenError() == 0);
                bool provOk = !Gdpi.SetDnsProvider(-1) && !Gdpi.SetDnsProvider(5);   // gecersizler yok sayilir
                for (int p = 0; p < 5; p++) provOk &= Gdpi.SetDnsProvider(p);
                Gdpi.SetDnsProvider(0);
                Check("dns provider: valid accepted, invalid ignored", provOk);
                Check("driver error keys", Engine.DriverErrorKey(2) == "errDriverMissing" && Engine.DriverErrorKey(1275) == "errDriverBlocked" && Engine.DriverErrorKey(654) == "errDriverConflict" && Engine.DriverErrorKey(1753) == "errDriverBfe" && Engine.DriverErrorKey(87) == "errDriverCode" && Strings.T("errDriverCode", 87).Contains("87"));
                var run = new GdpiRun(Configs.Args(0));
                var finished = new System.Threading.ManualResetEvent(false);
                run.Finished += delegate { finished.Set(); };
                run.Start();
                Check("engine: thread run finishes with code (" + run.Code + ")", finished.WaitOne(10000) && run.HasExited && run.Code == 1);
                Check("engine: stop after finish is safe", run.StopAndWait(1000));
            }
            else Console.WriteLine("  (yonetici: motor testi WinDivert'i gercekten acar, atlandi)");
            if (!admin)
            {
                int de = Gdpi.DnsStart();
                Check("dns: no admin -> start fails cleanly (" + de + ")", de != 0);
                Gdpi.DnsStop();
                Check("dns: stop when not running is safe", true);
            }
            Console.WriteLine("  dns poisoned here: " + Engine.DnsPoisoned());

            // dogrulama ucu (ag): sonuc yazilir, basarisizlik testi bozmaz (ag/VPN'e bagli)
            Engine.ConfigureNet();
            Console.WriteLine("  probe discord gateway (uygulama ici): " + (Engine.Probe() ? "200" : "basarisiz"));
            var sites = Engine.RunSiteTest();
            Check("site test: one result per site", sites.Length == Engine.TestSites.Length && sites.All(s => !string.IsNullOrEmpty(s)));
            Console.WriteLine("  site test: " + string.Join(", ", Enumerable.Range(0, sites.Length).Select(i => Engine.TestSites[i][0] + "=" + sites[i])));
            Console.WriteLine("  vpn: " + (Engine.ActiveVpn() ?? "(yok)"));
            var lat = Engine.PingTest();
            Check("ping test: 4 values", lat.Length == 4);   // ag hatasi testi dusurmesin
            Console.WriteLine("  ping 1.1.1.1: median " + lat[0] + " ms, max " + lat[1] + " ms, lost " + lat[2] + "/10, tcp 443 median " + lat[3] + " ms");

            // LAN paylasimi (yonetici gerekmez): PAC, CONNECT tuneli, duz HTTP; yerel ag / bu bilgisayar reddedilir
            string lanErr = null;
            // VPN acikken (or. Mullvad "yerel ag paylasimi: engelle") yerel ag trafigi VPN'in guvenlik duvarina takilir: atla
            string testVpn = Engine.ActiveVpn();
            var lan = testVpn == null ? LanShare.Start(out lanErr) : null;
            if (testVpn != null) lanErr = "VPN acik: " + testVpn;
            if (lan == null) Console.WriteLine("  (LAN paylasimi testi atlandi: " + lanErr + ")");
            else
            {
                using (lan)
                {
                    Func<string, string> ask = delegate(string req)
                    {
                        try
                        {
                            using (var c = new System.Net.Sockets.TcpClient())
                            {
                                c.Connect(lan.Address, lan.Port);
                                c.ReceiveTimeout = 15000;
                                var st = c.GetStream();
                                byte[] b = System.Text.Encoding.ASCII.GetBytes(req);
                                st.Write(b, 0, b.Length);
                                // CONNECT: ilk cevap yeter (tunel acik kalir); digerleri: kapanana kadar oku
                                var buf = new byte[8192]; int len = 0, n;
                                while (len < buf.Length && (n = st.Read(buf, len, buf.Length - len)) > 0)
                                {
                                    len += n;
                                    if (req.StartsWith("CONNECT")) break;
                                }
                                return System.Text.Encoding.ASCII.GetString(buf, 0, len);
                            }
                        }
                        catch (Exception ex) { return "ERR " + ex.Message; }
                    };
                    string pac = ask("GET /proxy.pac HTTP/1.1\r\nHost: x\r\n\r\n");
                    Check("lan: PAC points to " + lan.ProxyText, pac.StartsWith("HTTP/1.1 200") && pac.Contains("PROXY " + lan.ProxyText));
                    Check("lan: CONNECT discord.com:443 tunnels", ask("CONNECT discord.com:443 HTTP/1.1\r\nHost: discord.com:443\r\n\r\n").StartsWith("HTTP/1.1 200 Connection Established"));
                    Check("lan: plain HTTP forwarded", ask("GET http://example.com/ HTTP/1.1\r\nHost: example.com\r\n\r\n").StartsWith("HTTP/1.1 200"));
                    Check("lan: this PC refused", ask("CONNECT 127.0.0.1:80 HTTP/1.1\r\n\r\n").StartsWith("HTTP/1.1 403") &&
                                                 ask("CONNECT " + lan.Address + ":" + lan.Port + " HTTP/1.1\r\n\r\n").StartsWith("HTTP/1.1 403"));
                    Check("lan: local network refused", ask("CONNECT 192.168.1.1:80 HTTP/1.1\r\n\r\n").StartsWith("HTTP/1.1 403") &&
                                                       ask("GET http://10.0.0.1/ HTTP/1.1\r\nHost: 10.0.0.1\r\n\r\n").StartsWith("HTTP/1.1 403") &&
                                                       ask("CONNECT localhost:80 HTTP/1.1\r\n\r\n").StartsWith("HTTP/1.1 403"));
                    Check("lan: garbage rejected", ask("HELLO\r\n\r\n").StartsWith("HTTP/1.1 400"));
                    Check("lan: this PC's own addresses recognised", LanShare.IsLocalMachine(lan.Address) && !LanShare.IsLocalMachine(System.Net.IPAddress.Parse("1.1.1.1")));
                    Check("lan: non-web port refused (SMTP)", ask("CONNECT smtp.gmail.com:25 HTTP/1.1\r\n\r\n").StartsWith("HTTP/1.1 403"));
                    Check("lan: IPv6 target refused", !ask("CONNECT [2606:4700:4700::1111]:443 HTTP/1.1\r\n\r\n").StartsWith("HTTP/1.1 200"));
                    // tarayici gibi: HTTPS istegi proxy uzerinden sonuna kadar (TLS tunel icinde)
                    string viaProxy;
                    try
                    {
                        var wr = (System.Net.HttpWebRequest)System.Net.WebRequest.Create("https://discord.com/api/v10/gateway");
                        wr.Proxy = new System.Net.WebProxy(lan.Address.ToString(), lan.Port); wr.Timeout = 15000;
                        using (var resp = (System.Net.HttpWebResponse)wr.GetResponse()) viaProxy = ((int)resp.StatusCode).ToString();
                    }
                    catch (Exception ex) { viaProxy = ex.Message; }
                    Check("lan: HTTPS through the proxy (" + viaProxy + ")", viaProxy == "200");
                }
            }

            Console.WriteLine(fail == 0 ? "ALL OK" : fail + " FAILED");
            return fail;
        }
    }
}
