// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SwarlexEasyDpi
{
    // LAN paylasimi: ayni agdaki telefon/konsol bu bilgisayari HTTP proxy olarak kullanir. Baglantilari bu
    // bilgisayardan ciktigi icin GoodbyeDPI (ve sifreli DNS) onlara da uygulanir; ayri bir atlatma motoru yok.
    // (Fikir: BypaxDPI'nin LAN paylasimi + PAC'i, MIT. Bu dosya ozgun koddur.)
    //
    // Guvenlik (yonetici surecinde, yerel aga acik):
    //  - varsayilan kapali; yalniz bagdastiricinin alt aginin istemcileri; IP basina ve toplam baglanti siniri
    //  - hedef yalniz genel IPv4 ve web portlari: yerel ag, bu bilgisayarin her adresi, ozel/ayrilmis araliklar
    //    ve IPv6 (bu bilgisayarin genel IPv6'si guvenlik duvarini atlatirdi) reddedilir; denetlenen adrese baglanilir
    //  - baslik boyutu/suresi, DNS ve baglanti zaman asimlari; kapatinca acik tuneller de kesilir
    internal sealed class LanShare : IDisposable
    {
        public const int DefaultPort = 8880;
        public const int PortCount = 10;   // 8880..8889 (guvenlik duvari kurali bu araligi kapsar)
        const int MaxClients = 128;
        const int MaxPerIp = 64;   // sistem proxy'si kullanan telefonda her uygulamanin kendi baglantilari olur
        const int MaxHeader = 16 * 1024;
        const int HeaderTimeout = 10000;   // istek basligi icin (yavas-damla saldirisina karsi)
        const int IdleTimeout = 300000;    // iki yon birden 5 dk sessizse tunel kapanir
        const int WriteTimeout = 60000;    // karsi taraf okumazsa yazma takili kalmasin
        static readonly int[] TunnelPorts = { 443, 80, 8443, 8080 };   // web: SMTP vb. aktarim degil
        static readonly int[] HttpPorts = { 80, 8080 };
        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);   // basliklar bayt bayt korunur

        readonly TcpListener listener;
        readonly IPAddress ip, mask;
        readonly Thread acceptThread;
        readonly object gate = new object();
        readonly HashSet<Socket> live = new HashSet<Socket>();
        readonly Dictionary<IPAddress, int> perIp = new Dictionary<IPAddress, int>();
        int clients;
        volatile bool stopped;
        volatile bool dead;   // dinleyici art arda hata veriyor (or. adres gidip geldi): yeniden acilmali

        public bool Dead { get { return dead; } }

        public IPAddress Address { get { return ip; } }
        public IPAddress Mask { get { return mask; } }
        public int Port { get; private set; }
        public string ProxyText { get { return ip + ":" + Port; } }
        public string PacUrl { get { return "http://" + ip + ":" + Port + "/proxy.pac"; } }

        LanShare(IPAddress ip, IPAddress mask, TcpListener l, int port)
        {
            this.ip = ip; this.mask = mask; listener = l; Port = port;
            acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "LanShare" };
            acceptThread.Start();
        }

        // Yerel ag adresinde (0.0.0.0 degil) dinlemeye baslar; port doluysa araliktaki sonrakini dener.
        public static LanShare Start(out string error) { return Start(FindLan(), out error); }

        public static LanShare Start(LanIf lanIf, out string error)
        {
            error = null;
            if (lanIf == null) { error = "noLan"; return null; }
            for (int port = DefaultPort; port < DefaultPort + PortCount; port++)
            {
                var l = new TcpListener(lanIf.Ip, port);
                try { l.Start(64); }
                catch (SocketException) { continue; }
                Log.Write("LAN paylasimi acildi: " + lanIf.Ip + ":" + port);
                return new LanShare(lanIf.Ip, lanIf.Mask, l, port);
            }
            error = "noPort";
            return null;
        }

        // ---- yerel ag bagdastiricisi

        internal sealed class LanIf { public IPAddress Ip, Mask, Gateway; public string Name; }

        // Internete giden yolun bagdastiricisi (yonlendirme tablosuna gore; paket gonderilmez), ozel IPv4 ve
        // sanal degilse. Wi-Fi + kablo ayni anda bagliyken telefonlarin oldugu degil baska kart secilmesin.
        public static LanIf FindLan()
        {
            IPAddress primary = null;
            try
            {
                using (var u = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    u.Connect(new IPEndPoint(IPAddress.Parse("1.1.1.1"), 53));   // UDP: yalniz yol secilir
                    primary = ((IPEndPoint)u.LocalEndPoint).Address;
                }
            }
            catch (Exception) { }
            LanIf first = null;
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up) continue;
                    if (n.NetworkInterfaceType != NetworkInterfaceType.Ethernet && n.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 &&
                        n.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet && n.NetworkInterfaceType != NetworkInterfaceType.FastEthernetT) continue;
                    string d = (n.Description + " " + n.Name).ToLowerInvariant();
                    bool virt = false;
                    foreach (var w in new[] { "virtual", "vethernet", "hyper-v", "vmware", "virtualbox", "wsl", "docker", "hamachi", "radmin", "zerotier",
                                              "wireguard", "wintun", "tap-windows", "openvpn", "mullvad", "nordlynx", "vpn", "loopback", "npcap" })
                        if (d.Contains(w)) { virt = true; break; }
                    if (virt) continue;
                    var props = n.GetIPProperties();
                    IPAddress gw = null;
                    foreach (var g in props.GatewayAddresses)
                        if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) { gw = g.Address; break; }
                    if (gw == null) continue;
                    foreach (var a in props.UnicastAddresses)
                    {
                        if (a.Address.AddressFamily != AddressFamily.InterNetwork || a.IPv4Mask == null) continue;
                        if (!IsPrivate(a.Address.GetAddressBytes())) continue;   // yalniz ozel (ev/is) agi
                        var li = new LanIf { Ip = a.Address, Mask = a.IPv4Mask, Gateway = gw, Name = n.Name };
                        if (primary != null && a.Address.Equals(primary)) return li;
                        if (first == null) first = li;
                    }
                }
            }
            catch (Exception ex) { Log.Write("LAN adresi bulunamadi: " + ex.Message); }
            return first;
        }

        [DllImport("iphlpapi.dll")] static extern int SendARP(uint dest, uint src, byte[] mac, ref int len);

        // Agin kimligi: agecidinin donanim adresi (ayni IP araligi baska agda da olabilir). Bilinemezse null.
        public static string NetworkId(LanIf li)
        {
            if (li == null || li.Gateway == null) return null;
            try
            {
                var mac = new byte[8]; int len = 6;   // Microsoft ornegi gibi 8 bayt (6 yazilir)
                if (SendARP(BitConverter.ToUInt32(li.Gateway.GetAddressBytes(), 0), 0, mac, ref len) != 0 || len < 6) return null;
                return BitConverter.ToString(mac, 0, 6);
            }
            catch (Exception) { return null; }
        }

        static bool IsPrivate(byte[] b)
        {
            return b[0] == 10 || (b[0] == 172 && (b[1] & 0xF0) == 16) || (b[0] == 192 && b[1] == 168);
        }

        // Internet disi her IPv4: hedef olarak reddedilir. (IPv6 hic kullanilmaz: bkz. Dial.)
        static bool IsNonPublic(IPAddress a)
        {
            byte[] b = a.GetAddressBytes();
            return b[0] == 0 || b[0] == 10 || b[0] == 127 || (b[0] == 169 && b[1] == 254) || (b[0] == 172 && (b[1] & 0xF0) == 16) ||
                   (b[0] == 192 && b[1] == 168) || (b[0] == 100 && (b[1] & 0xC0) == 64) || b[0] >= 224 ||
                   (b[0] == 192 && b[1] == 0 && b[2] == 0) ||          // 192.0.0.0/24 (IETF)
                   (b[0] == 198 && (b[1] & 0xFE) == 18) ||            // 198.18.0.0/15 (test; fake-IP DNS)
                   (b[0] == 192 && b[1] == 0 && b[2] == 2) || (b[0] == 198 && b[1] == 51 && b[2] == 100) || (b[0] == 203 && b[1] == 0 && b[2] == 113);
        }

        // Bu bilgisayarin herhangi bir bagdastiricidaki IPv4 adresi mi (genel adres olsa da: kendine baglanma
        // guvenlik duvarindan gecmez). Her seferinde okunur.
        internal static bool IsLocalMachine(IPAddress a)
        {
            try
            {
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                    foreach (var u in n.GetIPProperties().UnicastAddresses)
                        if (u.Address.Equals(a)) return true;
            }
            catch (Exception) { return true; }   // bilinemiyorsa reddet
            return false;
        }

        bool SameSubnet(IPAddress a)
        {
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            if (a.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] x = a.GetAddressBytes(), y = ip.GetAddressBytes(), m = mask.GetAddressBytes();
            for (int i = 0; i < 4; i++) if ((x[i] & m[i]) != (y[i] & m[i])) return false;
            return true;
        }

        // ---- baglanti kabul

        void AcceptLoop()
        {
            int errors = 0;
            while (!stopped)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); errors = 0; }
                catch (Exception ex)
                {
                    if (stopped) return;
                    // dinleyici art arda hata veriyor (or. Wi-Fi gidip geldi, adres ayni): oldu say, yeniden acilsin
                    if (++errors == 1) Log.Write("LAN paylasimi kabul hatasi: " + ex.Message);
                    if (errors >= 25) { dead = true; Log.Write("LAN paylasimi dinleyicisi calismiyor; yeniden acilacak"); return; }
                    Thread.Sleep(200);
                    continue;
                }
                IPAddress remote = null;
                bool admitted = false;
                try
                {
                    remote = ((IPEndPoint)c.Client.RemoteEndPoint).Address;   // istemci hemen kopduysa atar
                    if (!Admit(remote)) { c.Close(); continue; }
                    admitted = true;
                    var cc = c; var rr = remote;
                    new Thread(delegate()
                    {
                        Track(cc.Client, true);
                        try { Handle(cc); } catch (Exception) { }
                        finally { Track(cc.Client, false); try { cc.Close(); } catch (Exception) { } Release(rr); }
                    }) { IsBackground = true, Name = "LanShare client" }.Start();
                }
                catch (Exception)
                {
                    // is parcacigi baslamadiysa yeri ve soketi birak
                    try { c.Close(); } catch (Exception) { }
                    if (admitted) Release(remote);
                }
            }
        }

        bool Admit(IPAddress remote)
        {
            if (!SameSubnet(remote)) return false;
            lock (gate)
            {
                int n;
                perIp.TryGetValue(remote, out n);
                if (clients >= MaxClients || n >= MaxPerIp) return false;
                perIp[remote] = n + 1; clients++;
                return true;
            }
        }

        void Release(IPAddress remote)
        {
            lock (gate)
            {
                int n;
                if (perIp.TryGetValue(remote, out n)) { if (n <= 1) perIp.Remove(remote); else perIp[remote] = n - 1; }
                clients--;
            }
        }

        void Track(Socket s, bool add)
        {
            lock (gate)
            {
                if (add && stopped) { try { s.Close(); } catch (Exception) { } return; }
                if (add) live.Add(s); else live.Remove(s);
            }
        }

        // ---- istek

        // Istek basligini okur (\r\n\r\n'e kadar, en fazla MaxHeader). Baslik + ayni okumada gelen fazla veri.
        static bool ReadHead(NetworkStream s, out string head, out byte[] extra)
        {
            head = null; extra = new byte[0];
            var buf = new byte[MaxHeader];
            int len = 0;
            var deadline = DateTime.UtcNow.AddMilliseconds(HeaderTimeout);
            while (len < buf.Length)
            {
                int left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (left <= 0) return false;
                s.ReadTimeout = left;
                int n;
                try { n = s.Read(buf, len, buf.Length - len); } catch (IOException) { return false; }
                if (n <= 0) return false;
                len += n;
                for (int i = Math.Max(0, len - n - 3); i + 3 < len; i++)
                    if (buf[i] == '\r' && buf[i + 1] == '\n' && buf[i + 2] == '\r' && buf[i + 3] == '\n')
                    {
                        head = Latin1.GetString(buf, 0, i + 4);
                        extra = new byte[len - i - 4];
                        Array.Copy(buf, i + 4, extra, 0, extra.Length);
                        return true;
                    }
            }
            return false;
        }

        static void Reply(NetworkStream s, string status, string type, string body)
        {
            byte[] b = Encoding.UTF8.GetBytes(body ?? "");
            byte[] h = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + b.Length +
                "\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
            var all = new byte[h.Length + b.Length];
            Array.Copy(h, all, h.Length); Array.Copy(b, 0, all, h.Length, b.Length);
            try { s.Write(all, 0, all.Length); } catch (Exception) { }
        }

        void Handle(TcpClient c)
        {
            c.NoDelay = true;
            var s = c.GetStream();
            s.WriteTimeout = WriteTimeout;
            string head; byte[] extra;
            if (!ReadHead(s, out head, out extra)) return;
            int eol = head.IndexOf("\r\n", StringComparison.Ordinal);
            string[] req = head.Substring(0, eol).Split(' ');
            if (req.Length != 3 || !req[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) { Reply(s, "400 Bad Request", "text/plain", "bad request"); return; }
            string method = req[0], target = req[1];

            if (method == "CONNECT") { Tunnel(c, target, extra); return; }
            if (target.StartsWith("/", StringComparison.Ordinal)) { Local(s, method, target); return; }
            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) { Forward(c, method, target, req[2], head.Substring(eol + 2), extra); return; }
            Reply(s, "400 Bad Request", "text/plain", "bad request");
        }

        // Bu sunucuya dogrudan istek: PAC dosyasi ve kurulum sayfasi.
        void Local(NetworkStream s, string method, string path)
        {
            if (method != "GET" && method != "HEAD") { Reply(s, "405 Method Not Allowed", "text/plain", ""); return; }
            if (path == "/proxy.pac" || path == "/wpad.dat")
            {
                // ad bir kez cozulur (her istekte dort kez telefonun DNS'ine sorulmasin); cozulemezse proxy
                string pac = "function FindProxyForURL(url, host) {\n" +
                    "  if (isPlainHostName(host) || shExpMatch(host, \"*.local\")) return \"DIRECT\";\n" +
                    "  var ip = dnsResolve(host);\n" +
                    "  if (ip && (isInNet(ip, \"10.0.0.0\", \"255.0.0.0\") || isInNet(ip, \"172.16.0.0\", \"255.240.0.0\") ||\n" +
                    "      isInNet(ip, \"192.168.0.0\", \"255.255.0.0\") || isInNet(ip, \"127.0.0.0\", \"255.0.0.0\"))) return \"DIRECT\";\n" +
                    "  return \"PROXY " + ProxyText + "; DIRECT\";\n}\n";
                Reply(s, "200 OK", "application/x-ns-proxy-autoconfig", method == "HEAD" ? "" : pac);
                return;
            }
            string html = "<!doctype html><meta charset=utf-8><meta name=viewport content='width=device-width'><title>SwarlexEasyDpi</title>" +
                "<body style='font-family:system-ui;max-width:32em;margin:2em auto;padding:0 1em;line-height:1.5'>" +
                "<h2>SwarlexEasyDpi - LAN</h2>" +
                "<p><b>Wi-Fi &gt; Proxy &gt; Manuel / Manual</b><br>Sunucu / Server: <b>" + ip + "</b><br>Port: <b>" + Port + "</b></p>" +
                "<p><b>Wi-Fi &gt; Proxy &gt; Otomatik / Automatic (PAC)</b><br><b>" + PacUrl + "</b></p>" +
                "<p>PlayStation / Xbox: " + (Strings.Lang == "tr" ? "ağ ayarlarında proxy sunucusu olarak yukarıdaki adres ve port." : "set the address and port above as the proxy server in network settings.") + "</p></body>";
            Reply(s, "200 OK", "text/html; charset=utf-8", method == "HEAD" ? "" : html);
        }

        // host:port cozulur (5 sn); yalniz genel IPv4 adreslere ve izinli portlara baglanilir. Basarisizsa null.
        // IPv6 kullanilmaz: bu bilgisayarin ve ag cihazlarinin genel IPv6 adresleri "genel" gorunur ve guvenlik
        // duvarini atlatirdi. Denetlenen adresin kendisine baglanilir (DNS yeniden baglama etkisiz).
        static TcpClient Dial(string host, int port, int[] allowedPorts, out string why)
        {
            why = "502 Bad Gateway";
            if (Array.IndexOf(allowedPorts, port) < 0) { why = "403 Forbidden"; return null; }
            IPAddress[] addrs;
            IPAddress lit;
            string h = host.Trim('[', ']');
            if (IPAddress.TryParse(h, out lit)) addrs = new[] { lit };
            else
            {
                var t = System.Threading.Tasks.Task.Run(() => Dns.GetHostAddresses(h));
                try { if (!t.Wait(5000)) return null; addrs = t.Result; }
                catch (Exception) { return null; }
            }
            bool any = false;
            foreach (var a0 in addrs)
            {
                var a = a0.IsIPv4MappedToIPv6 ? a0.MapToIPv4() : a0;
                if (a.AddressFamily != AddressFamily.InterNetwork) continue;
                if (IsNonPublic(a) || IsLocalMachine(a)) { why = "403 Forbidden"; continue; }
                any = true;
                var c = new TcpClient(AddressFamily.InterNetwork);
                try
                {
                    var ar = c.BeginConnect(a, port, null, null);
                    if (ar.AsyncWaitHandle.WaitOne(10000) && c.Connected) { c.EndConnect(ar); c.NoDelay = true; return c; }
                }
                catch (Exception) { }
                try { c.Close(); } catch (Exception) { }
                why = "502 Bad Gateway";
            }
            if (!any && why != "403 Forbidden") why = "502 Bad Gateway";
            return null;
        }

        static bool SplitHostPort(string hp, int defPort, out string host, out int port)
        {
            host = hp; port = defPort;
            int colon = hp.LastIndexOf(':');
            if (colon > 0 && hp.IndexOf(']') < colon)
            {
                host = hp.Substring(0, colon);
                if (!int.TryParse(hp.Substring(colon + 1), out port) || port < 1 || port > 65535) return false;
            }
            return host.Length > 0 && host.Length <= 255;
        }

        void Tunnel(TcpClient c, string target, byte[] extra)
        {
            var s = c.GetStream();
            string host; int port;
            if (!SplitHostPort(target, 443, out host, out port)) { Reply(s, "400 Bad Request", "text/plain", ""); return; }
            string why;
            using (var up = Dial(host, port, TunnelPorts, out why))
            {
                if (up == null) { Reply(s, why, "text/plain", ""); return; }
                Track(up.Client, true);
                try
                {
                    byte[] ok = Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n");
                    s.Write(ok, 0, ok.Length);
                    var us = up.GetStream();
                    us.WriteTimeout = WriteTimeout;
                    if (extra.Length > 0) us.Write(extra, 0, extra.Length);   // 200'u beklemeden gelen veri (or. ClientHello)
                    Pump(c.Client, s, up.Client, us);
                }
                finally { Track(up.Client, false); }
            }
        }

        // Duz HTTP: istek satiri (ham yol korunur) ve Connection basliklari yeniden yazilir, tek istek (Connection: close).
        void Forward(TcpClient c, string method, string target, string version, string headers, byte[] body)
        {
            var s = c.GetStream();
            Uri u;
            if (!Uri.TryCreate(target, UriKind.Absolute, out u) || u.Scheme != "http") { Reply(s, "400 Bad Request", "text/plain", ""); return; }
            int slash = target.IndexOf('/', "http://".Length);
            string path = slash < 0 ? "/" : target.Substring(slash);   // normallestirilmemis ham yol
            string why;
            using (var up = Dial(u.Host, u.Port, HttpPorts, out why))
            {
                if (up == null) { Reply(s, why, "text/plain", ""); return; }
                Track(up.Client, true);
                try
                {
                    var sb = new StringBuilder(method + " " + path + " " + version + "\r\n");
                    bool hasHost = false;
                    foreach (string line in headers.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string l = line.ToLowerInvariant();
                        if (l.StartsWith("proxy-connection:") || l.StartsWith("connection:") || l.StartsWith("proxy-authorization:") || l.StartsWith("keep-alive:")) continue;
                        if (l.StartsWith("host:")) hasHost = true;
                        sb.Append(line).Append("\r\n");
                    }
                    if (!hasHost) sb.Append("Host: ").Append(u.IsDefaultPort ? u.Host : u.Authority).Append("\r\n");   // HTTP/1.0
                    sb.Append("Connection: close\r\n\r\n");
                    var us = up.GetStream();
                    us.WriteTimeout = WriteTimeout;
                    byte[] h = Latin1.GetBytes(sb.ToString());
                    us.Write(h, 0, h.Length);
                    if (body.Length > 0) us.Write(body, 0, body.Length);
                    Pump(c.Client, s, up.Client, us);
                }
                finally { Track(up.Client, false); }
            }
        }

        // Iki yonlu kopyalama. Bir yon biterse (FIN) karsi tarafa yalniz "gonderme bitti" iletilir, diger yon
        // tamamlanir. Bos kalma iki yon icin ortak: uzun bir indirmede sessiz istek yonu baglantiyi kesmez.
        void Pump(Socket ca, NetworkStream a, Socket cb, NetworkStream b)
        {
            ca.SendTimeout = cb.SendTimeout = WriteTimeout;   // karsi taraf okumazsa gonderme takili kalmasin
            long last = DateTime.UtcNow.Ticks;
            var other = new Thread(delegate() { Copy(b, cb, ca, ref last); }) { IsBackground = true, Name = "LanShare pump" };
            other.Start();
            Copy(a, ca, cb, ref last);
            other.Join();
        }

        void Copy(NetworkStream from, Socket fromSock, Socket toSock, ref long last)
        {
            var buf = new byte[32 * 1024];
            from.ReadTimeout = Timeout.Infinite;
            try
            {
                while (!stopped)
                {
                    // 15 sn'de bir uyan (okuma zaman asimi soketi belirsiz birakabilir; Poll birakmaz): iki yon
                    // birden 5 dk sessizse bitir, degilse beklemeye devam
                    if (!fromSock.Poll(15000000, SelectMode.SelectRead))
                    {
                        if (new TimeSpan(DateTime.UtcNow.Ticks - Interlocked.Read(ref last)).TotalMilliseconds < IdleTimeout) continue;
                        break;
                    }
                    int n = from.Read(buf, 0, buf.Length);   // veri ya da kapanis hazir: beklemez
                    if (n <= 0) { try { toSock.Shutdown(SocketShutdown.Send); } catch (Exception) { } return; }   // yari kapanis
                    Interlocked.Exchange(ref last, DateTime.UtcNow.Ticks);
                    toSock.Send(buf, 0, n, SocketFlags.None);
                }
            }
            catch (Exception) { }
            // hata, bos kalma ya da kapatma: iki ucu da kapat (diger yon de biter)
            try { fromSock.Close(); } catch (Exception) { }
            try { toSock.Close(); } catch (Exception) { }
        }

        // ---- guvenlik duvari: yalniz yerel alt agdan, yalniz bu program ve port araligi icin

        const string RuleName = "SwarlexEasyDpi LAN";

        // Dinlemeden ONCE eklenir (yoksa Windows'un kendi izin penceresi cikip "engelle" kurali birakabilir).
        public static bool AllowFirewall()
        {
            RemoveFirewall();
            return Netsh("advfirewall firewall add rule name=\"" + RuleName + "\" dir=in action=allow protocol=TCP localport=" + DefaultPort + "-" + (DefaultPort + PortCount - 1) +
                  " remoteip=localsubnet profile=private,domain program=\"" + System.Windows.Forms.Application.ExecutablePath + "\"");
        }

        public static void RemoveFirewall()
        {
            Netsh("advfirewall firewall delete rule name=\"" + RuleName + "\"");
        }

        static bool Netsh(string args)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), args)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    var o = p.StandardOutput.ReadToEndAsync();
                    var e = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(10000)) { try { p.Kill(); } catch (Exception) { } Log.Write("netsh zaman asimi"); return false; }
                    if (p.ExitCode != 0 && !args.Contains("delete rule"))
                        Log.Write("Guvenlik duvari kurali eklenemedi (" + p.ExitCode + "): " + (o.Wait(1000) ? o.Result.Trim() : "") + (e.Wait(1000) ? e.Result.Trim() : ""));
                    return p.ExitCode == 0;
                }
            }
            catch (Exception ex) { Log.Write("Guvenlik duvari kurali: " + ex.Message); return false; }
        }

        public void Dispose()
        {
            stopped = true;
            try { listener.Stop(); } catch (Exception) { }
            // acik tuneller ve bekleyen istekler de kesilir (kapatinca paylasim hemen biter)
            List<Socket> all;
            lock (gate) { all = new List<Socket>(live); live.Clear(); }
            foreach (var s in all) try { s.Close(); } catch (Exception) { }
            Log.Write("LAN paylasimi kapandi");
        }
    }
}
