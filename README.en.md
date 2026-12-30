English | [简体中文](README.md)

# LeiWang File Transfer (雷网文件传输)

**Transfer big files between two Windows PCs in a few clicks.**

USB drives are slow, cloud drives throttle you, and Windows file sharing needs a pile of account and permission settings. This tool splits the job into two tabs: share a folder on one PC, download it on the other. Data travels directly between the two machines — no cloud, no server in between. An Ethernet cable is enough; if both PCs have a Thunderbolt port, use a Thunderbolt cable instead and it gets roughly ten times faster.

The app opens on a home page with two entries: **File Transfer** (one-off transfers) and **Folder Sync · Preview** (automatic two-way sync plus an in-app file browser and previewer).

Windows 10 / 11 (x64) · .NET 8 · WPF · AGPL-3.0 open source · no Python, no runtime to install

**Website**: [lqt250.github.io/LeiWang-FileTransfer](https://lqt250.github.io/LeiWang-FileTransfer/) ｜ **Direct download**: [offline setup (latest)](https://github.com/LQT250/LeiWang-FileTransfer/releases/latest/download/LeiWang-Offline-Setup.exe) ｜ **Repos**: [Gitee](https://gitee.com/short-haul-flight/LeiWang-FileTransfer) · [GitHub](https://github.com/LQT250/LeiWang-FileTransfer)

> The user interface is currently in Chinese only. This README explains every step, so you can still use the app without reading Chinese.

---

## What's new in v3.2.0

- **Three-zone layout**: collapsible settings column, file list in the middle, transfer queue at the bottom — the liquid-glass look and all 6 palettes stay
- **LAN auto-discovery**: the receiver lists machines that are currently sharing; one click fills in the address and fingerprint
- **Transfer queue**: queued transfers with live progress and speed; pause, resume, cancel. The sender also sees what the other side is downloading
- **SHA-256 verification after transfer**: each file is checked against the server hash
- **Duplicate skipping**: files with matching size and modified time are skipped instead of re-sent
- **Better file list**: sortable columns (folders first, natural name order), Ctrl / Shift multi-select, drag a folder in to switch the share
- **Recent folders**: the last shared and save folders are restored on launch
- **Smoother settings drawer**: backdrop redraw and the panel shadow are suspended during the animation, removing the stutter
- **More reliable sync engine**: multiple fallback locations for its config folder, so the device ID is generated even under restrictive system policies

---

## Why this exists

Moving to a new PC is rarely about reinstalling software — it is about hauling hundreds of gigabytes of data across:

- **USB drive / external disk**: copy out, copy back, limited by the port, plus plugging and unplugging
- **Cloud drive**: throttled on both ends, large files frequently time out
- **Built-in Windows sharing**: accounts, permissions, credential errors — most people give up halfway

LeiWang reduces it to: **pick a folder on the sender → paste the credential-bearing address on the receiver → download.**

---

## Features

**Sender**

- Share any folder, any size, any nesting depth; dropping a folder onto the file list switches the share and starts it
- Automatically detects network adapters and prefers the wired / Thunderbolt one, skipping virtual adapters, VPNs and Bluetooth
- **LAN auto-discovery**: while serving, the app broadcasts on the local network, so the other PC lists this machine and fills in the address and certificate fingerprint with one click
- **Transfer queue**: shows what the other side is downloading right now, with live speed and progress
- Optional "pack into ZIP before transfer" — noticeably faster when you have many small files
- If the port is taken or reserved by the system, it falls back automatically (8000 → 8080 → 8008 → 9443 → 18080) and logs the final port
- The access credential is shown in a monospace field you can select with the mouse, plus a dedicated "copy credential" button; the address and certificate fingerprint each have their own copy buttons
- One click to open the Windows Firewall port, one click to set a direct-connection static IP (requires admin)
- "Browser self-test" verifies the share works from the same machine
- Remembers the last shared folder and restores it on the next launch
- Live log: who connected, which file finished downloading

**Receiver**

- **Auto-discovery**: machines currently sharing on the same LAN appear in a list — one click connects
- Paste the complete credential-and-certificate address for automatic parsing, or enter IP/port/credential/fingerprint separately
- Browse the sender's folder tree; double-click a folder to enter, a file to download; sort by name / size / modified time, with folders always first and names in natural order (file 2 before file 10)
- Ctrl / Shift multi-select; download the selection or everything in the current folder (recursive)
- **Transfer queue**: queued execution with live progress and speed; pause, resume, cancel, plus overall progress and a one-click clear of finished items
- **Automatic SHA-256 verification**: every finished file is checked against the server hash and marked "verified" in the queue
- **Skips duplicates**: files whose size and modified time already match are marked as skipped instead of being sent again
- Duplicate names are auto-numbered — existing files are never overwritten
- Configurable save directory (defaults to a "接收文件" folder on the Desktop) and remembers the last one used

**Transfer**

- Mandatory HTTPS with SHA-256 certificate pinning to verify the sender; no third-party service or account
- The receiver must supply the sender's 26-character random credential (128 bits of entropy); regenerating it immediately invalidates the old one
- Sender is read-only; any path outside the shared folder is rejected with 403
- Chinese file and folder names fully supported

**Folder sync & preview (bundled Syncthing)**

- Ships with the Syncthing 2.2.0 core; the app starts and stops it automatically, so there is nothing extra to install and no web UI to open
- Pair by **device ID**: copy your device ID on one PC, paste it on the other, and the two machines see each other
- Pick a folder to create a fully automatic two-way sync — additions, edits and deletions on either side propagate without pressing a sync button
- The sync index lives on each machine (`.stfolder` plus a local database), so after a network outage only the differences are exchanged
- Browse the synced folder inside the app: double-click to enter a subfolder, single-click to preview images and text files
- Deletions require confirmation and land in a 30-day trash, so an accidental delete can be restored from the sync page
- Works over a plain LAN connection — no account, no cloud drive, no third-party server

**Appearance**

- Three-zone layout: collapsible settings column on the left, file list in the middle, transfer queue pinned at the bottom
- "Bright Aurora Glass" by default — a lighter, airy deep-blue/violet liquid-glass look instead of a near-black background; switch between dark / light / follow-system (updates live when Windows toggles light or dark mode) with 6 palettes (Aurora Blue, Twilight Violet, Mint, Sunset, Rose, Black Gold)
- Three animated backdrop modes — Aurora, Silk and Nebula — rendered frame by frame with no frame-rate cap, matching the display refresh; backdrop redraw pauses while the window is being dragged or resized so the window stays responsive (running transfers and syncs are unaffected), and also pauses when the window is unfocused or minimized
- Click the gear in the title bar to open Appearance Settings: theme, palette, backdrop mode, animation speed, animation intensity, glass opacity and reduce motion; changes preview live and are saved to `%LOCALAPPDATA%\LeiWang\appearance.json`
- The browser directory page automatically shares the same theme, palette and animation settings as the desktop window, and adds a search filter for folders with many files
- The setup wizard uses a simple standard Windows interface; offline installation shows live progress and percentage while extracting

---

## Quick start

### 1. Download and install (recommended: offline setup)

**Download page (use Gitee when GitHub is slow, e.g. inside mainland China)**

| Platform | Download |
| --- | --- |
| Gitee (China) | [gitee.com/short-haul-flight/LeiWang-FileTransfer/releases](https://gitee.com/short-haul-flight/LeiWang-FileTransfer/releases) |
| GitHub | [github.com/LQT250/LeiWang-FileTransfer/releases](https://github.com/LQT250/LeiWang-FileTransfer/releases) |

Grab `LeiWang-Offline-Setup.exe` (about 85 MB; the bundled sync engine is roughly 36 MB once extracted). **The complete program is bundled inside this exe, so it installs without any network access** — ideal for machines that cannot reach GitHub or have unstable connections. Its Chinese wizard follows Welcome → Options → Confirm → Install → Finish, and offers desktop / Start-menu shortcuts.

If your network is fine and you prefer a tiny download, use `LeiWang-Installer.exe` instead (about 120 KB online downloader); it fetches the latest version from GitHub during installation.

### 2. Or download the ZIP manually

Alternatively download `LeiWang-Windows64.zip`. **The ZIP must be fully extracted before running** — launching it from inside the archive viewer, or copying only the `.exe` elsewhere, will fail to start because the accompanying runtime files are missing. Releases up to v2.0.0 ship the ZIP as `雷网文件传输-Windows64-完整版.zip`.

### 3. Connect the two computers — pick one

| Method | How | Speed reference | Best for |
| --- | --- | --- | --- |
| **Thunderbolt cable** | Connect the two PCs with a Thunderbolt / USB4 cable | 10–40 Gbps link (theoretical 1.25–5 GB/s) | Tens of GB to several TB |
| Ethernet cable | Connect the two PCs with a regular network cable | ~110 MB/s on 1 GbE | A few GB to tens of GB |
| Same router | Connect both PCs to the same router | Depends on the router ports | Routine backups |
| Same Wi-Fi | Join the same wireless network | Depends on signal, slowest | Small batches |

Recommended addresses for a direct connection (the app can set these for you):

- Sender: `192.168.10.1`, mask `255.255.255.0`
- Receiver: `192.168.10.2`, mask `255.255.255.0`

### 4. Direct Thunderbolt connection (fastest)

A Thunderbolt cable carries PCIe traffic, so using it as an Ethernet link is roughly ten times faster than a gigabit port — the best option when moving large amounts of data.

**Requirements**

- **Both computers need a Thunderbolt port**: Thunderbolt 3 / 4 or USB4, all of which use the USB-C connector
- **You must use a real Thunderbolt / USB4 cable**: a plain USB-C charging cable or a USB 3.2 data cable does not carry Thunderbolt, and no network adapter will appear
- One Thunderbolt port is not enough — both machines must have one

**Steps**

1. Connect the two computers with the Thunderbolt cable, either end in either port
2. Windows adds a new network adapter, named something like "Thunderbolt Networking" or "USB4 P2P Network Adapter", usually with a `169.254.x.x` address at first
3. On first connection Windows may ask you to approve the attached device — allow it. Some OEM machines require setting the Thunderbolt security level to "allow connected devices" in the vendor's Thunderbolt utility
4. On both machines click "设置直连 IP（管理员）" (set direct IP, admin): sender `192.168.10.1`, receiver `192.168.10.2`, mask `255.255.255.0`
5. On the sender click "放行防火墙端口（管理员）" (open firewall port, admin), then continue with the next step

**Speed expectation**: a Thunderbolt / USB4 link runs at 10–40 Gbps (theoretical 1.25–5 GB/s), and direct gigabit Ethernet sits around 125 MB/s. Real throughput is bounded by the SSDs on both sides — a hard drive or SATA SSD hits the limit long before the cable does.

### 5. Transfer

1. On the **sender**, open the first tab, choose the folder, and click "开始传输服务" (start service). HTTPS is mandatory and plaintext fallback is not available
2. Click "复制访问地址" (copy address) — you get an address like `https://192.168.10.1:8000/credential/#cert=certificate-fingerprint`, containing a 26-character credential and a 64-character SHA-256 fingerprint
3. On the **receiver**, open the second tab and paste the complete address into "发送端 IP" (sender IP). IP, port, credential and fingerprint are recognized automatically. Then click "连接并浏览文件" (connect and browse); manual entry of all four values also works
4. Select files and click "下载选中" (download selected), or "下载当前全部" (download all)
5. Alternatively, open the complete address in any phone or tablet browser — no app needed on that device. See the FAQ for the expected self-signed-certificate warning
6. To revoke an address, click "重新生成凭证" (regenerate credential) on the sender and share the new address

### 6. Folder sync and preview (keep both PCs in agreement)

1. Connect the two computers as described above (cable, Thunderbolt or the same router)
2. On **both** PCs open the app → choose "文件夹同步 · 预览" (folder sync · preview) on the home page → card 01 shows this machine's device ID; click copy
3. On **PC A**, paste PC B's device ID into card 02 and click "连接另一台电脑" (connect device); then do the same on **PC B** with PC A's ID — pairing must be added on both sides
4. On **one** PC choose the folder to sync in card 03 and click "开始同步" (start syncing); once the other side accepts the share, two-way sync is established
5. From then on, any add/edit/delete on either side syncs automatically; the right-hand pane browses that folder — double-click to enter a subfolder, single-click to preview images or text
6. Deleting a file asks for confirmation first, and the removed content goes to a trash kept for 30 days — select it in card 04 and click "恢复到原位置" (restore) when needed

> Syncing uses Syncthing's default port **22000 (TCP + UDP)** plus **21027 UDP** for LAN discovery. If the two machines never connect, allow those ports on both sides (Windows Firewall asks on first launch — choose Allow).

---

## Build from source

Requirements: Windows 10/11 x64 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (a newer SDK also works, as long as the target framework stays `net8.0-windows`).

```powershell
git clone https://github.com/<your-name>/LeiWang-FileTransfer.git
cd LeiWang-FileTransfer
dotnet build LeiWang.sln -c Release
dotnet run --project LeiWang.csproj -c Release
```

Publish a build that runs without installing .NET:

```powershell
# Recommended for distribution: full folder build (most reliable startup)
dotnet publish LeiWang.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=false -o publish\LeiWang

# Single-file build: one exe, but it extracts components on first launch
# and may be blocked by antivirus heuristics
dotnet publish LeiWang.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -o publish\single
```

Or just open `LeiWang.sln` in Visual Studio 2022.

> When sharing the result, zip the **entire output folder**. Sending only the exe will not run.

**About the bundled Syncthing**: folder sync depends on `syncthing.exe` (about 36 MB), and the binary is not committed (see `.gitignore`). Before building locally, extract [Syncthing v2.2.0 windows-amd64](https://github.com/syncthing/syncthing/releases/tag/v2.2.0) into `vendor/syncthing/` (so that `vendor/syncthing/syncthing.exe` exists); the build copies it into the `syncthing/` subfolder of the output. The GitHub Actions workflow in this repository performs this download automatically. Building and running without that folder is fine if you only need file transfer — the sync page will simply report that the engine is missing.

---

## Project structure

```
LeiWangCSharp/
├─ LeiWang.csproj         WPF project (net8.0-windows, win-x64)
├─ App.xaml(.cs)          Entry point and global exception logging
├─ MainWindow.xaml(.cs)   Main window: home page, sender and receiver tabs, appearance drawer
├─ MainWindow.Sync.cs     Sync page: pairing, folder setup, browsing, image/text preview, trash
├─ SyncthingService.cs    Lifecycle and REST management of the bundled Syncthing core
├─ ShareServer.cs         Sender mandatory-HTTPS server, random credentials and downloads
├─ RateLimiter.cs         Per-IP credential failure tracking and temporary blocking
├─ Installer/             Setup wizard (offline bundled build / tiny online downloader)
├─ ReceiverService.cs     Receiver-side directory parsing and recursive download
├─ NetworkService.cs      Adapter enumeration, static IP, firewall rules, size formatting
├─ AppearanceSettings.cs  Appearance model, palette catalog and persistence
├─ ThemeTokens.cs         Theme resolution, dynamic resource injection and page CSS variables
├─ LiquidBackground.cs    Animated liquid backdrop: aurora / silk / nebula (uncapped, refresh-matched)
├─ GlassSurface.cs        Liquid-glass surface with glass base, gloss and separate shadow
├─ GlassButton.cs         Glass button with a separate shadow layer
├─ GlassTabControl.cs     Segmented tabs with a sliding capsule indicator
├─ vendor/syncthing/      Syncthing binary (not committed; place it before building)
├─ app.manifest           High-DPI (PerMonitorV2) and long-path manifest
└─ app.ico                Application icon
```

## How it works

1. The sender starts a minimal mandatory-HTTPS server on a `TcpListener`, implementing only `GET` and `HEAD`:
   - the first path segment is a random credential; missing or incorrect credentials always return 404 before any content is exposed
   - directory requests return a generated HTML file listing
   - file requests return the file with `Content-Disposition` preserving the original (Chinese) filename
   - every authenticated request validates that the resolved path stays inside the shared folder
2. The sender creates an RSA 2048-bit self-signed certificate at startup and encrypts connections with TLS 1.2 / 1.3. The certificate is released when the service stops.
3. The complete address carries the certificate's SHA-256 fingerprint in its `#cert=` fragment, which is never sent to the server. The receiver pins this fingerprint, accepts only the matching certificate, and keeps validating it during subsequent folder and file downloads.
4. The receiver fetches that HTML with `HttpClient` (system proxy disabled), parses the links, and downloads on demand — streaming straight to disk, so memory use is independent of file size.
5. Both sides are plain desktop processes: no cloud service or account system. Closing the app stops all access.
6. Folder sync is handled by the bundled `syncthing.exe`: the app launches the core as a separate process (random local port, random API key, config and index under `%LOCALAPPDATA%\LeiWang\syncthing`), then drives its local REST API to create folders, pair devices and list directory contents. The core stops when the app closes. File contents are transferred directly between the two machines over Syncthing's own TLS channel, not through this app's HTTPS server.

## Security

**Run it only on networks you trust** — home, an office LAN, or two machines joined by a cable.

- Credentials come from the operating system's cryptographic RNG: 16 random bytes are encoded as 26 Crockford Base32 characters, providing 128 bits of entropy (about `3.4 × 10^38` possibilities). Credentials are not repeated during the app's lifetime, and regeneration immediately revokes the old one
- Missing or incorrect credentials always return 404. Five consecutive failures from one source IP block it for 15 minutes; successful authentication resets the counter. High entropy plus throttling makes brute-force guessing impractical
- HTTPS is mandatory, using an RSA 2048-bit self-signed certificate with TLS 1.2 / 1.3; plaintext HTTP fallback is unavailable
- The receiver pins the sender's SHA-256 certificate fingerprint from the complete address, protecting against passive eavesdropping and active man-in-the-middle impersonation. Restarting the service creates a new certificate, so always copy the latest address
- Exchange the complete address through a trusted channel and keep its credential private. Do not forward the port to the public internet; use trusted networks only
- **Sync trust model**: Syncthing accepts connections only from paired device IDs, and a device ID acts as a key — send it only to computers you trust. Once paired, the other side has full add/edit/delete rights on the synced folder
- **Deletion and recovery**: deletes on either side propagate, and the removed content goes into each side's own `.stversions` trash for 30 days before it is purged
- Click "停止服务" (stop service) when you are done. When you no longer need syncing, simply close the app — the engine exits with it

---

## FAQ

**Double-clicking does nothing?**

1. Make sure you extracted the whole ZIP and the `.dll` files sit next to the exe
2. Windows may block unsigned software: right-click the exe → Properties → check "Unblock", or choose "More info → Run anyway" in the SmartScreen prompt
3. Check the error log at `%LOCALAPPDATA%\LeiWang\error.log` — it contains the full exception
4. The build is 64-bit and needs 64-bit Windows 10 or 11

**The other computer cannot open my address?**

- On the sender, click "放行防火墙端口（管理员）" to open the Windows Firewall port
- Confirm both machines are on the same subnet (for example both `192.168.10.x`)
- Use "浏览器自测" (browser self-test) to prove the share works locally first
- For a direct cable, check the cable is seated and both adapters have static IPs set

**No new adapter after plugging in the Thunderbolt cable?**

- Confirm both ends are Thunderbolt ports (Thunderbolt 3/4 or USB4) and that the cable is a real Thunderbolt cable, not a USB-C charging cable
- Click "刷新" (refresh) in the app so it re-enumerates adapters
- Check Device Manager for a Thunderbolt controller with a warning icon; install the vendor's Thunderbolt driver if it is missing
- Some laptops ship with the Thunderbolt port in charging-only mode — enable Thunderbolt networking or device approval in the vendor's utility

**Not fast enough?**

- A Thunderbolt cable first, then an Ethernet cable, and Wi-Fi last
- With many small files, enable "pack into ZIP" — it removes most per-file round trips
- Avoid having the receiver work on other heavy disk tasks at the same time

**Port already in use?**

The app tries the next 50 ports automatically; the port actually in use is shown in the UI and in the access address.

**The browser warns about an untrusted certificate or a non-private connection?**

HTTPS uses a self-signed certificate generated on the sender, so a browser cannot validate it through a public certificate authority. This warning is expected and does not itself mean the files were altered. After confirming that the address came from your sender, choose "Advanced → Proceed". The app's receiver does not blanket-ignore certificate warnings: it accepts only the SHA-256 fingerprint specified in the complete address and rejects a mismatch.

**The credential returns 404, or a newly regenerated address will not connect?**

- Copy the latest complete address; regeneration immediately invalidates the previous address and credential
- Manual credential entry is case-insensitive, and hyphens are optional
- Five consecutive failures from one receiver block it for 15 minutes, and even the correct credential returns 404 during that period. Wait for the block to expire, or stop and restart the sender's service

**Antivirus flags it?**

Self-contained unsigned executables are often flagged heuristically. You can build it yourself from source with the commands above, or point people at this repository so they can verify the origin.

**The sync page says the engine is missing, or it never connects?**

- Make sure `syncthing\syncthing.exe` exists next to the app (extract the whole package, do not copy only the exe)
- Both machines must add each other's device ID; adding only one side means the other refuses the connection
- Allow port `22000` (TCP + UDP) and discovery port `21027` (UDP); accept the Windows Firewall prompt on first launch
- For a direct cable, confirm both ends are on the same subnet and that no VPN or third-party firewall blocks the traffic
- After pairing, each side still needs the synced folder (pick the same directory, or accept the share) before files start moving

**It says "connected" but the other computer shows no files?**

Pairing only makes the two machines aware of each other — both sides must also pick a sync folder before any file moves:

- After choosing a folder on A, open card 03 on B and pick a local directory there too (the paths may differ); only then does syncing start
- From 3.1.1 the status text distinguishes "the other side is offline" from "the other side has not chosen a sync folder yet"
- If you paired the device before choosing the folder, simply restart the app after upgrading (or click "开始同步此文件夹" again) and it repairs itself — no need to pair again

**Syncing deleted a file — can I get it back?**

Yes. Deletions go to a 30-day trash: open card 04 on the sync page, click "刷新" (refresh) to list restorable items, select one and click "恢复到原位置" (restore). If a file with the same name already exists in the original location, the restore is refused and you are asked to resolve the conflict first.

**Cannot reach GitHub, or the installer download is slow?**

Use `LeiWang-Offline-Setup.exe` instead: the complete program is bundled inside it, so once you have that single file it **installs with no network access at all** and never contacts GitHub. Only the tiny `LeiWang-Installer.exe` (online downloader) requires a connection.

---

## Contributing

Issues and pull requests are welcome. In a PR, please describe:

- which real-world scenario the change addresses
- whether you tested it on two physical machines / a real cable
- for anything touching the network layer, the impact on the security boundary (path validation, read-only, ports)

Known limitations worth improving: no resume support, single-threaded downloads, Chinese-only UI.

## License

[GNU Affero General Public License v3.0](LICENSE) (AGPL-3.0) — an OSI-approved open source licence. In short:

- **You may**: use it personally, use it internally inside a company or organisation, modify the source, build it yourself, redistribute it (including for a fee, provided the complete source is offered and the copy stays under AGPL-3.0)
- **You must**: publish the source of any modified version you distribute — including when bundling it into your own product or offering it as a network service — and keep the same AGPL-3.0 grant
- **You may not**: ship it, or a modified version, as closed source, embed it in a closed-source commercial product, or run it as a closed-source hosted service

In other words, making money with it is not forbidden, but building a closed-source product on top of it is: every derivative must remain open.

Copyright (c) 2026 TQL025. Releases up to and including v3.1.2 were published under MIT; copies already obtained stay under that grant and cannot be revoked retroactively. AGPL-3.0 applies from the update of this licence file onward.

The bundled Syncthing sync engine is licensed under the Mozilla Public License 2.0 (see `syncthing\LICENSE.txt` in the install directory) and is not affected by this licence.
