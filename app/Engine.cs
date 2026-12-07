// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace SwarlexEasyDpi
{
    internal static class Paths
    {
#if PORTABLE
        // Tasinabilir surum: kurulum yok, exe oldugu yerde calisir. Ayar ve kayit exe'nin yaninda DEGIL:
        // orasi kullanicinin yazabildigi bir yer olabilir; yonetici sureci oradaki bir baglanti noktasi
        // ile istenen dosyanin ustune yazdirilabilir/sildirilebilirdi. ProgramData altinda, yalniz
        // SYSTEM/Yoneticiler'e acik bir klasor (EnsureDir).
        public static readonly bool Portable = true;
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SwarlexEasyDpi-Portable");
        // Motor dosyalari (yonetici olarak yuklenir) exe'nin yanina degil (orasi kullanicinin yazabildigi bir yer
        // olabilir): yalniz yoneticinin yazabildigi veri klasorunde (EnsureDir, Trusted). Defender istisnasi joker
        // olmadan tam bu klasore verilebilir; eskiden kullanilan Windows\Temp'e her kullanici klasor acabilir.
        public static readonly string Bin = Path.Combine(Dir, "bin");
        // 1.1.4'e kadarki surumlerin Windows\Temp\SwarlexEasyDpi-<rastgele> klasorleri (yalniz temizlik icin)
        public static readonly string TempRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
        public const string BinPrefix = "SwarlexEasyDpi-";
#else
        public static readonly bool Portable = false;
        // Program Files yalniz yoneticinin yazabildigi bir yer; yonetici olarak calisan
        // dosyalari normal kullanici surecleri degistiremez. Ortam degiskeni degil bilinen klasor kaydi.
        public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SwarlexEasyDpi");
        public static readonly string Bin = Path.Combine(Dir, "bin");
#endif
        public static readonly string Settings = Path.Combine(Dir, "ayarlar.ini");
        public static readonly string LogFile = Path.Combine(Dir, "kayit.txt");
        public static readonly string InstalledExe = Path.Combine(Dir, "SwarlexEasyDpi.exe");
        public static readonly string GdpiDll = Path.Combine(Bin, "gdpi.dll");

#if PORTABLE
        static readonly object dirGate = new object();
        static bool dirOk;
#endif

        // Ayar/kayit klasorunu hazirlar. Tasinabilirde: klasor yoksa yalniz SYSTEM/Yoneticiler'e acik
        // olusturulur; varsa baglanti noktasi olmamali ve sahibi Yoneticiler/SYSTEM olmali (normal bir
        // kullanicinin onceden actigi klasore yazilmaz), izinler her acilista yeniden uygulanir.
        public static void EnsureDir()
        {
#if PORTABLE
            lock (dirGate)
            {
                if (dirOk) return;
                var di = new DirectoryInfo(Dir);
                if (!di.Exists) Directory.CreateDirectory(Dir, AdminOnly());
                else
                {
                    if (!Trusted(di)) throw new IOException("guvenilmeyen klasor: " + Dir);
                    di.SetAccessControl(AdminOnly());
                }
                dirOk = true;
            }
#else
            Directory.CreateDirectory(Dir);
#endif
        }

        static readonly SecurityIdentifier Admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

        // Kalitimi kapali: yalniz SYSTEM ve Yoneticiler tam denetim.
        public static DirectorySecurity AdminOnly()
        {
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(true, false);
            // "Yoneticiler'in olusturdugu nesnelerin sahibi: olusturan" ilkesi acik olsa da sahip Yoneticiler olsun
            // (Trusted buna bakar)
            sec.SetOwner(Admins);
            foreach (var sid in new[] { SystemSid, Admins })
                sec.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            return sec;
        }

        // Bizim olusturdugumuz turden mi: baglanti noktasi degil, sahibi Yoneticiler/SYSTEM.
        public static bool Trusted(DirectoryInfo di)
        {
            if ((di.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            var owner = di.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
            return owner == Admins || owner == SystemSid;
        }
    }

    internal static class Log
    {
        static readonly object gate = new object();

        public static void Write(string msg)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg;
            lock (gate)
            {
                try
                {
                    Paths.EnsureDir();
                    var fi = new FileInfo(Paths.LogFile);
                    if (fi.Exists && fi.Length > 512 * 1024) File.Delete(Paths.LogFile);
                    File.AppendAllText(Paths.LogFile, line + Environment.NewLine, Encoding.UTF8);
                }
                catch (Exception) { }
            }
        }
    }

    // GoodbyeDPI ayarlari: once otomatik TTL'li -9 (easydpi'nin -9'u, sabit TTL yerine), sonra
    // Turkiye'de calistigi bilinen cagritaskn ayari. Her biri once DNS'e dokunmadan, sonra sifreli
    // DNS'li (ISS DNS'i zehirliyse gerekir). Sifresiz/standart disi portlu Yandex
    // cikarildi (bazi aglarda 1253. port kapali, tum DNS'i kiriyordu). easydpi'deki
    // "--dnsv6-port 1111" hatasi (Cloudflare o portta DNS sunmaz) duzeltildi.
    internal static class Configs
    {
        // GoodbyeDPI argumanlari; Doh[i]: ayrica sifreli DNS (dns.c) acilir. Duz DNS'i ucuncu bir
        // sunucuya yonlendiren eski ayarlarin (--dns-addr) yerini aldi: sorgular HTTPS ile gider ve
        // 53. portu disariya kapali aglarda da calisir.
        public static readonly string[] List = {
            // Otomatik TTL (-5'in kendisi, -9'da --auto-ttl): sahte paketin TTL'i sunucuya olan uzakliga
            // gore secilir, sunucudan once duser. Sabit TTL (eski "-9 --set-ttl 7" / "-5 --set-ttl 5")
            // sunucu o kadar atlamadan yakinsa (Google'in ISS icindeki onbellekleri, Cloudflare Istanbul)
            // sahte ClientHello'yu sunucuya ulastirip baglantiyi bozuyordu: Discord "baglandi" derken
            // Google/YouTube/CDN acilmiyordu (olculdu: Google 4, Discord 6 atlama).
            // -q: QUIC/HTTP3 engellenir (-9'da zaten var). Yoksa Chrome/Edge ve Discord uygulamasi
            // (Electron) siteye QUIC ile gider; GoodbyeDPI QUIC'e dokunmaz, DPI SNI'yi gorup keser ve
            // dogrulama (TCP) yesil gosterirken uygulamalar acilmaz. Engellenince TCP'ye duserler.
            // Olcum (36 istek, Almanya): "-5 -q" 36/36, "-9 --auto-ttl" 33/36 (uc sahte paketten biri ara sira
            // Cloudflare'e ulasiyor); bu yuzden -5 once.
            "-5 -q",                                                              // cagritaskn (-5), otomatik TTL
            "-5 -q",
            "-9 --auto-ttl",                                                      // easydpi (-9), otomatik TTL
            "-9 --auto-ttl",
            // Son yedek, Turkiye'de calistigi bilinen sabit TTL'li hali (cagritaskn): yakin sunuculari
            // bozar (olculdu), dogrulama Google'a da baktigi icin hicbir zaman yesil olmaz; baska hicbiri
            // Discord'u acamazsa yedek olarak (turuncu) kullanilir.
            "-5 --set-ttl 5 -q",
            "-5 --set-ttl 5 -q",
        };
        public static readonly bool[] Doh = { false, true, false, true, false, true };

        public static List<string> Args(int i) { return new List<string>(List[i].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)); }

        // Sifreli DNS saglayicilari: dns.c'deki dns_table ile ayni sira.
        public static readonly string[] DnsProviders = { "Cloudflare", "Google", "AdGuard", "Quad9", "OpenDNS" };

        // Sifreli DNS kullaniyorsa sunucu adi (panelde ve ipucunda gosterilir), yoksa null.
        public static string DnsName(int i, int provider) { return Doh[i] ? "DoH (" + DnsProviders[provider] + ")" : null; }

        public static string Describe(int i) { return List[i] + (Doh[i] ? " + DoH" : ""); }

        // Elle secimde gosterilen ad (dil anahtari) - ayni ayarin DoH'lu hali ayni adi tasir.
        public static string NameKey(int i) { return i < 2 ? "cfgBalanced" : i < 4 ? "cfgStrong" : "cfgLegacy"; }
    }

    internal sealed class Settings
    {
        public int Config = 0;            // en son calisan ayar (Configs.List sirasi)
        public bool AutoConnect = true;   // acilista ve ag degisince baglan
        public string Lang;               // null = Windows'un dili
        public bool AutoUpdate = true;    // 6 saatte bir GitHub'a bak
        public bool Animation = true;     // panel/menu kayarak acilir
        public string Theme = "auto";     // auto | dark | light
        public bool KeepIcon = true;      // simge saatin yaninda (^ okunun arkasinda degil)
        public int Dns = 0;               // sifreli DNS saglayicisi (Configs.DnsProviders)
        public int Mode = -1;             // -1 otomatik; >= 0 yalniz bu ayar (Configs.List)
        public bool LanShare;             // LAN paylasimi (telefon/konsol proxy), varsayilan kapali
        public bool AntiCheatGuard = true; // oyun anti-hilesi calisirken duraklat (surucu kaldirilir)
        public string LanNet;             // paylasimin acildigi ag (agecidi MAC); baska agda kendiliginden acilmaz
        const int Version = 6;            // ayar listesi degisince eski indeks gecersiz (6: otomatik TTL, 6 ayar)

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(Paths.Settings)) return s;
                var kv = new Dictionary<string, string>();
                bool migrated = false;
                foreach (string raw in File.ReadAllLines(Paths.Settings, Encoding.UTF8))
                {
                    int eq = raw.IndexOf('=');
                    if (eq > 0) kv[raw.Substring(0, eq).Trim()] = raw.Substring(eq + 1).Trim();
                }
                int n; string v;
                if (kv.TryGetValue("version", out v) && v == Version.ToString())
                {
                    if (kv.TryGetValue("config", out v) && int.TryParse(v, out n) && n >= 0 && n < Configs.List.Length) s.Config = n;
                }
                else
                {
                    // eski bicim: bir kez tasi ve yeni bicimde yaz (proxy geri alma her acilista tekrarlanmasin)
                    MigrateV1(kv);
                    migrated = true;
                }
                if (kv.TryGetValue("auto_connect", out v)) s.AutoConnect = v != "0";
                if (kv.TryGetValue("lang", out v) && Strings.Has(v)) s.Lang = v;
                if (kv.TryGetValue("auto_update", out v)) s.AutoUpdate = v != "0";
                if (kv.TryGetValue("animation", out v)) s.Animation = v != "0";
                if (kv.TryGetValue("theme", out v) && (v == "auto" || v == "dark" || v == "light")) s.Theme = v;
                if (kv.TryGetValue("keep_icon", out v)) s.KeepIcon = v != "0";
                if (kv.TryGetValue("dns", out v) && int.TryParse(v, out n) && n >= 0 && n < Configs.DnsProviders.Length) s.Dns = n;
                if (kv.TryGetValue("mode", out v) && int.TryParse(v, out n) && n >= -1 && n < Configs.List.Length) s.Mode = n;
                if (kv.TryGetValue("lan", out v)) s.LanShare = v == "1";
                if (kv.TryGetValue("ac_guard", out v)) s.AntiCheatGuard = v != "0";
                if (kv.TryGetValue("lan_net", out v) && System.Text.RegularExpressions.Regex.IsMatch(v, "^[0-9A-F]{2}(-[0-9A-F]{2}){5}$")) s.LanNet = v;
                if (migrated) s.Save();   // yeni bicimde, okunan tercihlerle birlikte
            }
            catch (Exception ex) { Log.Write("Ayarlar okunamadi: " + ex.Message); }
            return s;
        }

        // Ilk surum ByeDPI modunda sistem proxy'sini degistirebiliyordu: yarim kaldiysa geri al.
        static void MigrateV1(Dictionary<string, string> kv)
        {
            string set;
            if (!kv.TryGetValue("proxy_set", out set) || set != "1") return;
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    string en, srv, ovr; int e;
                    k.SetValue("ProxyEnable", kv.TryGetValue("proxy_old_enable", out en) && int.TryParse(en, out e) ? e : 0, RegistryValueKind.DWord);
                    if (kv.TryGetValue("proxy_old_server", out srv) && srv.Length > 0) k.SetValue("ProxyServer", srv); else k.DeleteValue("ProxyServer", false);
                    if (kv.TryGetValue("proxy_old_override", out ovr) && ovr.Length > 0) k.SetValue("ProxyOverride", ovr); else k.DeleteValue("ProxyOverride", false);
                }
                Log.Write("Eski surumden kalan proxy ayari geri alindi");
            }
            catch (Exception ex) { Log.Write("Eski proxy ayari geri alinamadi: " + ex.Message); }
        }

        static readonly object saveGate = new object();

        public void Save()
        {
            try
            {
                lock (saveGate)
                {
                    Paths.EnsureDir();
                    File.WriteAllText(Paths.Settings,
                        "version=" + Version + Environment.NewLine +
                        "config=" + Config + Environment.NewLine +
                        "auto_connect=" + (AutoConnect ? "1" : "0") + Environment.NewLine +
                        "auto_update=" + (AutoUpdate ? "1" : "0") + Environment.NewLine +
                        "animation=" + (Animation ? "1" : "0") + Environment.NewLine +
                        "theme=" + Theme + Environment.NewLine +
                        "keep_icon=" + (KeepIcon ? "1" : "0") + Environment.NewLine +
                        "dns=" + Dns + Environment.NewLine +
                        "mode=" + Mode + Environment.NewLine +
                        "lan=" + (LanShare ? "1" : "0") + Environment.NewLine +
                        "ac_guard=" + (AntiCheatGuard ? "1" : "0") + Environment.NewLine +
                        (LanNet != null ? "lan_net=" + LanNet + Environment.NewLine : "") +
                        (Lang != null ? "lang=" + Lang + Environment.NewLine : ""), Encoding.UTF8);
                }
            }
            catch (Exception ex) { Log.Write("Ayarlar kaydedilemedi: " + ex.Message); }
        }
    }

    internal enum State { Off, Connecting, On, Unverified, Error }

    // Arayuzun dile gore metin uretmesi icin durum ayrintisi.
    internal sealed class Info
    {
        public int Try, Total;     // baglanirken: kacinci ayar
        public string Dns;         // DNS yonlendiriliyorsa sunucu adi
        public string Error;       // dil anahtari (errStart / errStopped / errDriver*) ya da ham hata metni
        public int Code;           // errDriverCode: Windows hata kodu
        public string Config;      // acik/dogrulanmamis: calisan GoodbyeDPI ayari (panelde gosterilir)
        public bool Partial;       // dogrulanmamis: Discord'un tum uclari acik ama yakin siteler (Google) gecmedi
        public bool RobloxFail;    // acik: Discord ve siteler tamam, Roblox dogrulanamadi
        public string Vpn;         // acik bir VPN bagdastiricisi varsa adi (cakisabilir, gerekmez)
        public string Paused;      // kapali: oyun anti-hilesi yuzunden duraklatildi (anti-hilenin adi)
    }

    // Gomulu GoodbyeDPI'yi kurar, calistirir, dogrular ve izler.
    internal sealed class Engine
    {
        // Dogrulama: tm4to/easydpi gibi Discord'un acik API'si 200 donmeli (DNS + TLS + DPI ucu birden).
        const string ProbeUrl = "https://discord.com/api/v10/gateway";

        static readonly string[] Files = { "gdpi.dll", "WinDivert.dll", "WinDivert64.sys" };

        readonly object gate = new object();
        readonly Settings settings;
        GdpiRun proc;       // uygulama icindeki GoodbyeDPI calismasi (ayri surec yok)
        bool stuck;         // onceki calisma durmadiysa yenisi baslatilmaz (GoodbyeDPI tek ornekli)
        GdpiRun stuckRun;   // o calisma sonunda biterse stuck temizlenir
        bool dohOn;         // sifreli DNS su an gercekten calisiyor mu
        int gen;            // her Connect/Stop'ta artar; eski arka plan isleri kendini iptal eder
        int crashes;
        int running;        // su an calisan ayar (yedek ayar settings.Config'e kaydedilmez)
        int robloxSearchedFor = -1;   // bu oturumda Roblox icin tum ayarlar denendi; secilen ayar
        int runningDns;     // calisan sifreli DNS saglayicisi (panelde adi)
        Info lastInfo = new Info();   // son bildirilen ayrinti (Recheck VPN degisince gunceller)
        DateTime startedAt;
        State current = State.Off;

        public event Action<State, Info> Changed;   // kilit altinda cagrilir, bloklamamali

        public Engine(Settings s) { settings = s; }

        public State Current { get { lock (gate) return current; } }

        public bool Active { get { var c = Current; return c == State.On || c == State.Unverified || c == State.Connecting; } }

        // ---- kurulum ----

        public static void InstallBinaries()
        {
#if PORTABLE
            CreatePortableBin();
#else
            Directory.CreateDirectory(Paths.Bin);
#endif
            using (var sha = SHA256.Create())
            {
                foreach (var f in Files)
                {
                    byte[] data = Resource(f);
                    string dst = Path.Combine(Paths.Bin, f);
                    if (File.Exists(dst) && Same(sha, File.ReadAllBytes(dst), data)) continue;
                    File.WriteAllBytes(dst, data);
                    if (!Same(sha, File.ReadAllBytes(dst), data)) throw new IOException(f + " yazilamadi");
                    Log.Write("Kuruldu: " + dst);
                }
            }
            // ilk surumden kalanlar (artik kullanilmiyor)
            foreach (var old in new[] { "ciadpi.exe", "doh.ps1", "goodbyedpi.exe" })
            {
                string p = Path.Combine(Paths.Bin, old);
                try { if (File.Exists(p)) { File.Delete(p); Log.Write("Eski dosya silindi: " + p); } } catch (Exception) { }
            }
        }

#if PORTABLE
        static bool portableBinMade;

        // Tasinabilir surum: motor klasorunu (Windows\Temp\SwarlexEasyDpi-<rastgele>) yalniz SYSTEM ve
        // Yoneticiler'e acik, kalitimi kapali izinlerle olusturur; onceki acilislardan kalanlari siler.
        static void CreatePortableBin()
        {
            if (portableBinMade) return;
            string[] olds;
            try { olds = Directory.GetDirectories(Paths.TempRoot, Paths.BinPrefix + "*"); }
            catch (Exception) { olds = new string[0]; }   // temizlik en iyi cabayla: listeleme hatasi baglanmayi durdurmasin
            foreach (string old in olds)
            {
                try
                {
                    // yalniz bizim olusturdugumuz turden (Paths.Trusted)
                    var di = new DirectoryInfo(old);
                    if (Paths.Trusted(di)) di.Delete(true);
                }
                catch (Exception) { }   // onceki calismanin surucusu hala yukluyse: sonra silinir
            }
            // veri klasoru yalniz yoneticiye acik ve sahibi Yoneticiler/SYSTEM (degilse burada durur);
            // bin onun izinlerini miras alir.
            Paths.EnsureDir();
            if (!Directory.Exists(Paths.Bin)) Directory.CreateDirectory(Paths.Bin, Paths.AdminOnly());   // sahip: Yoneticiler
            if (!Paths.Trusted(new DirectoryInfo(Paths.Bin))) throw new IOException("guvenilmeyen motor klasoru: " + Paths.Bin);
            portableBinMade = true;
        }
#endif

        static byte[] Resource(string name)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (s == null) throw new FileNotFoundException("Gomulu kaynak yok: " + name);
                var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray();
            }
        }

        static bool Same(HashAlgorithm h, byte[] a, byte[] b)
        {
            return a.Length == b.Length && Convert.ToBase64String(h.ComputeHash(a)) == Convert.ToBase64String(h.ComputeHash(b));
        }

        // Eski GoodbyeDPI servisi/surecleri WinDivert'i tutuyorsa cakisir. Kapatildiysa surucusu de bosaltilir:
        // hemen ardindan baglanmak, o surucu bosalirken 1058 ile basarisiz oluyordu (kullanici kaydi).
        public static void StopForeign()
        {
            bool stopped = false;
            try
            {
                using (var sc = new System.ServiceProcess.ServiceController("GoodbyeDPI"))
                    if (sc.Status != System.ServiceProcess.ServiceControllerStatus.Stopped)
                    {
                        Log.Write("Cakisan GoodbyeDPI servisi durduruluyor");
                        sc.Stop();
                        sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                        stopped = true;   // zaman asiminda istisna: surucusunu tutan servis calisirken durdurulmaz
                    }
            }
            catch (InvalidOperationException) { }
            catch (Exception ex) { Log.Write("GoodbyeDPI servisi durdurulamadi: " + ex.Message); }
            foreach (var p in Process.GetProcessesByName("goodbyedpi"))
            {
                try { Log.Write("Cakisan goodbyedpi kapatiliyor (" + p.Id + ")"); p.Kill(); if (p.WaitForExit(3000)) stopped = true; }
                catch (Exception) { }
                finally { p.Dispose(); }
            }
            if (stopped) StopDriverServices(TimeSpan.FromSeconds(5));
        }

        // ---- surec ----

        public static string Quote(string s)
        {
            if (s.Length > 0 && s.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return s;
            var sb = new StringBuilder("\"");
            int bs = 0;
            foreach (char c in s)
            {
                if (c == '\\') { bs++; continue; }
                if (c == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', bs); sb.Append(c); }
                bs = 0;
            }
            sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }

        // Uygulama icinde HTTP istegi: harici curl yok (yonetici olarak calisan curl, kullanicinin
        // yazabildigi %APPDATA%\_curlrc dosyasini okurdu). Proxy kullanilmaz; DNS onbellegi tutulmaz
        // ki ayar degisince eski (zehirli) cevap kullanilmasin.
        // Discord uygulamasi discord.com'un yaninda gateway.discord.gg (sohbet baglantisi) ve
        // cdn.discordapp.com'a (resim/dosya) da baglanir. Engel bunlarda ayri olabilir (DNS ya da SNI):
        // yalniz discord.com'a bakmak "yesil ama Discord acilmiyor" sonucunu verirdi. Google: engelli
        // degil ama sunuculari yakin; sahte paketleri sunucuya ulastirip siteleri bozan bir ayari en iyi
        // o yakalar. Roblox (site + oyun indirme CDN'i): hedefin ikincisi; Discord'dan ayri engellenebilir,
        // ama yavas/kapali olabilir: baglanmayi engellemez, yalniz tercih ve uyari icin kullanilir.
        // Bu ek uclarda gecerli sertifikayla gelen herhangi bir HTTP cevabi (404/403/204) yeterli.
        static readonly string[] DiscordProbes = { "https://gateway.discord.gg/", "https://cdn.discordapp.com/" };
        public static readonly string[] RobloxProbes = { "https://www.roblox.com/", "https://setup.rbxcdn.com/" };
        // Yakin sunucular: sahte paketi sunucuya ulastirip siteleri bozan bir ayari yakalar. Google ~4,
        // Fastly (GitHub dosyalari, reddit, Firefox baglanti denetimi) ~3 atlama (olculdu; Istanbul'da da var).
        static readonly string[] NearProbes = { "https://www.google.com/generate_204", "https://github.githubassets.com/" };

        internal struct ProbeResult
        {
            public bool Discord;   // discord.com API 200 + gateway + CDN
            public bool Google;    // yakin sunucular bozulmamis
            public bool Roblox;    // site + CDN
            public bool Ok { get { return Discord && Google; } }
        }

        // Ag degisince (Recheck, acikken) yalniz discord.com: yavas bir CDN calisan baglantiyi koparip
        // tum ayarlari bastan denetmesin.
        public static bool Probe(bool full = true) { var r = Check(full); return full ? r.Ok : r.Discord; }

        // full=false: yalniz discord.com API. Bir Discord ucu basarisiz olunca beklemeden doner (engelli ayar
        // hizli elensin); digerleri icin toplam 5 sn beklenir.
        public static ProbeResult Check(bool full)
        {
            var urls = new List<string> { ProbeUrl };
            var kinds = new List<int> { 0 };                 // 0 Discord, 1 Google, 2 Roblox
            if (full)
            {
                foreach (var u in DiscordProbes) { urls.Add(u); kinds.Add(0); }
                foreach (var u in NearProbes) { urls.Add(u); kinds.Add(1); }
                foreach (var u in RobloxProbes) { urls.Add(u); kinds.Add(2); }
            }
            var reqs = new List<HttpWebRequest>();
            var all = new List<System.Threading.Tasks.Task<bool>>();
            for (int i = 0; i < urls.Count; i++) all.Add(ProbeStart(urls[i], i == 0, reqs));
            // DNS cozumleme req.Timeout'a dahil degil (15 sn'ye kadar surebilir): toplam sureyi sinirla.
            var deadline = DateTime.UtcNow.AddMilliseconds(5000);
            var done = new bool?[all.Count];
            while (true)
            {
                var pending = new List<int>();
                for (int i = 0; i < all.Count; i++) if (done[i] == null) pending.Add(i);
                if (pending.Count == 0) break;
                int left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                int k = left > 0 ? System.Threading.Tasks.Task.WaitAny(pending.ConvertAll(i => (System.Threading.Tasks.Task)all[i]).ToArray(), left) : -1;
                if (k < 0)
                {
                    foreach (int i in pending) { done[i] = false; Log.Write("  dogrulama: zaman asimi (" + urls[i] + ")"); }
                    break;
                }
                int j = pending[k];
                done[j] = all[j].Result;
                if (done[j] == false && kinds[j] == 0)
                {
                    foreach (int i in pending) if (done[i] == null) done[i] = false;   // Discord yok: gerisi onemsiz
                    break;
                }
                // Discord ve Google bittiyse Roblox'a en fazla 2 sn daha: kapali/yavas Roblox her ayari 5 sn bekletmesin
                bool restOnlyRoblox = true;
                for (int i = 0; i < all.Count; i++) if (done[i] == null && kinds[i] != 2) restOnlyRoblox = false;
                if (restOnlyRoblox)
                {
                    var soon = DateTime.UtcNow.AddMilliseconds(2000);
                    if (soon < deadline) deadline = soon;
                }
            }
            foreach (var r in reqs) try { r.Abort(); } catch (Exception) { }   // bitenler icin etkisiz
            var res = new ProbeResult { Discord = true, Google = true, Roblox = true };
            for (int i = 0; i < all.Count; i++)
            {
                if (done[i] == true) continue;
                if (kinds[i] == 0) res.Discord = false; else if (kinds[i] == 1) res.Google = false; else res.Roblox = false;
            }
            if (!full) { res.Google = res.Discord; res.Roblox = false; }
            return res;
        }

        // needOk: yalniz 200 sayilir; degilse herhangi bir HTTP cevabi (TLS ve DNS gecti demektir).
        // LongRunning: kendi is parcacigi; havuz yavas buyurken istekler gec baslayip zaman asimina dusmesin.
        static System.Threading.Tasks.Task<bool> ProbeStart(string url, bool needOk, List<HttpWebRequest> reqs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null;
            req.KeepAlive = false;
            req.Timeout = 4000; req.ReadWriteTimeout = 4000; // hizli secim: engelli ayar 4 sn'de elenir
            req.AllowAutoRedirect = false;
            req.UserAgent = "SwarlexEasyDpi";
            reqs.Add(req);
            return System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                try
                {
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    {
                        bool ok = !needOk || (int)resp.StatusCode == 200;
                        if (!ok) Log.Write("  dogrulama: " + (int)resp.StatusCode + " (" + url + ")");
                        return ok;
                    }
                }
                catch (WebException ex)
                {
                    var r = ex.Response as HttpWebResponse;
                    if (r != null) { int code = (int)r.StatusCode; r.Close(); if (!needOk) return true; Log.Write("  dogrulama: " + code + " (" + url + ")"); return false; }
                    if (ex.Status == WebExceptionStatus.TrustFailure)   // adres ayri: dogrulama beklemesin
                        System.Threading.Tasks.Task.Factory.StartNew(() => Log.Write("  dogrulama: TrustFailure (" + url + ") -> " + Resolved(url)));
                    else if (ex.Status != WebExceptionStatus.RequestCanceled) Log.Write("  dogrulama: " + ex.Status + " (" + url + ")");
                    return false;
                }
                catch (Exception ex) { Log.Write("  dogrulama hatasi: " + ex.Message + " (" + url + ")"); return false; }
            }, System.Threading.CancellationToken.None, System.Threading.Tasks.TaskCreationOptions.LongRunning, System.Threading.Tasks.TaskScheduler.Default);
        }

        public static void ConfigureNet()
        {
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; } // + TLS 1.3
            catch (NotSupportedException) { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
            ServicePointManager.DnsRefreshTimeout = 0;
        }

        [DllImport("dnsapi.dll")] static extern bool DnsFlushResolverCache();
        public static void FlushDns() { try { DnsFlushResolverCache(); } catch (Exception) { } }

        // Turk Telekom engel sayfasi (Shroudly'de de yerlesik). Zehirli DNS cevaplari bunu ya da bogon dondurur.
        static readonly string[] BlockPages = { "195.175.254.2" };

        // Sistem DNS'i Discord adlari icin engel sayfasi / bogon donduruyor mu? (3 sn sinir)
        // Adlar ayri ayri zehirlenebilir (or. discord.com degil ama gateway.discord.gg).
        public static bool DnsPoisoned()
        {
            try { DnsFlushResolverCache(); } catch (Exception) { }
            // async: takilan bir cozumleme is parcacigi havuzunu tutmasin (ardindan gelen Probe gecikmesin)
            var all = new List<System.Threading.Tasks.Task<IPAddress[]>>();
            foreach (string host in new[] { "discord.com", "gateway.discord.gg", "cdn.discordapp.com", "www.roblox.com", "setup.rbxcdn.com" })
                all.Add(Dns.GetHostAddressesAsync(host));
            try { System.Threading.Tasks.Task.WaitAll(all.ToArray(), 3000); } catch (AggregateException) { }
            foreach (var t in all)
            {
                if (t.Status != System.Threading.Tasks.TaskStatus.RanToCompletion) continue;
                foreach (var a in t.Result)
                {
                    if (a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                    if (BlockedAnswer(a)) return true;
                }
            }
            return false;
        }

        // Tanilama: sertifika hatasinda adin cozuldugu adres. ISS engel sayfasi ya da bogon ise DNS zehirli demektir
        // (sifreli DNS'li ayarda: sifreli DNS o an calismamis, sistem DNS'ine dusulmus).
        static string Resolved(string url)
        {
            try
            {
                var t = Dns.GetHostAddressesAsync(new Uri(url).Host);
                if (!t.Wait(1000)) return "?";
                var parts = new List<string>();
                foreach (var a in t.Result)
                {
                    if (a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                    string s = a.ToString();
                    parts.Add(BlockedAnswer(a) ? s + " (engel sayfasi/zehirli DNS)" : s);
                }
                return parts.Count > 0 ? string.Join(", ", parts.ToArray()) : "IPv4 yok";
            }
            catch (Exception) { return "?"; }
        }

        static bool BlockedAnswer(IPAddress a) { return Array.IndexOf(BlockPages, a.ToString()) >= 0 || IsBogon(a.GetAddressBytes()); }

        static bool IsBogon(byte[] b)
        {
            return b[0] == 0 || b[0] == 10 || b[0] == 127 || (b[0] == 169 && b[1] == 254) ||
                   (b[0] == 172 && (b[1] & 0xF0) == 16) || (b[0] == 192 && b[1] == 168) ||
                   (b[0] == 100 && (b[1] & 0xC0) == 64) || b[0] >= 224;
        }

        // ---- baglan / kes ----

        // Kayitli ayardan baslayarak her ayari dener; Discord yanit verince orada kalir.
        // user: kullanici istedi (cokme sayaci sifirlanir) / otomatik yeniden baglanma.
        public void Connect(bool user) { Connect(user, -1); }

        // expected >= 0: yalniz nesil hala buysa (otomatik yeniden baglanma; arada Kapat/Bagla olduysa vazgec)
        void Connect(bool user, int expected)
        {
            int my;
            lock (gate)
            {
                if (expected >= 0 && expected != gen) return;
                my = ++gen; if (user) crashes = 0; KillLocked();
            }
            try { ConnectInner(my); }
            catch (Exception ex)
            {
                Log.Write("Baglanti hatasi: " + ex);
                lock (gate) { if (my == gen) KillLocked(); }
                Raise(my, State.Error, new Info { Error = ex.Message });
            }
        }

        void ConnectInner(int my)
        {
            Raise(my, State.Connecting, new Info());
            // Elle secilmis ayar: yalniz o denenir (otomatik arama yok).
            int mode = settings.Mode;
            bool manual = mode >= 0 && mode < Configs.List.Length;
            var order = new List<int> { manual ? mode : settings.Config };
            if (!manual) for (int i = 0; i < Configs.List.Length; i++) if (i != settings.Config) order.Add(i);
            // ISS DNS'i zehirliyse (engel sayfasi / bogon cevabi) DNS'siz ayarlar zaten basarisiz olur:
            // sifreli DNS'li ayarlari one al (kayitli ayar sifreli DNS'li degilse).
            if (!manual && !Configs.Doh[settings.Config] && DnsPoisoned())
            {
                Log.Write("Sistem DNS'i zehirli gorunuyor; sifreli DNS'li ayarlar once deneniyor");
                var doh = order.FindAll(delegate(int x) { return Configs.Doh[x]; });
                doh.AddRange(order.FindAll(delegate(int x) { return !Configs.Doh[x]; }));
                order = doh;
            }

            int fallback = -1;   // Discord acik ama yakin siteler (Google) bozuk/dogrulanamadi: turuncu yedek
            int noRoblox = -1;   // Discord + Google tamam, Roblox degil: baska ayar Roblox'u da acmazsa bu
            int driverErr = 0;   // WinDivert filtresi acilamadi: Windows hata kodu (panelde anlasilir sebep)
            bool unloaded = false;
            for (int n = 0; n < order.Count; n++)
            {
                int c = order[n];
                if (!Alive(my)) return;
                Raise(my, State.Connecting, n == 0 ? new Info() : new Info { Try = n + 1, Total = order.Count });
                Log.Write("Deneniyor: " + Configs.Describe(c));
                if (!StartConfig(my, c)) continue;
                Thread.Sleep(1200); // WinDivert filtresi ~1 sn icinde devrede
                if (!Running(my))
                {
                    if (!Alive(my)) return;   // yerine yeni bir baglanma gecti: hata kodu artik onun
                    int oe = Gdpi.OpenError();
                    Log.Write("goodbyedpi kapandi" + (oe != 0 ? " (WinDivert hata " + oe + ": " + new System.ComponentModel.Win32Exception(oe).Message + ")" : ""));
                    if (oe == 0) continue;
                    driverErr = oe;
                    // baska bir programin farkli surumlu WinDivert surucusu yuklu (654) ya da bosalmakta olan bir surucu
                    // (1058, or. az once kapatilan GoodbyeDPI'ninki): bir kez durdurup ayni ayari tekrar dene
                    if ((oe == 654 || oe == 1058) && !unloaded)
                    {
                        unloaded = true;
                        lock (gate) { if (my != gen) return; KillLocked(); }   // kendi sifreli DNS tutamacimiz surucuyu tutmasin
                        UnloadForeignDriver(); n--; continue;
                    }
                    // surucunun kendisi acilamiyor: her ayarda ayni olur, digerlerini bosuna deneme
                    if (DriverWide(oe)) break;
                    continue;
                }
                driverErr = 0;   // surucu acildi (or. cakisma giderildi): onceki hata gecersiz
                try { DnsFlushResolverCache(); } catch (Exception) { }
                var r = Check(true);
                if (!r.Ok)
                {
                    Log.Write("Dogrulanamadi: " + Configs.Describe(c) + (r.Discord ? " (Discord acik; yedek)" : ""));
                    if (r.Discord && fallback < 0) fallback = c;
                    continue;
                }
                if (!r.Roblox)
                {
                    Log.Write("Discord acik, Roblox dogrulanamadi: " + Configs.Describe(c));
                    // Bu oturumda zaten tum ayarlar denendi ve hicbiri Roblox'u acmadi: ayni aramayi her
                    // baglanmada (ag degisimi, uyanma) tekrarlama, bu ayarla devam et.
                    if (c == robloxSearchedFor) { if (GoOn(my, c, true)) return; continue; }
                    if (noRoblox < 0) noRoblox = c;
                    continue;
                }
                if (GoOn(my, c, false)) return;
            }

            // Discord'u ve siteleri acan ama Roblox'u acamayan bir ayar: yesil, Roblox uyarisiyla.
            // (yeniden baslatildi: arada ag gitmis olabilir, Discord'a bir kez daha bakilir)
            if (noRoblox >= 0 && StartConfig(my, noRoblox))
            {
                Thread.Sleep(1200);
                robloxSearchedFor = noRoblox;
                if (Probe(false) && GoOn(my, noRoblox, true)) return;
            }

            // Hicbiri tam dogrulanamadi: Discord'u acan bir ayar olduysa onunla, yoksa kayitli ayarla
            // acik kal (internet yok ya da Discord kapali).
            if (!Alive(my)) return;
            int keep = fallback >= 0 ? fallback : manual ? mode : settings.Config;
            // surucu hatasi olsa da Discord'u acmis bir ayar varsa ona donulur
            if ((driverErr == 0 || fallback >= 0) && StartConfig(my, keep))
            {
                Thread.Sleep(1000);
                string vpn = ActiveVpn();
                lock (gate)
                {
                    if (my != gen) return;
                    if (proc != null && !proc.HasExited)
                    {
                        Raise(my, State.Unverified, LiveInfo(keep, fallback >= 0, vpn, false));
                        Log.Write("Hicbir ayar tam dogrulanamadi; acik: " + Configs.Describe(keep));
                        return;
                    }
                }
            }
            if (driverErr != 0) Log.Write("WinDivert surucusu acilamadi (" + driverErr + "): " + DriverHint(driverErr));
            Raise(my, State.Error, driverErr != 0 ? new Info { Error = DriverErrorKey(driverErr), Code = driverErr } : new Info { Error = "errStart" });
        }

        // Surucu hata kodu -> panel metni (dil anahtari). 2/3: dosya yok (antivirus sildi), 5/577/1275: engellendi
        // (antivirus, oyun anti-hilesi, Bellek Butunlugu), 654: baska bir programin farkli surumlu WinDivert'i.
        public static string DriverErrorKey(int code)
        {
            switch (code)
            {
                case 2: case 3: return "errDriverMissing";
                case 5: case 577: case 1275: return "errDriverBlocked";
                case 654: return "errDriverConflict";
                case 1753: return "errDriverBfe";   // Base Filtering Engine (Windows Guvenlik Duvari hizmeti) kapali
                default: return "errDriverCode";
            }
        }

        // Ayardan bagimsiz, surucunun kendisine ait hatalar: diger ayarlar da ayni sekilde basarisiz olur.
        static bool DriverWide(int code) { return DriverErrorKey(code) != "errDriverCode"; }

        static string DriverHint(int code)
        {
            switch (DriverErrorKey(code))
            {
                case "errDriverMissing": return "WinDivert64.sys yok; antivirus karantinaya almis olabilir";
                case "errDriverBlocked": return "surucu engellendi: antivirus, oyun anti-hilesi (Vanguard/FACEIT) ya da Bellek Butunlugu";
                case "errDriverConflict": return "baska bir programin farkli surumlu WinDivert surucusu yuklu (GoodbyeDPI/zapret vb.)";
                case "errDriverBfe": return "Base Filtering Engine (BFE) hizmeti kapali";
                default: return new System.ComponentModel.Win32Exception(code).Message;
            }
        }

        // Baska bir DPI programindan kalan (654) ya da bosalmakta olan (1058) WinDivert surucusunu durdurur. Kendi
        // tutamaclarimiz (motor, sifreli DNS) once kapatilir.
        // Interneti onar: motor durduktan sonra surucuyu de kaldirir. Suren sifreli DNS isleri tutamaci ~10 sn
        // tutabildigi icin daha uzun beklenir. true: surucu durdu ya da zaten yoktu.
        public static bool StopOwnDriver() { return StopDriverServices(TimeSpan.FromSeconds(15)); }

        static void UnloadForeignDriver() { StopDriverServices(TimeSpan.FromSeconds(5)); }

        // Cikista: motor durduktan sonra surucu yuklu kalmasin (WinDivert kendiliginden bosaltmiyor; oyun
        // anti-hileleri program kapaliyken de goruyordu). Cikisi uzatmamak icin kisa bekler.
        public static void UnloadDriverOnExit() { StopDriverServices(TimeSpan.FromSeconds(3)); }

        static bool StopDriverServices(TimeSpan wait)
        {
            bool ok = true;
            foreach (string name in new[] { "WinDivert", "WinDivert14" })
            {
                try
                {
                    using (var sc = new System.ServiceProcess.ServiceController(name))
                        if (sc.Status != System.ServiceProcess.ServiceControllerStatus.Stopped)
                        {
                            Log.Write("WinDivert surucusu durduruluyor: " + name);
                            if (sc.Status != System.ServiceProcess.ServiceControllerStatus.StopPending) sc.Stop();
                            sc.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, wait);
                        }
                }
                catch (InvalidOperationException ex)
                {
                    // 1060: boyle bir hizmet yok (beklenen). Digerleri: durdurma reddedildi (or. baska program tutuyor)
                    var w = ex.InnerException as System.ComponentModel.Win32Exception;
                    if (w == null || w.NativeErrorCode != 1060) { ok = false; Log.Write("WinDivert surucusu durdurulamadi (" + name + "): " + ex.Message); }
                }
                catch (Exception ex) { ok = false; Log.Write("WinDivert surucusu durdurulamadi (" + name + "): " + ex.Message); }
            }
            return ok;
        }

        // Ayari kaydeder ve "acik" bildirir; calisma dogrulama sirasinda olduyse false.
        bool GoOn(int my, int c, bool robloxFail)
        {
            if (!Alive(my)) return false;
            if (settings.Mode < 0 && settings.Config != c) { settings.Config = c; settings.Save(); }   // elle secim otomatigin ogrendigini ezmesin
            string vpn = ActiveVpn();
            // dogrulama surerken surec olmus olabilir: kontrol ve durum ayni kilit altinda
            // (arada olurse HandleExit "baglaniyor" gorup sessiz kalirdi)
            lock (gate)
            {
                if (my != gen) return true;   // yerine yenisi gecti: bu deneme biter
                if (proc == null || proc.HasExited) { Log.Write("goodbyedpi dogrulamadan sonra kapandi"); return false; }
                Raise(my, State.On, LiveInfo(c, false, vpn, robloxFail));
            }
            Log.Write("Baglandi: " + Configs.Describe(c) + (robloxFail ? " (Roblox dogrulanamadi)" : ""));
            return true;
        }

        bool StartConfig(int my, int c)
        {
            lock (gate)
            {
                if (my != gen) return false;
                KillLocked();
                try
                {
                    if (stuck) { Log.Write("Onceki GoodbyeDPI calismasi durmadi; yeniden baslatma gerekli"); return false; }
                    // Sifreli DNS motordan ONCE ve bu is parcaciginda: ikisi ayni anda WinDivert surucusunu
                    // yuklemeye calisirsa (surucu henuz yuklu degilken) biri 1058 ile basarisiz oluyordu.
                    if (Configs.Doh[c])
                    {
                        Gdpi.SetDnsProvider(settings.Dns);
                        runningDns = settings.Dns;
                        int e = Gdpi.DnsStart();
                        dohOn = e == 0;
                        if (e != 0) Log.Write("Sifreli DNS baslatilamadi (kod " + e + "); sistem DNS'i kullaniliyor");
                    }
                    var run = new GdpiRun(Configs.Args(c));
                    running = c;
                    run.Finished += OnExited;
                    proc = run;
                    startedAt = DateTime.Now;
                    run.Start();
                    return true;
                }
                catch (Exception ex) { Log.Write("goodbyedpi baslatilamadi: " + ex.Message); proc = null; return false; }
            }
        }

        bool Alive(int my) { lock (gate) return my == gen; }

        bool Running(int my)
        {
            lock (gate) return my == gen && proc != null && !proc.HasExited;
        }

        // Calisma is parcacigindan gelir; gate'i orada beklememek icin kuyruga alinir
        // (KillLocked gate altinda bu is parcacigini bekleyebilir).
        void OnExited(GdpiRun run)
        {
            ThreadPool.QueueUserWorkItem(delegate { HandleExit(run); });
        }

        void HandleExit(GdpiRun sender)
        {
            lock (gate) if (stuck && sender == stuckRun) { stuck = false; stuckRun = null; Log.Write("Takilan GoodbyeDPI calismasi sonunda durdu"); }
            int my, n;
            lock (gate)
            {
                if (sender != proc) return; // bilerek kapatildi ya da degistirildi (KillLocked birakir)
                proc = null;
                my = gen;
                if (current != State.On && current != State.Unverified) return; // deneme sirasinda: Connect ilerler
                Log.Write("GoodbyeDPI beklenmedik sekilde durdu (kod " + sender.Code + ")");
                if ((DateTime.Now - startedAt).TotalMinutes > 5) crashes = 0;
                n = ++crashes;
            }
            if (n <= 3)
                ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(1500); Connect(false, my); });
            else
            {
                lock (gate) { if (my == gen) { Gdpi.DnsStop(); dohOn = false; } }
                Raise(my, State.Error, new Info { Error = "errStopped" });
            }
        }

        public void Stop() { Stop(null); }

        // pausedBy: oyun anti-hilesi yuzunden durduruldu (panelde "Duraklatildi: ..."), yoksa null.
        public void Stop(string pausedBy)
        {
            int my;
            bool st;
            lock (gate) { my = ++gen; crashes = 0; KillLocked(); st = stuck; }
            Raise(my, st ? State.Error : State.Off, st ? new Info { Error = "errStuck" } : new Info { Paused = pausedBy });
        }

        void KillLocked()
        {
            // Sifreli DNS once ve her durumda: GoodbyeDPI kendiliginden durduysa proc zaten null olur.
            Gdpi.DnsStop();
            dohOn = false;
            var p = proc;
            proc = null;
            if (p == null) return;
            // Finished olayi kuyruga alindigi icin burada beklemek kilitlenme yaratmaz.
            if (!p.StopAndWait(5000)) { stuck = true; stuckRun = p; Log.Write("GoodbyeDPI 5 sn icinde durmadi"); }
        }

        // Durum ve bildirim ayni kilit altinda: gec kalan eski bir "Baglaniyor" yeni "Kapali"nin ustune yazamaz.
        // Ag degisti / uykudan uyanildi: aciksa baglantiyi yeniden dogrula, gerekirse yeniden bagla.
        int rechecking;   // ust uste ag degisikliginde ikinci bir denetim baslamasin

        public void Recheck()
        {
            if (Interlocked.Exchange(ref rechecking, 1) == 1) return;
            try { RecheckInner(); } finally { Interlocked.Exchange(ref rechecking, 0); }
        }

        void RecheckInner()
        {
            int my; State was;
            lock (gate) { if (current != State.On && current != State.Unverified) return; my = gen; was = current; }
            try { DnsFlushResolverCache(); } catch (Exception) { }
            // Dogrulanmamis (or. yedek ayar): yesile gecmek icin Discord ve Google gecmeli; yalniz Discord
            // aciksa turuncu kalir (panel guncellenir). Yesilken yalniz discord.com'a bakilir (yavas CDN
            // baglantiyi koparmasin).
            if (was == State.Unverified)
            {
                var r = Check(true);
                if (!r.Discord) { if (!Settle(my)) return; r = Check(true); }
                if (r.Discord)
                {
                    Log.Write("Ag degisikliginden sonra baglanti saglam" + (r.Ok ? "" : " (yalniz Discord)"));
                    string vpn = ActiveVpn();
                    int c = -1;
                    lock (gate)
                        if (my == gen && current == State.Unverified && proc != null && !proc.HasExited)
                        {
                            Raise(my, r.Ok ? State.On : State.Unverified, LiveInfo(running, !r.Ok, vpn, r.Ok && !r.Roblox));
                            if (r.Ok) c = running;
                        }
                    // yesile gecen ayar kaydedilir: sonraki baglanma ondan baslasin
                    if (c >= 0 && settings.Mode < 0 && settings.Config != c) { settings.Config = c; settings.Save(); }
                    return;
                }
            }
            else
            {
                bool ok = Probe(false);
                if (!ok) { if (!Settle(my)) return; ok = Probe(false); }
                if (ok)
                {
                    Log.Write("Ag degisikliginden sonra baglanti saglam");
                    // VPN acildi/kapandiysa panel uyarisi guncellenir
                    string vpn = ActiveVpn();
                    lock (gate)
                        if (my == gen && current == State.On && proc != null && !proc.HasExited && vpn != lastInfo.Vpn)
                            Raise(my, State.On, LiveInfo(running, false, vpn, lastInfo.RobloxFail));
                    return;
                }
            }
            Log.Write("Ag degisikliginden sonra baglanti yok; yeniden baglaniliyor");
            Connect(false, my);
        }

        // Ag degisikligi cogu zaman kisa surer (Wi-Fi gecisi, IPv6 adres yenileme, VPN bagdastiricisi): ilk
        // denetim basarisizsa motoru hemen yeniden baslatmadan (oyunda/sesli sohbette takilma) biraz bekleyip bir
        // kez daha bakilir. Arada Kapat/Bagla ya da hata olduysa false: denetim orada biter (yeniden baglanilmaz).
        bool Settle(int my)
        {
            Log.Write("Ag degisikliginden sonra denetim basarisiz; 4 sn sonra tekrar bakiliyor");
            Thread.Sleep(4000);
            lock (gate) return my == gen && (current == State.On || current == State.Unverified);
        }

        // Acik/dogrulanmamis durumun ayrintisi (gate altinda: dohOn okunur).
        Info LiveInfo(int c, bool partial, string vpn, bool robloxFail)
        {
            return new Info { Dns = dohOn ? Configs.DnsName(c, runningDns) : null, Config = Configs.List[c], Partial = partial, Vpn = vpn, RobloxFail = robloxFail };
        }

        // Oyun anti-hileleri: yalniz oyunla birlikte calisanlar (EAC, BattlEye). Riot Vanguard ve FACEIT surekli
        // calisir: onlarda duraklatmak programi hep kapali tutardi (surucu acilamazsa zaten hata gosterilir).
        // Windows hizmeti olarak bakilir (surec adi degil): ucuz (surec listesi taranmaz) ve yalniz yonetici
        // hizmet kurabildigi icin siradan bir "EasyAntiCheat.exe" korumayi tetikleyip atlatmayi kapatamaz.
        static readonly string[][] AntiCheats = {
            new[] { "EasyAntiCheat", "Easy Anti-Cheat" }, new[] { "EasyAntiCheat_EOS", "Easy Anti-Cheat" },
            new[] { "BEService", "BattlEye" }, new[] { "EAAntiCheat.GameService", "EA Javelin" },
        };

        // Calisan bir oyun anti-hilesi varsa adi, yoksa null.
        public static string AntiCheatRunning()
        {
            foreach (var ac in AntiCheats)
                if (ServiceRunning(ac[0])) return ac[1];
            return null;
        }

        static bool ServiceRunning(string name)
        {
            try
            {
                using (var sc = new System.ServiceProcess.ServiceController(name))
                    return sc.Status != System.ServiceProcess.ServiceControllerStatus.Stopped;
            }
            catch (Exception) { return false; }   // hizmet yok
        }

        // WinDivert surucusu yuklu mu (motor kapali olsa da: baska bir calisma ya da program birakmis olabilir).
        public static bool DriverLoaded() { return ServiceRunning("WinDivert") || ServiceRunning("WinDivert14"); }

        public Info LastInfo { get { lock (gate) return lastInfo; } }

        // Acik bir VPN tuneli (WireGuard/OpenVPN/...): trafik oradan gidiyorsa DPI atlatma gerekmez ve
        // WinDivert tunel arayuzunde beklendigi gibi calismayabilir (olculdu: Mullvad acikken QUIC engeli
        // tutmadi). Yalniz uyari: baglanti engellenmez.
        public static string ActiveVpn()
        {
            try
            {
                foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                    // Yalniz tum trafigi tasiyan bilinen VPN tunelleri. PPP (Turkiye'de yaygin PPPoE ile
                    // modemsiz baglanti) ve "VPN" gecen LAN oyun araclari (Radmin VPN, Hamachi, ZeroTier) sayilmaz.
                    string d = (n.Description + " " + n.Name).ToLowerInvariant();
                    if (d.Contains("radmin") || d.Contains("hamachi") || d.Contains("zerotier")) continue;
                    bool tunnel = d.Contains("wireguard") || d.Contains("wintun") || d.Contains("tap-windows") || d.Contains("openvpn") ||
                        d.Contains("mullvad") || d.Contains("nordlynx") || d.Contains("protonvpn") || d.Contains("proton vpn") ||
                        d.Contains("expressvpn") || d.Contains("surfshark") || d.Contains("windscribe") || d.Contains("cloudflare warp");
                    if (!tunnel) continue;
                    foreach (var a in n.GetIPProperties().UnicastAddresses)
                        if (a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                            return System.Text.RegularExpressions.Regex.Replace(n.Description, @"[\p{C}]", " ");   // kayda tek satir
                }
            }
            catch (Exception) { }
            return null;
        }

        // Tanilama: Discord, Roblox ve kiyas icin acik siteler; her biri icin kisa sonuc
        // ("ok" ya da hata/zaman asimi). Gecerli sertifikayla gelen herhangi bir HTTP cevabi "ok".
        public static readonly string[][] TestSites = {
            new[] { "Discord", "https://discord.com/api/v10/gateway" },
            new[] { "Discord gateway", "https://gateway.discord.gg/" },
            new[] { "Discord CDN", "https://cdn.discordapp.com/" },
            new[] { "Roblox", "https://www.roblox.com/" },
            new[] { "Roblox CDN", "https://setup.rbxcdn.com/" },
            new[] { "Google", "https://www.google.com/generate_204" },
            new[] { "YouTube", "https://www.youtube.com/" },
        };

        public static string[] RunSiteTest()
        {
            var reqs = new List<HttpWebRequest>();
            var tasks = new List<System.Threading.Tasks.Task<string>>();
            foreach (var s in TestSites)
            {
                string url = s[1];
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Proxy = null; req.KeepAlive = false; req.AllowAutoRedirect = false;
                req.Timeout = 6000; req.ReadWriteTimeout = 6000; req.UserAgent = "SwarlexEasyDpi";
                reqs.Add(req);
                tasks.Add(System.Threading.Tasks.Task.Factory.StartNew(() =>
                {
                    try { using (var r = (HttpWebResponse)req.GetResponse()) return "ok"; }
                    catch (WebException ex)
                    {
                        var r = ex.Response as HttpWebResponse;
                        if (r != null) { r.Close(); return "ok"; }
                        return ex.Status.ToString();
                    }
                    catch (Exception ex) { return ex.GetType().Name; }
                }, System.Threading.CancellationToken.None, System.Threading.Tasks.TaskCreationOptions.LongRunning, System.Threading.Tasks.TaskScheduler.Default));
            }
            try { System.Threading.Tasks.Task.WaitAll(tasks.ToArray(), 8000); } catch (AggregateException) { }
            var res = new string[TestSites.Length];
            for (int i = 0; i < res.Length; i++)
            {
                if (tasks[i].Status == System.Threading.Tasks.TaskStatus.RanToCompletion) res[i] = tasks[i].Result;
                else { res[i] = "Timeout"; try { reqs[i].Abort(); } catch (Exception) { } }
            }
            return res;
        }

        // Tanilama, gecikme: 1.1.1.1'e ICMP ping (motordan hic gecmez: hattin kendisi) ve ayni adrese TCP 443
        // baglanma suresi (donen SYN/ACK motordan gecer). Ikisinin farki motorun ekledigi gecikmedir.
        // Yaklasik: 1.1.1.1 ICMP'yi dusuk oncelikle cevaplayabilir; birkac ms'lik fark ayirt edilmez.
        // Sonuc ms: { ping ortanca, ping en yuksek, kayip (/10), TCP ortanca }; olculemeyen -1.
        public static int[] PingTest()
        {
            var host = new IPAddress(new byte[] { 1, 1, 1, 1 });
            var icmp = new List<long>();
            int lost = 0;
            using (var p = new System.Net.NetworkInformation.Ping())
                for (int i = 0; i < 10; i++)
                {
                    try
                    {
                        var r = p.Send(host, 1000);
                        if (r.Status == System.Net.NetworkInformation.IPStatus.Success) icmp.Add(r.RoundtripTime); else lost++;
                    }
                    catch (System.Net.NetworkInformation.PingException) { lost++; }
                    if (icmp.Count == 0 && lost >= 3) { lost = 10; break; }   // ICMP engelli: bekleme
                    Thread.Sleep(100);
                }
            var tcp = new List<long>();
            for (int i = 0, fails = 0; i < 10 && fails < 3; i++)
            {
                using (var s = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp))
                {
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        var ar = s.BeginConnect(host, 443, null, null);
                        if (ar.AsyncWaitHandle.WaitOne(1500)) { s.EndConnect(ar); tcp.Add((long)Math.Round(sw.Elapsed.TotalMilliseconds)); }
                        else
                        {
                            fails++;
                            s.Close();   // bekleyen baglanmayi iptal et, sonucunu topla (gozlenmeyen hata kalmasin)
                            try { s.EndConnect(ar); } catch (Exception) { }
                        }
                    }
                    catch (System.Net.Sockets.SocketException) { fails++; }
                }
                Thread.Sleep(100);
            }
            icmp.Sort(); tcp.Sort();
            return new[] {
                icmp.Count > 0 ? (int)icmp[icmp.Count / 2] : -1, icmp.Count > 0 ? (int)icmp[icmp.Count - 1] : -1,
                lost, tcp.Count > 0 ? (int)tcp[tcp.Count / 2] : -1 };
        }

        void Raise(int my, State st, Info info)
        {
            lock (gate)
            {
                if (my != gen) return;
                current = st;
                lastInfo = info ?? new Info();
                var h = Changed;
                if (h != null) h(st, info);
            }
        }
    }

    // GoodbyeDPI'nin uygulama icindeki bir calismasi: gdpi.dll'deki gdpi_run bir is parcaciginda
    // engelleyerek calisir; gdpi_stop ile durur. Gorev Yoneticisi'nde ayri bir surec gorunmez.
    internal sealed class GdpiRun
    {
        readonly Thread thread;
        volatile bool done;
        public int Code;                       // 0 = durduruldu, >0 GoodbyeDPI hata kodu, -1 beklenmeyen, -2 cokme
        public event Action<GdpiRun> Finished;

        public GdpiRun(List<string> args)
        {
            var argv = new List<string> { "goodbyedpi" };
            argv.AddRange(args);
            var arr = argv.ToArray();
            thread = new Thread(delegate()
            {
                try { Code = Gdpi.Run(arr); }
                catch (Exception ex) { Log.Write("GoodbyeDPI hatasi: " + ex.Message); Code = -2; }
                done = true;
                var h = Finished;
                if (h != null) h(this);
            }) { IsBackground = true, Name = "GoodbyeDPI", Priority = ThreadPriority.AboveNormal };
        }

        public bool HasExited { get { return done; } }

        // Durdurma bayragi is parcacigi baslamadan sifirlanir: baslarken gelen Stop kaybolmaz.
        public void Start() { Gdpi.Prepare(); thread.Start(); }

        // Durdur ve bitmesini bekle; sure dolarsa false.
        public bool StopAndWait(int ms)
        {
            if (done) return true;
            Gdpi.Stop();
            return thread.Join(ms);
        }
    }

    // gdpi.dll (native\goodbyedpi\engine.c): Program Files\bin'den yuklenir; bagimliligi WinDivert.dll
    // ayni klasorden, digerleri yalniz System32'den aranir.
    internal static class Gdpi
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int RunFn(int argc, [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string[] argv);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void StopFn();

        static readonly object gate = new object();
        public static string DllPath = Paths.GdpiDll;   // testler derleme klasorunu verir
        static IntPtr module;
        static RunFn run;
        static StopFn stop;
        static StopFn prepare;
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int DnsStartFn();
        static DnsStartFn dnsStart;
        static DnsStartFn openError;   // gdpi_open_error_code: son WinDivertOpen hatasi
        static StopFn dnsStop;

        static void Load()
        {
            lock (gate)
            {
                if (module != IntPtr.Zero) return;
                IntPtr m = LoadLibraryEx(DllPath, IntPtr.Zero, 0x100 | 0x800); // DLL_LOAD_DIR | SYSTEM32
                if (m == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "gdpi.dll yuklenemedi");
                IntPtr r = GetProcAddress(m, "gdpi_run"), s = GetProcAddress(m, "gdpi_stop");
                if (r == IntPtr.Zero || s == IntPtr.Zero) throw new EntryPointNotFoundException("gdpi.dll eksik");
                run = (RunFn)Marshal.GetDelegateForFunctionPointer(r, typeof(RunFn));
                stop = (StopFn)Marshal.GetDelegateForFunctionPointer(s, typeof(StopFn));
                IntPtr pr = GetProcAddress(m, "gdpi_prepare");
                if (pr == IntPtr.Zero) throw new EntryPointNotFoundException("gdpi.dll eksik (prepare)");
                prepare = (StopFn)Marshal.GetDelegateForFunctionPointer(pr, typeof(StopFn));
                IntPtr ds = GetProcAddress(m, "dns_start"), dt = GetProcAddress(m, "dns_stop");
                if (ds == IntPtr.Zero || dt == IntPtr.Zero) throw new EntryPointNotFoundException("gdpi.dll eksik (dns)");
                dnsStart = (DnsStartFn)Marshal.GetDelegateForFunctionPointer(ds, typeof(DnsStartFn));
                dnsStop = (StopFn)Marshal.GetDelegateForFunctionPointer(dt, typeof(StopFn));
                IntPtr oe = GetProcAddress(m, "gdpi_open_error_code");
                if (oe == IntPtr.Zero) throw new EntryPointNotFoundException("gdpi.dll eksik (open_error)");
                openError = (DnsStartFn)Marshal.GetDelegateForFunctionPointer(oe, typeof(DnsStartFn));
                IntPtr dp = GetProcAddress(m, "dns_set_provider");
                if (dp == IntPtr.Zero) throw new EntryPointNotFoundException("gdpi.dll eksik (dns_set_provider)");
                dnsProvider = (IntFn)Marshal.GetDelegateForFunctionPointer(dp, typeof(IntFn));
                module = m;
            }
        }

        public static int Run(string[] argv)
        {
            Load();
            var withNull = new string[argv.Length + 1];   // C'deki gibi argv[argc] == NULL
            Array.Copy(argv, withNull, argv.Length);
            return run(argv.Length, withNull);
        }

        public static void Stop() { var s = stop; if (s != null) s(); }
        public static void Prepare() { Load(); prepare(); }

        // Sifreli DNS (dns.c): 0 ya da Windows hata kodu. Durdurma, calismiyorsa bir sey yapmaz.
        public static int DnsStart() { Load(); return dnsStart(); }
        public static void DnsStop() { var s = dnsStop; if (s != null) s(); }

        // Son calismada filtre acilamadiysa Windows hata kodu (2, 5, 577, 654, 1275...), yoksa 0.
        public static int OpenError() { var f = openError; return f != null ? f() : 0; }

        // Sifreli DNS saglayicisi (Configs.DnsProviders sirasi); bir sonraki sorgudan gecerli.
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int IntFn(int v);
        static IntFn dnsProvider;
        public static bool SetDnsProvider(int p) { Load(); return dnsProvider(p) != 0; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr module, string name);
    }
}
