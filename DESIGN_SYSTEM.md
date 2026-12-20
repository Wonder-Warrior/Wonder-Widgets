# Wonder Widgets — Precision Matte (Lime & Obsidian) Design System

Phase 1 architecture document & full codebase audit.  
**Centralized Token Sources (1:1 parity):**
- **Native Desktop (C# / WinForms .NET 11):** `WonderTheme` in [`WonderWidgets.SDK/WonderControls.cs`](WonderWidgets.SDK/WonderControls.cs)
- **Web Docs:** [`docs/design-tokens.css`](docs/design-tokens.css)

---

## 1. Design Token Reference

| Group | C# Token (`WonderTheme`) | CSS Variable (`docs/design-tokens.css`) | Value | Rule |
| :--- | :--- | :--- | :--- | :--- |
| **Surface** | `Canvas` | `--canvas` | `#0C0D0C` | Base window & page canvas. Never `#000000`. |
| **Surface** | `Surface1` | `--surface-1` | `#131513` | Cards, sidebars, panels, popovers. |
| **Surface** | `Surface2` | `--surface-2` | `#1B1E1B` | Inputs, hover states, elevated interactive tiles. |
| **Border** | `BorderDefault` / `BorderDefaultOpaque` | `--border-default` | `rgba(240, 245, 235, 0.08)` (`#252825`) | Default `1px solid` hairlines & dividers. |
| **Border** | `BorderHover` / `BorderHoverOpaque` | `--border-hover` | `rgba(240, 245, 235, 0.18)` (`#3C403B`) | Hover / focus `1px solid` hairlines. |
| **Text** | `TextPrimary` | `--text-primary` | `#F2F4F0` | Titles, active labels, primary body copy. |
| **Text** | `TextSecondary` | `--text-secondary` | `#9BA097` | Descriptions, inactive labels. |
| **Text** | `TextMetadata` | `--text-muted` | `#5F645C` | Metadata, hints, timestamps, disabled text. |
| **Accent** | `Accent` | `--accent` | `#B4F030` | Primary CTAs, active nav bar, live dots, focus states only. |
| **Accent** | `AccentHover` | `--accent-hover` | `#A0D924` | Primary CTA hover fill. |
| **Accent** | `AccentTint` / `AccentTintOpaque` | `--accent-tint` | `rgba(180, 240, 48, 0.10)` (`#232B16`) | Active nav / selected list item fill. |
| **Accent** | `AccentBorderTint` / `AccentBorderTintOpaque` | `--accent-border-tint` | `rgba(180, 240, 48, 0.30)` (`#43571C`) | Focused inputs & active accent borders. |
| **Accent** | `TextOnAccent` | `--text-on-accent` | `#0C0D0C` | Mandatory dark foreground on `#B4F030` (never white). |
| **Semantic** | `Success` / `Warning` / `Danger` | `--success` / `--warning` / `--danger` | `#4CB86A` / `#D9A126` / `#D94B4B` | Desaturated status colors (+ 10% tint tokens). |
| **Radius** | `RadiusCard` / `RadiusControl` / `RadiusBadge` | `--radius-card` / `--radius-control` / `--radius-badge` | `6px` / `4px` / `2px` | Strict geometry — ban `12px+` rounding & pills. |
| **Motion** | `TransitionMs`, `EaseMechanical(t)` | `--transition-ui` | `150ms cubic-bezier(0.2, 0, 0, 1)` | Mechanical easing; zero bounce or `translateY` card lift. |
| **Elevation** | `OverlayShadow` | `--shadow-overlay` | `0 12px 32px rgba(0,0,0,0.55)` | Floating popups/dropdowns/modals only; zero card/button shadows or green glows. |

### Typography & Windows Font Audit
Audit of installed fonts on the host machine showed `Instrument Sans`, `Inter`, and `JetBrains Mono` are not pre-installed system-wide, while `Segoe UI Semibold` (true 600), `Segoe UI Variable Text`, and `Cascadia Mono` are present.
- **Native WinForms (`WonderTheme`)**: Resolves `Instrument Sans SemiBold` → `Inter SemiBold` → `Segoe UI Semibold` for `FontBrand`/`FontTitle` (true `600` weight, never `800`/`900`), `Instrument Sans Medium` → `Segoe UI Semibold` for `FontSection`, `Instrument Sans` → `Segoe UI Variable Text` → `Segoe UI` (`14px`) for `FontBody`, and `JetBrains Mono` → `Cascadia Mono` → `Consolas` (`11px`) for `FontMicro`. Includes `DrawTrackedString` / `MeasureTrackedWidth` for exact `-0.025em`, `-0.015em`, and `+0.08em` tracking.
- **Win32 Opaque vs. GDI+ Alpha**: GDI+ `OnPaint` uses the exact translucent `rgba(...)` hairline tokens; native Win32 child controls (`TextBox`, `Panel.BackColor`, `ContextMenuStrip`) use the pre-composited opaque tokens so Win32 chrome never renders artifacts.
- **Web (`docs/design-tokens.css`)**: Imports `Instrument Sans` (`400;500;600`) and `JetBrains Mono` (`400;500`) directly via Google Fonts.

---

## 2. Full Codebase UI Audit — Anti-Slop Violations Found

### A. Shared SDK Primitives (`WonderWidgets.SDK/WonderControls.cs`)
| Component | Current Violations | Phase 2 Target Mapping |
| :--- | :--- | :--- |
| `WonderCard` | `16px` radius, vertical `LinearGradientBrush`, specular glass sheen, top rim line, glowing emerald ellipse capsule, gradient divider. | Flat `Surface1` (`#131513`), `RadiusCard` (`6px`), `1px` `BorderDefault`, `FontSection` (`-0.015em`) header + flat `1px` `BorderDefault` divider. |
| `WonderButton` | `11px` radius, `LinearGradientBrush` primary fill, white top specular line, hardcoded `Color.FromArgb(58, 244, 78, 98)` danger fill. | `RadiusControl` (`4px`), flat `Accent` → `AccentHover` (`TextOnAccent` `#0C0D0C`), secondary `Surface2` + `BorderDefault` → `BorderHover`, danger `DangerTint` → `DangerHoverTint` + `DangerBorderTint`, 150ms mechanical hover transition, zero shadows/glows. |
| `WonderNavButton` | `12px` radius, horizontal green gradient fill, hardcoded `(59, 255, 108)` neon border, glowing ellipse behind active bar. | `RadiusControl` (`4px`), flat `Surface1` base → `Surface2` hover; active uses `AccentTint` + crisp `2px` solid `Accent` left indicator bar (zero glow) + `TextPrimary`. |
| `WonderToggle` | Full pill (`11px` radius), green outer halo glow, gradient track, circular thumb drop shadow, white thumb on lime. | Tight `RadiusControl` (`4px`) mechanical switch track (`Surface2` off, `Accent` on), `1px` hairline border, crisp `2px`-radius thumb (`TextSecondary` off, `TextOnAccent` `#0C0D0C` on), 150ms `EaseMechanical` slide. |
| `WonderSlider` | Green outer track glow, gradient fill, circular hover glow halo, double-ring neon/white circular thumb. | Flat `2px` track (`Surface2` + `Accent` active fill), crisp rectangular `RadiusBadge` (`2px`) thumb, `FontMicro` tabular uppercase readout (`TextSecondary` → `Accent` while dragging). |
| `WonderPillSelector` | `11px`/`8px` pill radii, gradient active fill, white top specular line. | Segmented bar (`RadiusControl` `4px` outer, `2px` inner), flat `Surface2` container + `BorderDefault`, active segment uses flat `Accent` + `TextOnAccent` (`#0C0D0C`). |
| `WonderDropdown` | `11px`/`8px` radii, hardcoded `(36, 59, 255, 83)` selected row. | `RadiusControl` (`4px`), `Surface2` + `BorderDefault` → `BorderHover`, crisp vector chevron (`TextSecondary`). Popup uses `Surface1`, `RadiusCard` (`6px`), `BorderHover`, `OverlayShadow`, selected row `AccentTint` + `Accent`. |
| `WonderPixelInput` | `11px`/`7px` radii, hardcoded `(45, 59, 255, 83)` step hover. | `RadiusControl` (`4px`), `Surface2` + `BorderDefault` → `BorderHover`, `FontMono` tabular digits, `2px`-radius step buttons (`Surface1` → `AccentTint`). |
| `WonderColorChip` | `11px`/`6px` radii. | `RadiusControl` (`4px`) container, `RadiusBadge` (`2px`) swatch with `1px` `BorderDefault`, `FontMicro` hex readout. |
| `WonderSparkGraph` | `12px` radius, green area `LinearGradientBrush`. | `RadiusCard` (`6px`) `Canvas`/`Surface2` frame, `1px` `BorderDefault`, `FontMicro` uppercase title + tabular readout, flat `1px` `Accent` polyline + flat `AccentTint` fill (no gradient). |
| `WonderReorderList` & `WonderModuleList` | `10px` pill radii, hardcoded `(46, 59, 255, 83)` drag fill. | `RadiusControl` (`4px`) tiles, `Surface2` + `BorderDefault` → `BorderHover`, dragging uses `AccentTint` + `AccentBorderTint`, `FontMicro` index numbers. |
| `WonderScrollPanel` | `3px` pill scrollbar. | Minimal `4px`-wide flat track (`Canvas`) + `RadiusBadge` (`2px`) thumb (`BorderHoverOpaque` → `Accent` while dragging). |
| **NEW: `WonderTextBox`** | Duplicated `MakeDarkTextBox` copy-pasted across `WonderDiscordRpc`, `WonderLyrics`, `WonderStreamDeck`. | Centralized `WonderTextBox` (`Surface2`, `RadiusControl` `4px`, `BorderDefaultOpaque` → `AccentBorderTintOpaque` on focus, `FontBody`). |
| **NEW: `WonderBadge`** | Ad-hoc pill chips painted inline in `DashboardForm`. | Centralized `RadiusBadge` (`2px`), `FontMicro` uppercase (`+0.08em`), `AccentTint`/`AccentBorderTint` or neutral `Surface2`/`BorderDefault`. |

### B. Host Application (`WonderWidgets.Host`)
- **`DashboardForm.cs`**:
  - **Titlebar**: Remove radial `PathGradientBrush` emerald blob, logo glow halo, logo `LinearGradientBrush`, pill version badge (`10px`), and neon gradient bottom divider → replace with flat `Surface1` (`#131513`), crisp `RadiusControl` (`4px`) flat `Accent` mark with `TextOnAccent` bars, `FontBrand` (`-0.025em`), `RadiusBadge` (`2px`) `FontMicro` version tag, live `Accent` status dot + `FontMicro` count, flat `1px` `BorderDefault` bottom hairline.
  - **Sidebar**: Remove top green gradient wash → flat `Surface1` + `1px` right hairline, `FontMicro` uppercase `"MODULES"` section label (`+0.08em`), clean typographic nav items without decorative sparkles.
  - **Home View**: Remove gradient + radial-blob `18px` hero card and `✦` update banner sparkle; replace gradient/glow squircle icon rows with structured flat `Surface1` (`6px`) rows (`Surface2` hover, `1px` `BorderDefault` → `BorderHover`), crisp status dot + `RadiusBadge` `FontMicro` `ACTIVE`/`IDLE` badge, clean `4px/8px` spacing.
  - **Status View**: Align metadata/uptime/update banner to `FontMicro` tabular telemetry and `8px` spacing grid.
- **`Program.cs`**: Style the WinForms tray `ContextMenuStrip` with a Precision Matte `ToolStripProfessionalRenderer` (`Surface1`, `Surface2` hover, `BorderDefaultOpaque`, `TextPrimary`).

### C. Standalone Installer (`WonderWidgets.Installer/Program.cs`)
- Replace duplicated `SetupTheme` emerald palette, radial glows, gradient buttons, and `11px`/`16px` pill controls with 1:1 Precision Matte tokens (`Canvas`, `Surface1`, `Surface2`, `Accent` + `TextOnAccent`, `6px`/`4px`/`2px` radii, flat progress bar, mechanical `150ms` toggle).

### D. Addon Settings Views (`Addons/*/Wonder*Addon.cs`)
- **Settings Chrome (9 addons)**: Replace duplicate `MakeDarkTextBox` helpers with SDK `WonderTextBox`, replace decorative `✦` `IconGlyph` on `WonderDiscordRpc` & `WonderWallpaper` with crisp geometric glyphs (e.g. `◇` / `▣`), normalize field labels to `FontMicro` uppercase / `FontSmall` (`TextSecondary`), and eliminate hardcoded neon greens/gradients inside dashboard settings panels.
- **Desktop Widgets (Preserved)**: User-configurable desktop overlay themes, presets, glow effects, and all business logic/API calls remain 100% untouched unless explicitly requested.

### E. Web Landing Page (`docs/index.html`)
- Import `docs/design-tokens.css`; eliminate top radial green blob, centered pill badge with glowing dot, `font-weight: 800`, button glow/lift hover, and 3-column gradient "icon-in-colored-box" feature cards in favor of an asymmetric structural grid, hairline dividers, `6px`/`4px`/`2px` radii, and `Instrument Sans` + `JetBrains Mono` hierarchy.

---

## 3. Approval Check Before Phase 2

Please confirm:
1. Approve this Phase 1 token setup & refactor map?
2. Should Phase 2 include **`docs/index.html`** alongside the desktop app (`SDK` + `Host` + `Installer` + `Addons` settings), or desktop app only?
3. Confirm keeping **desktop overlay widget visuals** (Clock/Lyrics/Music/Dock user presets) untouched while refactoring all **Dashboard/Installer/Settings UI** strictly to Precision Matte.
