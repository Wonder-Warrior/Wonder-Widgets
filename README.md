# ✦ Wonder Widgets

A lightweight, modular Windows desktop widgets suite built in native C# (.NET) with **zero external NuGet dependencies**, ultra-low idle RAM (~5–15 MB in tray), and hardware-accelerated layered rendering.

🌐 **[Download from the Official Website](https://wonder-warrior.github.io/Wonder-Widgets/)**  
📦 **[Latest GitHub Releases](https://github.com/Wonder-Warrior/Wonder-Widgets/releases/latest)**

---

## Included Addons

| Addon | Highlights |
| :--- | :--- |
| **◷ Clock** | Curated typography presets, custom Google Fonts downloader, line reordering, soft glow & glass backdrops, `.wwc` preset export/import. |
| **♪ Music** | Real-time Windows media widget (Spotify & all players), dynamic album-art color extraction, spinning vinyl disc, beat-reactive Ghost Echo & glow effects, song change popups. |
| **♪ Lyrics** | Live synchronized lyrics (LRCLIB + enhanced LRC) with **Words in the Sky** & **Classic Scroll**, AI/local word focus with 6 effects (`Ghost Pop`, `Halo Bloom`, `Starburst`, etc.), per-song timing offsets, and live Allow/Exclude desktop zone painter. |
| **ılı Equalizer** | Real-time WASAPI loopback audio visualizer (`Mirrored Bars`, `Classic Bars`, `Smooth Wave`, `Segmented LED`, `Pulse Ring`) with per-app Whitelist/Blacklist and zero-CPU silence sleep. |
| **⌘ Stream Deck** | Global keyboard & mouse macro deck with smart window toggling (auto-maximized), Spotify per-app volume control, and sleek OSD flyouts. |
| **◈ Game Mode** | Universal fullscreen & borderless game detector that automatically pauses selected widgets while gaming and resumes them seamlessly when you return. |
| **✦ Discord RPC** | Fully customizable Discord Rich Presence changer over native Windows Named Pipes with live profile preview, images/GIFs, timers, party size, clickable buttons, and saved profiles. |

---

## Installation

### Option 1: Windows Installer (Recommended)
1. Download **`WonderWidgets-Setup-*.exe`** from the [Download Website](https://wonder-warrior.github.io/Wonder-Widgets/) or [GitHub Releases](https://github.com/Wonder-Warrior/Wonder-Widgets/releases/latest).
2. Run the installer — no administrator privileges required (installs to `%LocalAppData%\WonderWidgets`).
3. Your personal `Config\` folder is always preserved across updates.

### Option 2: Portable
1. Download **`WonderWidgets-Portable-*.zip`**, extract anywhere, and run `WonderWidgets.exe`.

### Built-In Updates
Open the **Wonder Widgets Dashboard → Status → Check for Updates** to check GitHub Releases and install new versions in one click.

---

## Building & Releasing from Source

Requires the **.NET SDK** on Windows (`net11.0-windows`).

```powershell
# Build & package locally without bumping version
.\scripts\release.ps1 -Bump none

# Bump patch version (e.g. 2.4.0 -> 2.4.1), build installer + portable zip, tag, and publish to GitHub Releases
.\scripts\release.ps1 -Bump patch -Publish -Notes "Bug fixes and improvements"

# Bump minor or major version
.\scripts\release.ps1 -Bump minor -Publish
```
