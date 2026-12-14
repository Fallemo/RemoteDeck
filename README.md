# RemoteDeck

A fast, lightweight, modern **Windows 11 desktop manager** for **TightVNC** and **Microsoft RDP** connections, built with **.NET 8 + WPF + Fluent UI**.

## Screenshots

### Light Mode · Command Center Dashboard
![RemoteDeck Light Mode Dashboard](docs/dashboard-light.jpg)

### Active Multi-Monitor VNC Session · Floating Pill Toolbar (Dark Mode)
![RemoteDeck Active VNC Session](docs/session-dark.jpg)

## Features

- **Modern Fluent UI** — Crisp **Light Mode** by default with instant **Dark Mode** toggle (`🌙 / ☀`), Windows 11 Mica backdrop, and a live Dashboard with online status counters and quick-launch cards.
- **Native TightVNC (RFB 3.8) Engine** — High-speed Gigabit LAN rendering with 64KB buffered streaming, 60fps coalesced redraws, and clipboard sync.
- **Native Microsoft RDP Engine** — Uses Windows' built-in `MsRdpClient` with NLA, SmartSizing, Dynamic Resolution, and full-screen connection bar.
- **AnyDesk / RustDesk-style Monitor Controls**
  - Switch between **All / Monitor 1 / Monitor 2 / Monitor 3** on multi-monitor VNC hosts.
  - **RustDesk Edge-Pan (`↔ Pan`)**: move your mouse to the left/right screen edge to glide smoothly across remote monitors.
  - **Dual-Monitor Fullscreen (`🖥×2`)**: map Remote Monitor 1 & 2 onto your chosen 2 physical monitors (configurable in Settings), with seamless cross-monitor window dragging and per-PC adjustable split ratio (`◀| |▶`) for mixed-resolution monitors.
  - **Single-Monitor Fullscreen (`⛶`)** and **Zoom Slider (`50%–250%`)**.
- **Productivity & Safety**
  - **View-Only by Default** on VNC sessions — click `🖱 Control` only when you're ready to interact.
  - **`Ctrl+K` Quick Connect** — instant search across all PCs or type any new IP/hostname to connect ad-hoc (with 1-click `💾 Save` to any folder).
  - **`Ctrl+F`** sidebar filter, **Middle-Click** to close tabs, **Split View (`1×1`, `2×1`, `2×2`)**, and **Detachable Tabs**.
  - **`📋 Type` (Paste as Keystrokes)** — types clipboard text directly onto remote Lock Screens.
  - **Hierarchical Folders** with Drag & Drop, Create/Rename/Delete, remembered expanded state, **Duplicate** connections, and **Group Credential Inheritance** (encrypted locally with Windows DPAPI).
  - **Import from Remote Desktop Manager (`.rdm`)**, **Backup/Restore (`.rdeck.json`)**, **Auto-Reconnect**, **Auto-Ping (60s)**, **Wake-on-LAN (WoL)**, **System Tray + Global Hotkey (`Ctrl+Shift+K`)**, and **Single-Instance** enforcement.

## Build & Run

Requires **.NET 8 SDK** on Windows 10/11:

```bash
dotnet build -c Release
```

The compiled executable will be in `bin/Release/net8.0-windows/RemoteDeck.exe`.
Local connection data and DPAPI-encrypted credentials are stored per-user in `%AppData%\RemoteDeck\connections.json`.
