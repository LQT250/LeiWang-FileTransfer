English | [简体中文](README.md)

# LeiWang File Transfer (雷网文件传输)

**Transfer big files between two Windows PCs in a few clicks.**

USB drives are slow, cloud drives throttle you, and Windows file sharing needs a pile of account and permission settings. This tool splits the job into two tabs: share a folder on one PC, download it on the other. Data travels directly between the two machines — no cloud, no server in between.

Windows 10 / 11 (x64) · .NET 8 · WPF · MIT License · no Python, no runtime to install

> The user interface is currently in Chinese only. This README explains every step, so you can still use the app without reading Chinese.

---

## Why this exists

Moving to a new PC is rarely about reinstalling software — it is about hauling hundreds of gigabytes of data across:

- **USB drive / external disk**: copy out, copy back, limited by the port, plus plugging and unplugging
- **Cloud drive**: throttled on both ends, large files frequently time out
- **Built-in Windows sharing**: accounts, permissions, credential errors — most people give up halfway

LeiWang reduces it to: **pick a folder on the sender → enter the address on the receiver → download.**

---

## Features

**Sender**

- Share any folder, any size, any nesting depth
- Automatically detects network adapters and prefers the wired / Thunderbolt one, skipping virtual adapters, VPNs and Bluetooth
- Optional "pack into ZIP before transfer" — noticeably faster when you have many small files
- If the port is taken, it retries the next 50 ports automatically
- One click to open the Windows Firewall port, one click to set a direct-connection static IP (requires admin)
- "Browser self-test" verifies the share works from the same machine
- Live log: who connected, which file finished downloading

**Receiver**

- Enter the address directly, or scan ports 8000–8049 to find the sender
- Browse the sender's folder tree; double-click a folder to enter, a file to download
- Download selected items, or everything in the current folder (recursive)
- Live progress and speed, cancellable at any time
- Duplicate names are auto-numbered — existing files are never overwritten
- Configurable save directory, defaults to a "接收文件" folder on the Desktop

**Transfer**

- Plain HTTP between two local processes; no third-party service or account
- Sender is read-only; any path outside the shared folder is rejected with 403
- Chinese file and folder names fully supported

---

## Quick start

### 1. Download

Grab `雷网文件传输-Windows64-完整版.zip` from the [Releases](../../releases) page. Both computers need the 64-bit build.

### 2. Extract — do not skip this

**The ZIP must be fully extracted before running.** Launching it from inside the archive viewer, or copying only the `.exe` elsewhere, will fail to start because the accompanying runtime files are missing.

### 3. Connect the two computers — pick one

| Method | How | Notes |
| --- | --- | --- |
| Direct cable | Connect the two PCs with an Ethernet or Thunderbolt cable, then use "set direct IP" on each | Fastest; best for tens of GB or more |
| Same router | Connect both PCs to the same router | Most convenient; speed depends on the network |
| Same Wi-Fi | Join the same wireless network | Fine for small batches |

Recommended addresses for a direct connection (the app can set these for you):

- Sender: `192.168.10.1`, mask `255.255.255.0`
- Receiver: `192.168.10.2`, mask `255.255.255.0`

### 4. Transfer

1. On the **sender**, open the first tab, choose the folder, click "开始传输服务" (start service)
2. Click "复制访问地址" (copy address) — you get something like `http://192.168.10.1:8000`
3. On the **receiver**, open the second tab, enter that IP and port, click "连接并浏览文件" (connect and browse)
4. Select files and click "下载选中" (download selected), or "下载当前全部" (download all)
5. Alternatively, open the same address in any phone or tablet browser — no app needed on that device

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

---

## Project structure

```
LeiWangCSharp/
├─ LeiWang.csproj        WPF project (net8.0-windows, win-x64)
├─ App.xaml(.cs)         Entry point and global exception logging
├─ MainWindow.xaml(.cs)  Main window: sender and receiver tabs
├─ ShareServer.cs        Sender-side HTTP server (directory listing + downloads)
├─ ReceiverService.cs    Receiver-side directory parsing and recursive download
├─ NetworkService.cs     Adapter enumeration, static IP, firewall rules, size formatting
└─ app.ico               Application icon
```

## How it works

1. The sender starts a minimal HTTP server on a `TcpListener`, implementing only `GET` and `HEAD`:
   - directory requests return a generated HTML file listing
   - file requests return the file with `Content-Disposition` preserving the original (Chinese) filename
   - every request validates that the resolved path stays inside the shared folder
2. The receiver fetches that HTML with `HttpClient` (system proxy disabled), parses the links, and downloads on demand — streaming straight to disk, so memory use is independent of file size.
3. Both sides are plain desktop processes: no service, no accounts. Closing the app stops all access.

## Security

**Run it only on networks you trust** — home, an office LAN, or two machines joined by a cable.

- Anyone on the same subnet who knows the address can read the shared folder; there is no authentication
- Traffic is plaintext HTTP, with no encryption
- Do not forward the port to the public internet
- Click "停止服务" (stop service) when you are done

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

**Not fast enough?**

- Prefer a cable (Ethernet or Thunderbolt) over Wi-Fi
- With many small files, enable "pack into ZIP" — it removes most per-file round trips
- Avoid having the receiver work on other heavy disk tasks at the same time

**Port already in use?**

The app tries the next 50 ports automatically; the port actually in use is shown in the UI and in the access address.

**Antivirus flags it?**

Self-contained unsigned executables are often flagged heuristically. You can build it yourself from source with the commands above, or point people at this repository so they can verify the origin.

---

## Contributing

Issues and pull requests are welcome. In a PR, please describe:

- which real-world scenario the change addresses
- whether you tested it on two physical machines / a real cable
- for anything touching the network layer, the impact on the security boundary (path validation, read-only, ports)

Known limitations worth improving: no transfer encryption, no resume support, single-threaded downloads, Chinese-only UI.

## License

[MIT](LICENSE)
