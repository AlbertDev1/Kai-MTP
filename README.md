# Kai-MTP v3.0 Turbo

Ultra-fast **USB 3.0 SuperSpeed + Wi-Fi 6 / Gigabit LAN Hybrid** file transfer suite for **Nintendo Switch 2**.

Transfer huge files (including **> 4 GiB** files on exFAT) between your PC and your Switch 2's microSD card at **200–220+ MiB/s** — with zero driver installs, zero Zadig, and zero command lines.

---

## Measured Real-World Speeds (Switch 2 Hardware, 256 MiB SHA-256 Verified)

| Transfer Mode | Upload (PC -> Switch 2) | Download (Switch 2 -> PC) | Integrity |
| :--- | :---: | :---: | :---: |
| **USB 3.0 + Net (`HYBRID`)** | **220.4 MiB/s** | **193.2 MiB/s** | SHA-256 OK |
| **USB 3.0 Only (`Cable Direct`)** | **201.0 MiB/s** | **168.5 MiB/s** | SHA-256 OK |
| **Net Only (`Wi-Fi`)** | **28.8 MiB/s** | **27.1 MiB/s** | SHA-256 OK |

*(Speeds scale even higher on Gigabit Ethernet Dock + fast microSD Express cards!)*

---

## How It Looks

![Kai-MTP PC Desktop App](assets/kai-mtp-pc-preview.png)

---

## Highlights (v3.0 Turbo)

- **True Hybrid Multi-Link (`USB + Net`)**: Combines **USB 3.0 SuperSpeed** (32–64 MiB streaming chunks) and **4 parallel TCP streams** over Wi-Fi 6 / Gigabit Ethernet on the **same single file** via a lock-free dynamic byte-range allocator.
- **Modern Standalone Windows Desktop App (`Kai-MTP_PC.exe`)**:
  - Single portable 64-bit `.exe` (Windows 10/11) — **no Python, no browser, no Zadig/drivers required**.
  - **Modern Obsidian Dark-Mode UI** with Windows dark title bar, custom anti-aliased Cyan-to-Emerald gradient progress bar, dark-mode SD explorer, right-click context menu, keyboard shortcuts (`F5`, `Del`, `Backspace`, `Enter`, `Ctrl+U`, `Esc`), and live **EN / IT** language toggle.
  - **Auto-discovers Switch 2** automatically over USB and LAN (UDP `:8081`).
  - One-click mode selector: **USB + Net (Hybrid)**, **Net Only (Wi-Fi/LAN)**, or **USB Only (Cable, works completely offline)**.
  - Full **Drag & Drop** for files and folders (streaming `.tar` for small files), **recursive folder download**, **overwrite confirmation dialog** (`Overwrite`, `Overwrite All`, `Skip`, `Cancel`), New Folder, Delete, and built-in **256 MiB / 64 MiB SHA-256 Benchmark**.
- **Modern 1280×720 HD GUI on Switch 2 (`kai-mtp.nro`)**:
  - Full **Touchscreen + Joy-Con / Pro Controller** support with obsidian gradient canvas, themed mode cards, glowing status LEDs, connection readiness checklist, live `USB + NET` split telemetry, SD storage bar, and `[Y]` **EN / IT** toggle.
- **Under-the-Hood Performance Architecture**:
  - **Native Horizon OS `FsFile` Pre-Allocated Direct I/O**: bypasses POSIX/newlib overhead with instant full-size SD pre-allocation (`fsFsCreateFile`) and direct offset writes/reads.
  - **8 MiB Switch USB 3.0 Ping-Pong DMA Buffers** with SuperSpeed 16-packet bursts (`bMaxBurst = 0x0F`).
  - **4 MiB Double-Buffered WPD Streaming Engine** on Windows with zero LOH heap churn and immediate COM release.
  - **Tiered Applet-safe Turbo TCP buffers** (1 MiB / 512 KiB) + Switch 2 CPU Boost Mode.
  - Standard **Windows File Explorer MTP** (`SendObjectPropList` 64-bit > 4 GiB support) and embedded **Browser WebUI (`http://<switch-ip>:8080`)** also work out of the box.

---

## Quick Start (Windows — Zero Setup Required)

> **Requirements:** Any 64-bit Windows 10 or Windows 11 PC. **No drivers, no Zadig, no Python, and no Visual C++ redistributables needed** — Kai-MTP uses Windows' built-in MTP driver out of the box.

1. Download **`Kai-MTP-v3.0.0-release.zip`** from the [Releases](../../releases) page and extract it.
2. Copy **`kai-mtp.nro`** onto your Switch 2's microSD card (for example `sdmc:/switch/kai-mtp.nro`) and launch **Kai-MTP** from the Homebrew Menu.
3. Connect your Switch 2 to your PC with a **USB-C data cable** (USB 3.0+ cable recommended for 200+ MiB/s) and/or connect both devices to the **same Wi-Fi / LAN network**.
4. Double-click **`Kai-MTP_PC.exe`** on Windows:
   - Wait 1–2 seconds: Kai-MTP detects your Switch 2 automatically over USB and LAN.
   - Drag & drop any file or folder straight into the window to upload, or double-click / right-click items to download!

### Which Mode Should I Use?
- **`USB + Net (HYBRID)`** *(recommended)*: Plug in the USB cable **and** keep Wi-Fi/LAN on. Kai-MTP splits every file across both links automatically for maximum speed (**220+ MiB/s**).
- **`USB Only`**: Works 100% offline with just a USB cable (**200+ MiB/s** on USB 3.0, **~35 MiB/s** on USB 2.0).
- **`Net Only`**: Completely wireless over Wi-Fi or Dock Ethernet — no cable needed.

### Switch 2 Controls
- **Touchscreen** or **`L` / `R` / D-Pad Left-Right**: Switch active transfer mode card
- **`Y`** (or tap `[Y] EN/IT`): Toggle language (English / Italiano)
- **`X`** (or tap `[X] IP`): Refresh IP address & SD free space
- **`+`** (or tap `[+] Exit`): Cleanly close USB & network connections and exit

---

## macOS & Linux Users

`Kai-MTP_PC.exe` is a Windows-native application. On **macOS** and **Linux**, you still get high-speed access with zero drivers:
- **Modern Browser WebUI**: Open `http://<switch-ip>:8080` shown on your Switch 2 screen in any browser for drag & drop uploads/downloads (supports > 4 GiB files).
- **4-Stream Turbo CLI** (`tools/kai_turbo.py`, Python 3 stdlib only):
  ```bash
  python3 tools/kai_turbo.py push <switch-ip> my_file.bin /
  python3 tools/kai_turbo.py push <switch-ip> my_folder /target
  python3 tools/kai_turbo.py pull <switch-ip> /my_file.bin .
  ```
- **Standard USB MTP**: Works with OpenMTP / Android File Transfer (macOS) and `libmtp` / GVFS / KIO (Linux).

---

## First-Time Notes & Troubleshooting

- **Windows SmartScreen warning on `Kai-MTP_PC.exe`**: Because `Kai-MTP_PC.exe` is an open-source unsigned executable, Windows SmartScreen may show *"Windows protected your PC"* on first run. Click **More info** -> **Run anyway** (or build it yourself in 2 seconds using the single `csc.exe` command below).
- **Windows Defender Firewall popup**: Allow private network access if prompted so UDP LAN auto-discovery (`:8081`) works. Even if blocked, plugging in the USB cable lets Kai-MTP read your Switch 2's IP directly over USB, or you can enter the IP shown on screen and click **Connect**.
- **Files larger than 4 GiB**: Your microSD card must be formatted as **exFAT** to store single files > 4 GiB. On **FAT32**, any file > 4 GiB is cleanly rejected with an explicit error.
- **Switch 2 not detected over USB**: Make sure `kai-mtp.nro` is open on the Switch 2 screen and that you are using a **data cable** (some USB-C charging cables do not carry data wires). Wait 2 seconds after plugging in, then click **Find Switch 2**.
- **Getting 200+ MiB/s over USB 3.0**: Make sure to use a genuine **USB 3.x (5 Gbps / 10 Gbps) data cable** plugged into a blue/teal USB 3.0 or USB-C port on your PC. Most phone charging cables only wire USB 2.0 (~35 MiB/s).

---

## Building from Source

- **Switch 2 `.nro`** (via `ounce-devkit` Docker image):
  ```bash
  docker run --rm -v "$PWD:/build/kai-mtp" -w /build/kai-mtp ounce-devkit make -j4
  ```
- **Host Protocol & Network Tests (ASan + UBSan)**:
  ```bash
  make -C tests
  ```
- **Windows PC App (`Kai-MTP_PC.exe`, x64)**:
  ```powershell
  & "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize /platform:x64 /target:winexe /win32icon:tools\kaimtp.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /out:Kai-MTP_PC.exe tools\KaiMTP_PC.cs
  ```

---

## Credits & License

Originally forked from **OunceMTP** by **@venustrikes** (Discord: **@twistedfeels** / Telegram: **@venustrikes**).
Licensed under the **ISC License** (see `LICENSE`).
