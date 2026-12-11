# Changelog

All notable changes. Downloads: [Releases](https://github.com/swarlex/SwarlexEasyDpi/releases).

## 1.2.0

### Added
- **Settings window:** right-click > *Settings* opens a window laid out like Windows 11's Settings (and SwarlexBattery's):
  pages on the left (General, Connection, Troubleshooting, About), each setting on its own card with a switch or a
  drop-down, applied at once. Everything from the old Preferences panel is there, plus the setting, the DNS provider,
  site test, repair, the Defender exclusion, the log and links.
- **Shorter right-click menu:** Connect/Disconnect, *Settings*, the update check, *Diagnostics* and *Exit* (plus the
  LAN address when it is on). Language, the setting, DNS, troubleshooting and the site test moved to Settings.
- **A notice when a game's anti-cheat pauses the connection:** Discord and Roblox stopped working mid-game without
  saying why when Easy Anti-Cheat or BattlEye started. The app now says so, and how to resume or turn the protection
  off.

## 1.1.9

### Fixed
- **"Driver error 1058" when another GoodbyeDPI was running:** the app closed the other GoodbyeDPI at start but then
  tried to connect while that program's packet driver was still loaded, and every setting failed until *Repair
  internet* was pressed. It now removes that driver first, and on error 1058 removes it and tries again by itself.
- The log now shows the address a site resolved to when its certificate is rejected, so a blocked DNS answer (the
  ISP's block page) can be told apart from a broken setting.

## 1.1.8

### Added
- **Ping in the site test** (right-click > *Test sites*): measures ping to 1.1.1.1 (highest value and loss too) and
  says whether the app itself adds any delay, by comparing a ping that never passes the bypass with a connection
  that does. In our tests the app added none.

### Fixed
- **Fewer stalls after a network change:** a short network change (Wi-Fi switch, IPv6 address renewal, a VPN adapter
  coming up) could restart the bypass engine and stall games or voice for a few seconds. The connection is now checked
  again after a moment and the engine restarts only if it is really down.

## 1.1.7

### Fixed
- **Setup opened the app instead of the wizard** when SwarlexEasyDpi was already installed or running. The downloaded
  Setup now always shows the wizard; over an existing install it offers an update (or reinstall), keeps your settings,
  closes the running copy itself and starts with your current shortcut and startup choices.

## 1.1.6

### Added
- **Setup wizard:** the downloaded exe (also published as `SwarlexEasyDpi-Setup.exe`) opens a short wizard when the
  program is not installed yet: language, desktop and Start menu shortcuts, start with Windows, run after setup.
  SwarlexEasyDpi now appears in *Settings > Apps* with an uninstaller that also removes the shortcuts, the startup
  task, the LAN firewall rule, the Defender exclusion and the packet driver. Existing installs get the Apps entry on
  their next start; updates stay automatic.
- **Anti-cheat protection** (Preferences, on by default): while a game's Easy Anti-Cheat, BattlEye or EA Javelin
  service runs, the bypass pauses and the packet driver is removed, then it reconnects when the game closes. Games with
  these anti-cheats could kick players ("Connection terminated by anti-cheat system") just because the driver was
  loaded, even though game traffic is never touched.

### Fixed
- **The packet driver stayed loaded after exiting** the app; it is now removed on exit.

## 1.1.5

### Added
- **Setting** (right-click): *Automatic* (recommended) or one fixed setting - Balanced, Strong or Legacy, each with or
  without encrypted DNS - for networks where the automatic choice does not fit.
- **Encrypted DNS provider:** Cloudflare (default), Google, AdGuard (also blocks ads), Quad9 or OpenDNS.
- **Troubleshooting:** *Defender exclusion* (so Windows Defender does not remove the packet driver) and *Repair
  internet* (removes the driver, clears the DNS cache, reconnects).
- **LAN sharing** (Preferences, off by default): phones and consoles on the same network can use this PC as a proxy
  (Wi-Fi > Proxy > Manual, or automatic with the PAC address shown in the menu). Their connections leave from this PC,
  so the bypass and encrypted DNS apply to them too. Only devices on the local network are accepted; the proxy
  only reaches public IPv4 addresses on web ports (never this PC or the local network). Sharing stays tied to the
  network it was turned on in and does not reopen by itself elsewhere; on a network Windows marks as *Public* it warns
  that phones will be blocked.

### Fixed
- **Encrypted DNS did not start on the first try** when it was the first setting (for example when the provider's DNS
  is poisoned): it and the engine loaded the driver at the same time and one failed (1058), silently falling back to
  the provider's DNS. It is now started first.

## 1.1.4

### Fixed
- **"Could not start" now says why.** When the packet driver (WinDivert) cannot be opened, the panel names the
  cause and what to do: the driver file was removed (antivirus), the driver is blocked (antivirus, a game
  anti-cheat such as Vanguard/FACEIT), or another DPI tool loaded a different driver version. The Windows error code
  is written to the log; before, the log only said the engine stopped.
- **Driver left by another DPI tool:** it is stopped once and the start is retried, instead of failing.
- When the driver cannot be opened, the other settings are no longer tried one by one (they would all fail the same way).

## 1.1.3

### Fixed
- **Some sites did not open and Firefox said there was no internet** while it was on: GitHub's files and images,
  reddit, and Firefox's connection check (all on Fastly, 3 hops away). GoodbyeDPI's automatic TTL was computed in an
  8-bit number, so for a server 3 hops away 3 - 4 wrapped to 255 and was capped at 10: the fake packet reached the
  server and broke the connection. It now gets TTL 2 there, and no fake is sent if none can stop before the server.
  This was also the "delay": pages waited 10 s for the files that never came.
- The connection check now also asks a Fastly server, so a setting that breaks such nearby servers is not shown green.

## 1.1.2

### Added
- **Test sites** (right-click menu): checks Discord, Roblox, Google and YouTube with the current setting and shows
  a summary; the details go to the log (*Diagnostics…*), ready to attach to a bug report.
- **The panel shows the active setting** (and whether encrypted DNS is on).
- **Orange explained:** the panel now says whether Discord works and only other sites (Roblox, Google) could not be
  verified, or nothing could be verified (no internet, or the block was not bypassed), and how to check.
- **VPN warning:** with a VPN on, the bypass is not needed and may conflict; the panel says so.

### Changed
- **Roblox is checked too:** connecting now also needs `www.roblox.com` to answer, and poisoned DNS is detected on
  Roblox names, so a setting that opens Discord but not Roblox is no longer shown green.
- **Lighter while downloading:** the engine no longer handles outgoing packets that carry no data (plain ACKs);
  measured CPU of the app during a 100 MB download went from 0.94 s to 0.05 s. Ping and game traffic (UDP) were
  never touched and stay the same.

## 1.1.1

### Fixed
- **Sites broke while it was on.** The fixed-TTL settings (`--set-ttl 7` / `5`) sent their fake packets far enough
  to reach servers that are only a few hops away (measured: Google 4, Discord/Cloudflare 6), which broke the real
  connection. The settings now use an automatic TTL that follows the server's distance: `-5 -q` first, then
  `-9 --auto-ttl`; the old `-5 --set-ttl 5 -q` is only a last resort. The saved setting starts over once.
  The engine also no longer reuses the previous connection's TTL when a server's distance is unknown. The connection check now
  also asks `www.google.com/generate_204`: a setting that breaks nearby servers is never shown as green (if
  nothing passes everything, one that at least opens Discord is kept, shown orange).
- **Green, but Discord or sites did not open.** The connection check only asked discord.com from the app itself
  (over TCP), so a setting could pass while browsers and the Discord app still failed:
  - the `-5` settings did not block QUIC (HTTP/3), which GoodbyeDPI does not handle; Chrome, Edge and the
    Discord app used it and were blocked. QUIC is now blocked in every setting, so they fall back to TCP.
  - the check now also needs `gateway.discord.gg` (chat connection) and `cdn.discordapp.com` (images, files)
    to answer, and poisoned DNS is detected on those names too.

### Added
- **Portable version** `SwarlexEasyDpi-Portable.exe`: does not copy itself to Program Files and runs where it is.
  Settings and log go to `C:\ProgramData\SwarlexEasyDpi-Portable` (admin-only; not next to the exe, where any
  program could tamper with what the admin-run app writes). No self-update and no *Start with Windows*
  (download the new portable exe instead). Keep the exe in a folder only you control.

## 1.1.0

### Changed
- **One process:** the DPI engine (GoodbyeDPI) now runs inside SwarlexEasyDpi itself instead of as a separate
  `goodbyedpi.exe`, so Task Manager shows only SwarlexEasyDpi. Engine errors (a bad setting, a filter that
  cannot open) are shown in the panel and the log instead of ending the engine process.
- **Right-click menu** like SwarlexBattery's: *Language* and *Preferences* open in a window beside the menu.
- Faster and steadier connection check: the whole check is limited to 5 s, and a connection shown as "not
  verified" turns green on its own once the network is back.

### Added
- **Encrypted DNS (DoH) inside the engine:** when a network also blocks by DNS, DNS queries go over HTTPS to
  Cloudflare (Google as fallback) and the answers are handed back to Windows - without changing any DNS setting.
  It replaces the old plain-DNS redirection to Quad9/Cloudflare, which leaked queries and failed on networks that
  block port 53 to outside servers.
- **Detects poisoned DNS** (Türk Telekom's block page, bogon answers) and then tries the encrypted-DNS settings
  first, so connecting is faster on such networks.
- **Preferences:** start with Windows, keep the icon next to the clock (so the panel opens right above it),
  opening animation, theme (auto / dark / light), check for updates automatically.

### Fixed
- Turning it off while it was still connecting is no longer lost.
- Each release now comes with `LICENSES.txt` (GoodbyeDPI and WinDivert licenses).

## 1.0.0

First release.

### Added
- **One-click DPI bypass** for the whole system, from a tray icon. GoodbyeDPI is built from source and
  embedded; the signed WinDivert driver comes from the official GoodbyeDPI release (SHA-256 checked at build).
- **Automatic setting:** four settings known to work in Turkey are tried in turn (DNS-free ones first) until
  Discord's API answers; the working one is remembered and used first next time.
- **Connect automatically:** at start, and again after a network change or waking from sleep.
- **Panel** above the tray icon with one big on/off button and animations; **menu** on right-click
  (start with Windows, language, updates, diagnostics).
- **Updates** from GitHub Releases, SHA-256 checked, applied with one click.
- **English and Turkish.**
