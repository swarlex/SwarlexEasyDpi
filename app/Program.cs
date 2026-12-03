using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("SwarlexEasyDpi")]
[assembly: System.Reflection.AssemblyProduct("SwarlexEasyDpi")]
[assembly: System.Reflection.AssemblyDescription("GoodbyeDPI tabanli DPI engeli asma araci")]
// Yonetici olarak calisirken DllImport'lar uygulama klasorunden (or. Indirilenler) DLL yuklemesin.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace SwarlexEasyDpi
{
    internal static class Program
    {
        // Oturum basina: baska kullanicinin onceden olusturdugu Global\ nesnesi uygulamayi engelleyemesin.
        const string MutexName = @"Local\SwarlexEasyDpi";
        const string ShowName = @"Local\SwarlexEasyDpi.Show";

        [STAThread]
        static int Main(string[] args)
        {
            // Bundan sonra yuklenen DLL'ler yalniz System32'den.
            try { SetDefaultDllDirectories(0x800); } catch (Exception) { }
            // TLS 1.2/1.3 her ag isteginden once (elle "guncellemeleri denetle" acilistan hemen sonra olabilir)
            Engine.ConfigureNet();

#if !PORTABLE
            // Program Ekle/Kaldir'dan: kaldirici (calisan kopyalari kapatir, her seyi temizler)
            if (Array.IndexOf(args, "--uninstall") >= 0)
            {
                Strings.Load(Settings.Load().Lang ?? Strings.Default());   // kullanicinin sectigi dil
                if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return 1;
                return Installer.Uninstall(Array.IndexOf(args, "--quiet") >= 0);
            }
#endif

            bool silent = Array.IndexOf(args, "--tray") >= 0;
            // Guncellemeden sonra eski surum kapanana kadar bekle (kilidi o tutuyor).
            bool afterUpdate = Array.IndexOf(args, "--after-update") >= 0;
            if (afterUpdate) silent = true;

#if !PORTABLE
            // Indirilen exe (Setup) Program Files disindan elle acildi: her zaman kurulum sihirbazi. Kurulu bir
            // surum (calisiyor olsa da) varsa guncelleme/yeniden kurulum olarak; tek ornek kilidinden once, yoksa
            // calisan kopyanin panelini one getirip kapanirdi. Sessiz calisma (--tray) asagidaki eski yoldan.
            if (!silent && !RunningInstalled())
            {
                // ayni anda iki sihirbaz (cift tiklama) ayni dosyalara yazmasin
                using (var setupLock = new Mutex(false, @"Local\SwarlexEasyDpi.Setup"))
                {
                    bool own;
                    try { own = setupLock.WaitOne(0); } catch (AbandonedMutexException) { own = true; }
                    if (!own) return 0;
                    try { return RunSetup(); } finally { setupLock.ReleaseMutex(); }
                }
            }
#endif
            bool created;
            var mutex = new Mutex(false, MutexName);
            try { created = mutex.WaitOne(afterUpdate ? 30000 : 0); }
            catch (AbandonedMutexException) { created = true; } // onceki ornek kilidi birakmadan kapandi
            // "goster" olayi kilitten sonra: guncellemede eskisinin olayi o zamana kadar kapanmis olur.
            bool showCreated;
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName, out showCreated))
            {
                if (!created)
                {
                    // Zaten calisiyor: paneli one getir (one gecebilmesi icin izin ver).
                    AllowSetForegroundWindow(-1);
                    show.Set();
                    return 0;
                }
                if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
                {
                    MessageBox.Show("SwarlexEasyDpi yönetici yetkisi ister (WinDivert sürücüsü için).", "SwarlexEasyDpi",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }

#if !PORTABLE
                // Indirilenler gibi yazilabilir bir klasorden calisiyorsa kendini Program Files'a
                // kopyalayip oradan yeniden baslat; yonetici sureci o klasordeki dosyalara guvenmesin.
                // (Tasinabilir surum kurulmaz: yerinde calisir, motor dosyalari icin bkz. Paths.Bin.)
                if (!RunningInstalled())
                {
                    try
                    {
                        CopySelf();   // sessiz calisma (--tray): sihirbazsiz, eskisi gibi
                        mutex.ReleaseMutex();
                        mutex.Dispose();
                        mutex = null;
                        show.Dispose(); // yeni kopya "goster" olayini kendisi olusturabilsin
                        AllowSetForegroundWindow(-1); // yeni kopyanin paneli one gecebilsin
                        var psi = new ProcessStartInfo(Paths.InstalledExe, silent ? "--tray" : "")
                        { UseShellExecute = false, WorkingDirectory = Paths.Dir };
                        Process.Start(psi).Dispose();
                        return 0;
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Program Files'a kurulamadi, yerinde calisiyor: " + ex.Message);
                        if (mutex == null) return 1;
                    }
                }
#endif

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Write("Beklenmeyen hata: " + e.ExceptionObject); };
                // WPF dongusu (panel animasyonlari); WinForms tepsi simgesi ayni is parcaciginda calisir.
                var wpf = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                wpf.DispatcherUnhandledException += delegate(object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
                {
                    Log.Write("Beklenmeyen hata: " + e.Exception);
                    e.Handled = true;
                };
                // Biz ilk ornegiz ama "goster" olayi zaten varsa onu baska bir surec olusturmus:
                // (or. surekli isaretli birakilmis) kullanma.
                if (!showCreated) Log.Write("Uyari: goster olayi baska bir surec tarafindan olusturulmus; yok sayiliyor");
                using (var app = new TrayApp(silent, showCreated ? show : null))
                {
                    app.Exit += delegate { wpf.Shutdown(); };
                    wpf.Run();
                }
                GC.KeepAlive(mutex);
                show.Dispose(); // once olay, sonra kilit: guncellenmis yeni ornek olayi kendisi olusturabilsin
                try { mutex.ReleaseMutex(); } catch (ApplicationException) { }
                mutex.Dispose();
                return 0;
            }
        }

#if !PORTABLE
        // Kurulum sihirbazi (ilk kurulum, guncelleme ya da yeniden kurulum). "Kur": calisan kurulu kopyayi
        // kapatir, kendini kopyalar, secenekleri uygular; istenirse kurulu kopyayi baslatir.
        static int RunSetup()
        {
            Settings existing = File.Exists(Paths.Settings) ? Settings.Load() : null;
            Strings.Load(existing != null && existing.Lang != null ? existing.Lang : Strings.Default());
            if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            {
                MessageBox.Show(Strings.T("suNeedAdmin"), "SwarlexEasyDpi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
            Version installed = File.Exists(Paths.InstalledExe) ? InstalledVersion() : null;
            if (installed != null && installed == new Version(0, 0, 0)) installed = null;   // surumu okunamadi: yeni kurulum gibi
            bool newer = installed != null && installed > Updater.Current;
            var wiz = new SetupWindow(delegate(SetupOptions o)
            {
                if (!newer)   // daha yeni kurulu surum kapatilmaz, ustune yazilmaz; yalniz secenekler uygulanir
                {
                    Installer.CloseRunning();   // calisan kurulu surum dosyayi kilitler
                    CopySelf();   // hata: istisna (kurulum basarisiz)
                }
                if (o.Lang != null)   // yalniz dil secildiyse
                    try { var st = Settings.Load(); st.Lang = o.Lang; st.Save(); } catch (Exception ex) { Log.Write("Dil kaydedilemedi: " + ex.Message); }
                return Installer.AfterCopy(o);
            }, installed, Installer.CurrentOptions());
            wiz.ShowDialog();
            if (!wiz.Installed || !wiz.Options.Launch) return 0;   // vazgecildi ya da baslatma istenmedi
            AllowSetForegroundWindow(-1);   // kurulu kopyanin paneli one gecebilsin
            Process.Start(new ProcessStartInfo(Paths.InstalledExe, "") { UseShellExecute = false, WorkingDirectory = Paths.Dir }).Dispose();
            return 0;
        }
#endif

        // Kendini Program Files'a kopyalar. Indirilenler'deki eski bir kopya, kendini guncellemis yeni kurulumun
        // ustune yazmaz; once .tmp, sonra yerine: yarim kalan bir yazma "kurulu" sayilmasin.
        static void CopySelf()
        {
            Directory.CreateDirectory(Paths.Dir);
            byte[] me = ReadSelf();
            bool same = File.Exists(Paths.InstalledExe) && SameBytes(File.ReadAllBytes(Paths.InstalledExe), me);
            bool newer = File.Exists(Paths.InstalledExe) && InstalledVersion() > Updater.Current;
            if (newer) Log.Write("Program Files'taki surum daha yeni; o calistiriliyor");
            if (same || newer) return;
            string tmp = Paths.InstalledExe + ".tmp";
            File.WriteAllBytes(tmp, me);
            if (File.Exists(Paths.InstalledExe)) File.Delete(Paths.InstalledExe);
            File.Move(tmp, Paths.InstalledExe);
        }

        static bool RunningInstalled()
        {
            return string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(Paths.InstalledExe), StringComparison.OrdinalIgnoreCase);
        }

        // Calisan exe'nin kendisini okur. Calisan bir exe yeniden adlandirilip yerine baska dosya
        // konabilir; okunan dosyanin bellekteki goruntuyle ayni dosya oldugu (NT yolu) dogrulanir.
        static byte[] ReadSelf()
        {
            using (var fs = new FileStream(Application.ExecutablePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var opened = new StringBuilder(1024);
                if (GetFinalPathNameByHandle(fs.SafeFileHandle, opened, opened.Capacity, 0x2) == 0) throw new IOException("dosya yolu alinamadi");
                var mapped = new StringBuilder(1024);
                if (K32GetMappedFileName(Process.GetCurrentProcess().Handle, GetModuleHandle(null), mapped, mapped.Capacity) == 0) throw new IOException("goruntu yolu alinamadi");
                if (!string.Equals(opened.ToString(), mapped.ToString(), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("calisan exe diskteki dosyayla ayni degil");
                var ms = new MemoryStream();
                fs.CopyTo(ms);
                return ms.ToArray();
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetFinalPathNameByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, StringBuilder path, int len, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int K32GetMappedFileName(IntPtr proc, IntPtr addr, StringBuilder name, int len);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

        static Version InstalledVersion()
        {
            try { return Updater.Norm(FileVersionInfo.GetVersionInfo(Paths.InstalledExe).ProductVersion) ?? new Version(0, 0, 0); }
            catch (Exception) { return new Version(0, 0, 0); }
        }

        static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        [DllImport("kernel32.dll")] static extern bool SetDefaultDllDirectories(uint flags);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    }
}
