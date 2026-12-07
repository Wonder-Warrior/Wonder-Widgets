#Requires AutoHotkey v2.0
#SingleInstance Off
ListLines(false)
SetWinDelay(-1)
SetControlDelay(-1)

; Terminate any previously running instances of this script
for proc in ComObjGet("winmgmts:").ExecQuery("Select ProcessId, CommandLine from Win32_Process where Name like '%AutoHotkey%'") {
    try {
        if ((InStr(proc.CommandLine, A_ScriptFullPath) || InStr(proc.CommandLine, A_ScriptName)) && proc.ProcessId != DllCall("GetCurrentProcessId", "UInt"))
            ProcessClose(proc.ProcessId)
    }
}
Sleep(150)

; --- SPOTIFY API CREDENTIALS & STATE ---
global ClientID     := "67c1d07b161443d39e85b0dda98dcb6e"
global ClientSecret := "802682fbae9c4c5d80daa950d37daa47"
global RefreshToken := "AQBYp7u-2b2bNtFW8KvJtgDze1mvLN8fFDbVRotR3_GZIIepNByQdnyXeM6-UqfNK94n-CE1rqRw6o-IjjPXub_4U5g7Qm42uInNcQMHaf7pqE_UD7KIthLHHhVCpfrHJ8U"
global AccessToken  := ""
global CurrentVol   := -1

; --- SEELEN UI FLYOUT DESIGN SYSTEM (@seelen/flyouts + @default/theme) ---
global FLYOUT_PLACEMENT     := "top"  ; Placement: Top
global FLYOUT_SIDE_MARGIN   := 30     ; Side Margin: 30 (CSS px)
global FLYOUT_DURATION_MS   := 4000   ; Time to show: 4 seconds
global FLYOUT_FADE_MS       := 150    ; shared/index.scss: opacity 150ms ease-out

global SLU_CONTENT_W        := 256    ; 16rem
global SLU_CONTENT_H        := 24     ; 1.5rem
global SLU_PADDING          := 8      ; --spacing-xs: 0.5rem
global SLU_GAP              := 8      ; --spacing-xs: 0.5rem
global SLU_SHADOW_MARGIN    := 10     ; .flyout { margin: 10px }
global SLU_RADIUS_CARD      := 10     ; --radius-m: 10px
global SLU_RADIUS_SLIDER    := 6      ; --radius-s: 6px
global SLU_ICON_SIZE        := 16     ; 1em
global SLU_VALUE_LABEL_W    := 32     ; 2.5em at 0.8rem (0.8 * 16 * 2.5 = 32px)

global DPR                  := A_ScreenDPI / 96.0
global CARD_W               := Round((SLU_CONTENT_W + SLU_PADDING * 2) * DPR)
global CARD_H               := Round((SLU_CONTENT_H + SLU_PADDING * 2) * DPR)
global SHADOW_MARGIN        := Round(SLU_SHADOW_MARGIN * DPR)
global WIN_W                := CARD_W + SHADOW_MARGIN * 2
global WIN_H                := CARD_H + SHADOW_MARGIN * 2

global ICON_DIR             := A_ScriptDir . "\icons"

; --- GDI+ INITIALIZATION & CACHED RESOURCES ---
global hGdiplus := DllCall("LoadLibrary", "Str", "gdiplus", "Ptr")
global gToken   := 0
pInf := Buffer(24, 0), NumPut("UInt", 1, pInf)
DllCall("gdiplus\GdiplusStartup", "Ptr*", &gToken, "Ptr", pInf, "Ptr", 0)

global Theme       := ReadSeelenThemeTokens()
global ToastGui    := CreateToastGui()
global IconCache   := Map()
global FlyoutGdip  := InitFlyoutGdip()
global LastFlyout  := { hBmp: 0, x: 0, y: 0, alpha: 0, fadeStep: 0 }

OnMessage(0x007E, OnDisplayChange)
OnExit(ExitCleanUp)

CreateToastGui() {
    return Gui("-DPIScale +AlwaysOnTop -Caption +ToolWindow +E0x80000 +E0x20")
}

OnDisplayChange(*) {
    global ToastGui, LastFlyout
    SetTimer(StepFadeOut, 0)
    SetTimer(StartFadeOut, 0)
    if (LastFlyout.hBmp) {
        DllCall("DeleteObject", "Ptr", LastFlyout.hBmp)
        LastFlyout.hBmp := 0
    }
    try ToastGui.Destroy()
    ToastGui := CreateToastGui()
}

; --- BUTTON MAPPINGS ---
#HotIf GetKeyState("NumLock", "T") && !IsScreenInverted()
Numpad3::AdjustSpotifyVolume(5)
Numpad1::AdjustSpotifyVolume(-5)
Numpad0::ToggleSpotifyMute()

; App Toggles
Numpad2::ToggleApp("Spotify.exe", "shell:AppsFolder\SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify", ICON_DIR . "\spotify.png")
Numpad4::ToggleApp("Discord.exe", "shell:AppsFolder\com.squirrel.Discord.Discord", "Discord", ICON_DIR . "\discord.png")
Numpad5::ToggleApp("Playnite.DesktopApp.exe", '"C:\Users\wonde\Saved Games\Playnite\Playnite\Playnite.DesktopApp.exe"', "Playnite", ICON_DIR . "\playnite.png")
Numpad6::ToggleChrome("shell:AppsFolder\Chrome", "Chrome", ICON_DIR . "\chrome.png")
Numpad7::ToggleExplorer("explorer.exe", "Explorer", ICON_DIR . "\explorer.png")
Numpad8::ToggleApp("Code.exe", "shell:AppsFolder\Microsoft.VisualStudioCode", "VS Code", ICON_DIR . "\vscode.png")
Numpad9::ToggleApp("MouseJiggler.exe", '"C:\Users\wonde\Saved Games\Misc\Mouse Jiggler\MouseJiggler.exe"', "MouseJiggler", ICON_DIR . "\mousejiggler.png")

#HotIf GetKeyState("NumLock", "T") && IsScreenInverted()
Numpad7::AdjustSpotifyVolume(5)
Numpad9::AdjustSpotifyVolume(-5)
Numpad0::ToggleSpotifyMute()

; App Toggles (180-degree rotated physical keypad positions)
Numpad8::ToggleApp("Spotify.exe", "shell:AppsFolder\SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify", ICON_DIR . "\spotify.png")
Numpad6::ToggleApp("Discord.exe", "shell:AppsFolder\com.squirrel.Discord.Discord", "Discord", ICON_DIR . "\discord.png")
Numpad5::ToggleApp("Playnite.DesktopApp.exe", '"C:\Users\wonde\Saved Games\Playnite\Playnite\Playnite.DesktopApp.exe"', "Playnite", ICON_DIR . "\playnite.png")
Numpad4::ToggleChrome("shell:AppsFolder\Chrome", "Chrome", ICON_DIR . "\chrome.png")
Numpad3::ToggleExplorer("explorer.exe", "Explorer", ICON_DIR . "\explorer.png")
Numpad2::ToggleApp("Code.exe", "shell:AppsFolder\Microsoft.VisualStudioCode", "VS Code", ICON_DIR . "\vscode.png")
Numpad1::ToggleApp("MouseJiggler.exe", '"C:\Users\wonde\Saved Games\Misc\Mouse Jiggler\MouseJiggler.exe"', "MouseJiggler", ICON_DIR . "\mousejiggler.png")
#HotIf

AppsKey::ToggleGeminiPwa()

IsScreenInverted() {
    static dm := Buffer(220, 0)
    NumPut("UShort", 220, dm, 68)
    if (DllCall("User32\EnumDisplaySettingsW", "Ptr", 0, "Int", -1, "Ptr", dm.Ptr))
        return (NumGet(dm, 84, "UInt") == 2) ; DMDO_180
    return false
}

; --- CHROME & GEMINI PWA HELPERS (STRICTLY ISOLATED) ---

IsMainChromeTitle(title) {
    return (title == "Google Chrome" || RegExMatch(title, " - Google Chrome$") != 0)
}

FindMainChromeWindow() {
    DetectHiddenWindows(false)
    for hwnd in WinGetList("ahk_exe chrome.exe ahk_class Chrome_WidgetWin_1") {
        if (IsMainChromeTitle(WinGetTitle(hwnd)))
            return hwnd
    }
    return 0
}

ToggleChrome(launchTarget, displayName := "Chrome", iconPath := "") {
    HandleAppToggle(FindMainChromeWindow, launchTarget, displayName, iconPath)
}

ToggleExplorer(launchTarget, displayName := "Explorer", iconPath := "") {
    HandleAppToggle(() => WinExist("ahk_class CabinetWClass"), launchTarget, displayName, iconPath)
}

ToggleGeminiPwa() {
    DetectHiddenWindows(false)
    for hwnd in WinGetList("ahk_exe chrome.exe ahk_class Chrome_WidgetWin_1") {
        title := WinGetTitle(hwnd)
        if (title != "" && InStr(title, "Gemini") && !IsMainChromeTitle(title)) {
            if (WinActive("ahk_id " . hwnd))
                WinMinimize(hwnd)
            else {
                if (WinGetMinMax("ahk_id " . hwnd) == -1)
                    WinRestore("ahk_id " . hwnd)
                WinActivate("ahk_id " . hwnd)
            }
            return
        }
    }
    Run(A_Desktop . "\Gemini.lnk")
}

ToggleApp(exeName, launchTarget, displayName := "", iconPath := "") {
    label := (displayName != "") ? displayName : exeName
    HandleAppToggle(() => WinExist("ahk_exe " . exeName), launchTarget, label, iconPath)
}

HandleAppToggle(findFn, launchTarget, displayName, iconPath) {
    DetectHiddenWindows(false)
    if (hwnd := findFn()) {
        if (WinActive("ahk_id " . hwnd)) {
            prevHwnd := FindNextVisibleWindow(hwnd)
            ShowLabelFlyout(displayName . " • Closed", iconPath, 0)
            PostMessage(0x0112, 0xF060, 0, hwnd)
            WaitForWindowState(() => !WinExist("ahk_id " . hwnd), 2000, 15000, () => (prevHwnd && WinExist("ahk_id " . prevHwnd) ? ActivateWindow(prevHwnd) : 0))
        } else {
            ActivateWindow(hwnd)
            ShowLabelFlyout(displayName . " • Focused", iconPath, 1000)
        }
    } else {
        ShowLabelFlyout(displayName . " • Opening...", iconPath, 0)
        if (IsInteger(launchTarget))
            SendInput("#" . launchTarget)
        else {
            try Run(launchTarget)
        }
        WaitForWindowState(() => (newHwnd := findFn()) ? (ActivateWindow(newHwnd), true) : false, 400)
    }
}

ActivateWindow(hwnd) {
    try {
        if (WinGetMinMax("ahk_id " . hwnd) == -1)
            WinRestore("ahk_id " . hwnd)
        WinActivate("ahk_id " . hwnd)
    }
}

FindNextVisibleWindow(excludeHwnd) {
    global ToastGui
    DetectHiddenWindows(false)
    for hwnd in WinGetList() {
        if (hwnd == excludeHwnd || hwnd == ToastGui.Hwnd)
            continue
        try {
            if (WinGetMinMax("ahk_id " . hwnd) == -1)
                continue
            if (WinGetExStyle("ahk_id " . hwnd) & 0x08000080) ; skip WS_EX_TOOLWINDOW and WS_EX_NOACTIVATE
                continue
            cls := WinGetClass("ahk_id " . hwnd)
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd")
                continue
            if (WinGetProcessName("ahk_id " . hwnd) == "seelen-ui.exe")
                continue
            if (WinGetTitle("ahk_id " . hwnd) == "")
                continue
            return hwnd
        }
    }
    return 0
}

WaitForWindowState(condFn, postDelayMs := 0, timeoutMs := 15000, onDoneFn := "") {
    static activeCheck := ""
    if (IsObject(activeCheck))
        SetTimer(activeCheck, 0)

    startTick := A_TickCount
    check() {
        DetectHiddenWindows(false)
        if (condFn() || (A_TickCount - startTick >= timeoutMs)) {
            SetTimer(check, 0)
            activeCheck := ""
            if (IsObject(onDoneFn))
                onDoneFn()
            if (postDelayMs > 0)
                SetTimer(StartFadeOut, -postDelayMs)
            else
                StartFadeOut()
        }
    }
    activeCheck := check
    SetTimer(check, 100)
}

; --- SEELEN UI THEME TOKEN RESOLVER ---

ReadSeelenThemeTokens() {
    isLight := false
    try isLight := (RegRead("HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme") == 1)

    ; Default Windows palette fallback (#CB4FBF light / #C239B3 base / #AE30A0 dark)
    accentBase  := 0xC239B3
    accentLight := 0xCB4FBF
    accentDark  := 0xAE30A0

    try {
        pal := RegRead("HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette")
        if (StrLen(pal) >= 40) {
            accentLight := Integer("0x" . SubStr(pal, 17, 6)) ; [2] AccentLight1
            accentBase  := Integer("0x" . SubStr(pal, 25, 6)) ; [3] Accent
            accentDark  := Integer("0x" . SubStr(pal, 33, 6)) ; [4] AccentDark1
        }
    }

    if (isLight) {
        bgColor     := 0xFFF9F9F9 ; --color-gray-50 light (oklch 98%)
        fgColor     := 0xFF121212 ; --color-gray-900 light (oklch 18%)
        uiColor     := 0xFF000000 | accentDark
    } else {
        bgColor     := 0xFF181818 ; --color-gray-50 dark (oklch 21%)
        fgColor     := 0xFFE4E4E4 ; --color-gray-900 dark (oklch 92%)
        uiColor     := 0xFF000000 | accentLight
    }

    ; --slu-std-ui-hover-overlay: 20% accent composited over bgColor
    bgR := (bgColor >> 16) & 0xFF, bgG := (bgColor >> 8) & 0xFF, bgB := bgColor & 0xFF
    acR := (accentBase >> 16) & 0xFF, acG := (accentBase >> 8) & 0xFF, acB := accentBase & 0xFF
    trkR := Round(bgR * 0.8 + acR * 0.2)
    trkG := Round(bgG * 0.8 + acG * 0.2)
    trkB := Round(bgB * 0.8 + acB * 0.2)
    trackColor := (0xFF << 24) | (trkR << 16) | (trkG << 8) | trkB

    return { bg: bgColor, fg: fgColor, ui: uiColor, track: trackColor }
}

; --- SEELEN UI FLYOUT RENDERING (UpdateLayeredWindow) ---

InitFlyoutGdip() {
    global Theme, DPR

    DllCall("gdiplus\GdipCreateBitmapFromScan0", "Int", WIN_W, "Int", WIN_H, "Int", 0, "UInt", 0x26200A, "Ptr", 0, "Ptr*", &pBitmap := 0)
    DllCall("gdiplus\GdipGetImageGraphicsContext", "Ptr", pBitmap, "Ptr*", &pGraphics := 0)
    DllCall("gdiplus\GdipSetSmoothingMode", "Ptr", pGraphics, "Int", 4)      ; AntiAlias
    DllCall("gdiplus\GdipSetInterpolationMode", "Ptr", pGraphics, "Int", 7) ; HighQualityBicubic
    DllCall("gdiplus\GdipSetPixelOffsetMode", "Ptr", pGraphics, "Int", 2)   ; Half
    DllCall("gdiplus\GdipSetTextRenderingHint", "Ptr", pGraphics, "Int", 4) ; AntiAliasGridFit
    DllCall("gdiplus\GdipSetCompositingQuality", "Ptr", pGraphics, "Int", 2) ; HighQuality

    DllCall("gdiplus\GdipCreateSolidFill", "UInt", Theme.bg, "Ptr*", &bgBrush := 0)
    DllCall("gdiplus\GdipCreateSolidFill", "UInt", Theme.fg, "Ptr*", &fgBrush := 0)
    DllCall("gdiplus\GdipCreateSolidFill", "UInt", Theme.ui, "Ptr*", &uiBrush := 0)
    DllCall("gdiplus\GdipCreateSolidFill", "UInt", Theme.track, "Ptr*", &trackBrush := 0)

    ; Fonts: system-ui -> Segoe UI (0.8rem regular for value labels, 1rem weight 600 for workspace/state labels)
    DllCall("gdiplus\GdipCreateFontFamilyFromName", "WStr", "Segoe UI", "Ptr", 0, "Ptr*", &famRegular := 0)
    DllCall("gdiplus\GdipCreateFontFamilyFromName", "WStr", "Segoe UI Semibold", "Ptr", 0, "Ptr*", &famSemi := 0)
    if (!famSemi)
        famSemi := famRegular

    DllCall("gdiplus\GdipCreateFont", "Ptr", famRegular, "Float", 12.8 * DPR, "Int", 0, "Int", 2, "Ptr*", &fontLabel := 0)
    DllCall("gdiplus\GdipCreateFont", "Ptr", famSemi, "Float", 16.0 * DPR, "Int", (famSemi == famRegular ? 1 : 0), "Int", 2, "Ptr*", &fontTitle := 0)

    ; String formats
    DllCall("gdiplus\GdipCreateStringFormat", "Int", 0x1000, "UShort", 0, "Ptr*", &fmtRight := 0) ; NoWrap
    DllCall("gdiplus\GdipSetStringFormatAlign", "Ptr", fmtRight, "Int", 2)     ; Far (Right)
    DllCall("gdiplus\GdipSetStringFormatLineAlign", "Ptr", fmtRight, "Int", 1) ; Center

    DllCall("gdiplus\GdipCreateStringFormat", "Int", 0x1000, "UShort", 0, "Ptr*", &fmtLeft := 0) ; NoWrap
    DllCall("gdiplus\GdipSetStringFormatAlign", "Ptr", fmtLeft, "Int", 0)      ; Near (Left)
    DllCall("gdiplus\GdipSetStringFormatLineAlign", "Ptr", fmtLeft, "Int", 1)  ; Center
    DllCall("gdiplus\GdipSetStringFormatTrimming", "Ptr", fmtLeft, "Int", 3)   ; EllipsisCharacter

    ; ColorMatrix to tint white vector PNGs to exact --slu-std-fg-color
    fgR := ((Theme.fg >> 16) & 0xFF) / 255.0
    fgG := ((Theme.fg >> 8) & 0xFF) / 255.0
    fgB := (Theme.fg & 0xFF) / 255.0
    cm := Buffer(100, 0)
    NumPut("Float", fgR, cm, 0)
    NumPut("Float", fgG, cm, 24)
    NumPut("Float", fgB, cm, 48)
    NumPut("Float", 1.0, cm, 72)
    NumPut("Float", 1.0, cm, 96)
    DllCall("gdiplus\GdipCreateImageAttributes", "Ptr*", &fgAttr := 0)
    DllCall("gdiplus\GdipSetImageAttributesColorMatrix", "Ptr", fgAttr, "Int", 1, "Int", 1, "Ptr", cm.Ptr, "Ptr", 0, "Int", 0)

    return {
        bitmap: pBitmap, graphics: pGraphics,
        bgBrush: bgBrush, fgBrush: fgBrush, uiBrush: uiBrush, trackBrush: trackBrush,
        famRegular: famRegular, famSemi: famSemi, fontLabel: fontLabel, fontTitle: fontTitle,
        fmtRight: fmtRight, fmtLeft: fmtLeft, fgAttr: fgAttr
    }
}

CreateRoundedRectPath(x, y, w, h, r) {
    r := Min(r, w / 2.0, h / 2.0)
    d := r * 2.0
    DllCall("gdiplus\GdipCreatePath", "Int", 0, "Ptr*", &pPath := 0)
    if (d <= 0) {
        DllCall("gdiplus\GdipAddPathRectangle", "Ptr", pPath, "Float", x, "Float", y, "Float", w, "Float", h)
    } else {
        DllCall("gdiplus\GdipAddPathArc", "Ptr", pPath, "Float", x, "Float", y, "Float", d, "Float", d, "Float", 180.0, "Float", 90.0)
        DllCall("gdiplus\GdipAddPathArc", "Ptr", pPath, "Float", x + w - d, "Float", y, "Float", d, "Float", d, "Float", 270.0, "Float", 90.0)
        DllCall("gdiplus\GdipAddPathArc", "Ptr", pPath, "Float", x + w - d, "Float", y + h - d, "Float", d, "Float", d, "Float", 0.0, "Float", 90.0)
        DllCall("gdiplus\GdipAddPathArc", "Ptr", pPath, "Float", x, "Float", y + h - d, "Float", d, "Float", d, "Float", 90.0, "Float", 90.0)
        DllCall("gdiplus\GdipClosePathFigure", "Ptr", pPath)
    }
    return pPath
}

DrawFlyoutSurface() {
    global FlyoutGdip, DPR
    g := FlyoutGdip.graphics
    DllCall("gdiplus\GdipGraphicsClear", "Ptr", g, "UInt", 0x00000000)

    ; Opaque .flyout card
    baseR := SLU_RADIUS_CARD * DPR
    cardPath := CreateRoundedRectPath(SHADOW_MARGIN, SHADOW_MARGIN, CARD_W, CARD_H, baseR)
    DllCall("gdiplus\GdipFillPath", "Ptr", g, "Ptr", FlyoutGdip.bgBrush, "Ptr", cardPath)
    DllCall("gdiplus\GdipDeletePath", "Ptr", cardPath)
}

GetCachedIcon(imgPath) {
    global IconCache
    if (IconCache.Has(imgPath))
        return IconCache[imgPath]

    pBitmap := 0
    if (imgPath != "" && FileExist(imgPath))
        DllCall("gdiplus\GdipCreateBitmapFromFile", "WStr", imgPath, "Ptr*", &pBitmap)

    if (!pBitmap) {
        IconCache[imgPath] := ""
        return ""
    }

    w := 0, h := 0
    DllCall("gdiplus\GdipGetImageWidth", "Ptr", pBitmap, "UInt*", &w)
    DllCall("gdiplus\GdipGetImageHeight", "Ptr", pBitmap, "UInt*", &h)
    entry := { bitmap: pBitmap, w: w ? w : 64, h: h ? h : 64 }
    IconCache[imgPath] := entry
    return entry
}

DrawTintedIcon(imgPath, x, y, size) {
    global FlyoutGdip
    if (!IsObject(ico := GetCachedIcon(imgPath)))
        return false
    DllCall("gdiplus\GdipDrawImageRectRectI", "Ptr", FlyoutGdip.graphics, "Ptr", ico.bitmap
        , "Int", Round(x), "Int", Round(y), "Int", Round(size), "Int", Round(size)
        , "Int", 0, "Int", 0, "Int", ico.w, "Int", ico.h
        , "UInt", 2, "Ptr", 0, "Ptr", 0, "Ptr", 0)
    return true
}

ShowVolumeFlyout(percent, isMuted := false) {
    global FlyoutGdip, DPR

    ; Matches MediaDevices.svelte + flyouts.css + inputs.scss
    if (isMuted)
        iconName := "vol-mute.png"
    else if (percent >= 66)
        iconName := "vol-high.png"
    else if (percent >= 33)
        iconName := "vol-med.png"
    else if (percent > 0)
        iconName := "vol-low.png"
    else
        iconName := "vol-off.png"

    DrawFlyoutSurface()

    pad      := SLU_PADDING * DPR
    gap      := SLU_GAP * DPR
    icoSize  := SLU_ICON_SIZE * DPR
    labelW   := SLU_VALUE_LABEL_W * DPR
    contentX := SHADOW_MARGIN + pad
    contentY := SHADOW_MARGIN + pad
    contentW := SLU_CONTENT_W * DPR
    contentH := SLU_CONTENT_H * DPR

    ; 1. Icon (1em = 16px vertically centered)
    DrawTintedIcon(ICON_DIR . "\" . iconName, contentX, contentY + (contentH - icoSize) / 2.0, icoSize)

    ; 2. Flat range slider bar (height: 1.5rem, radius: --radius-s 6px)
    sliderX := contentX + icoSize + gap
    sliderW := contentW - icoSize - gap - gap - labelW
    sliderR := SLU_RADIUS_SLIDER * DPR
    sliderPath := CreateRoundedRectPath(sliderX, contentY, sliderW, contentH, sliderR)
    DllCall("gdiplus\GdipFillPath", "Ptr", FlyoutGdip.graphics, "Ptr", FlyoutGdip.trackBrush, "Ptr", sliderPath)

    fillW := sliderW * (Max(0, Min(100, percent)) / 100.0)
    if (fillW > 0) {
        DllCall("gdiplus\GdipSetClipPath", "Ptr", FlyoutGdip.graphics, "Ptr", sliderPath, "Int", 0)
        DllCall("gdiplus\GdipFillRectangle", "Ptr", FlyoutGdip.graphics, "Ptr", FlyoutGdip.uiBrush
            , "Float", sliderX, "Float", contentY, "Float", fillW, "Float", contentH)
        DllCall("gdiplus\GdipResetClip", "Ptr", FlyoutGdip.graphics)
    }
    DllCall("gdiplus\GdipDeletePath", "Ptr", sliderPath)

    ; 3. Right-aligned percentage label (0.8rem, width 2.5em)
    rc := Buffer(16, 0)
    NumPut("Float", sliderX + sliderW + gap, rc, 0)
    NumPut("Float", contentY, rc, 4)
    NumPut("Float", labelW, rc, 8)
    NumPut("Float", contentH, rc, 12)
    DllCall("gdiplus\GdipDrawString", "Ptr", FlyoutGdip.graphics, "WStr", Round(percent) . "%", "Int", -1
        , "Ptr", FlyoutGdip.fontLabel, "Ptr", rc.Ptr, "Ptr", FlyoutGdip.fmtRight, "Ptr", FlyoutGdip.fgBrush)

    PresentFlyout()
}

ShowLabelFlyout(textStr, iconPath := "", durationMs := FLYOUT_DURATION_MS) {
    global FlyoutGdip, DPR

    ; Left-aligned layout matching Seelen UI flyout row (1.5rem icon left + gap + left-aligned label)
    DrawFlyoutSurface()

    pad      := SLU_PADDING * DPR
    gap      := SLU_GAP * DPR
    icoSize  := SLU_CONTENT_H * DPR ; 1.5rem (24 CSS px, matching .player-thumbnail-container)
    contentX := SHADOW_MARGIN + pad
    contentY := SHADOW_MARGIN + pad
    contentW := SLU_CONTENT_W * DPR
    contentH := SLU_CONTENT_H * DPR

    hasIcon := (iconPath != "" && IsObject(GetCachedIcon(iconPath)))
    if (hasIcon) {
        DrawTintedIcon(iconPath, contentX, contentY + (contentH - icoSize) / 2.0, icoSize)
        textX := contentX + icoSize + gap
        textW := contentW - icoSize - gap
    } else {
        textX := contentX
        textW := contentW
    }

    rc := Buffer(16, 0)
    NumPut("Float", textX, rc, 0)
    NumPut("Float", contentY, rc, 4)
    NumPut("Float", textW, rc, 8)
    NumPut("Float", contentH, rc, 12)
    DllCall("gdiplus\GdipDrawString", "Ptr", FlyoutGdip.graphics, "WStr", textStr, "Int", -1
        , "Ptr", FlyoutGdip.fontTitle, "Ptr", rc.Ptr, "Ptr", FlyoutGdip.fmtLeft, "Ptr", FlyoutGdip.fgBrush)

    PresentFlyout(durationMs)
}

PresentFlyout(durationMs := FLYOUT_DURATION_MS) {
    global ToastGui, FlyoutGdip, LastFlyout, DPR

    ; Cancel any active fade-out
    SetTimer(StepFadeOut, 0)
    SetTimer(StartFadeOut, 0)

    if (LastFlyout.hBmp) {
        DllCall("DeleteObject", "Ptr", LastFlyout.hBmp)
        LastFlyout.hBmp := 0
    }

    DllCall("gdiplus\GdipCreateHBITMAPFromBitmap", "Ptr", FlyoutGdip.bitmap, "Ptr*", &hBmp := 0, "UInt", 0)
    LastFlyout.hBmp  := hBmp
    MonitorGet(MonitorGetPrimary(), &mL, &mT, &mR, &mB)
    LastFlyout.x     := Round(mL + (mR - mL - WIN_W) / 2.0)
    LastFlyout.y     := Round(mT + FLYOUT_SIDE_MARGIN * DPR)
    LastFlyout.alpha := 255

    if (!DllCall("IsWindowVisible", "Ptr", ToastGui.Hwnd))
        ToastGui.Show("x" . LastFlyout.x . " y" . LastFlyout.y . " w" . WIN_W . " h" . WIN_H . " NoActivate")
    ApplyLayeredFrame(255)
    DllCall("User32\SetWindowPos", "Ptr", ToastGui.Hwnd, "Ptr", -1, "Int", 0, "Int", 0, "Int", 0, "Int", 0, "UInt", 0x0013) ; HWND_TOPMOST
    if (durationMs > 0)
        SetTimer(StartFadeOut, -durationMs)
}

ApplyLayeredFrame(alpha) {
    global ToastGui, LastFlyout
    if (!LastFlyout.hBmp)
        return

    hdcScreen := DllCall("GetDC", "Ptr", 0, "Ptr")
    hdcMem    := DllCall("CreateCompatibleDC", "Ptr", hdcScreen, "Ptr")
    hOldBmp   := DllCall("SelectObject", "Ptr", hdcMem, "Ptr", LastFlyout.hBmp, "Ptr")

    ptDst := Buffer(8, 0), NumPut("Int", LastFlyout.x, ptDst, 0), NumPut("Int", LastFlyout.y, ptDst, 4)
    ptSrc := Buffer(8, 0)
    sz    := Buffer(8, 0), NumPut("Int", WIN_W, sz, 0), NumPut("Int", WIN_H, sz, 4)
    blend := Buffer(4, 0)
    NumPut("UChar", 0, blend, 0), NumPut("UChar", 0, blend, 1)
    NumPut("UChar", alpha, blend, 2), NumPut("UChar", 1, blend, 3)

    DllCall("User32\UpdateLayeredWindow", "Ptr", ToastGui.Hwnd, "Ptr", hdcScreen, "Ptr", ptDst.Ptr, "Ptr", sz.Ptr
        , "Ptr", hdcMem, "Ptr", ptSrc.Ptr, "UInt", 0, "Ptr", blend.Ptr, "UInt", 2)

    DllCall("SelectObject", "Ptr", hdcMem, "Ptr", hOldBmp, "Ptr")
    DllCall("DeleteDC", "Ptr", hdcMem)
    DllCall("ReleaseDC", "Ptr", 0, "Ptr", hdcScreen)
}

StartFadeOut() {
    global LastFlyout
    LastFlyout.fadeStep := 0
    SetTimer(StepFadeOut, 15)
}

StepFadeOut() {
    global ToastGui, LastFlyout
    steps := 10 ; 10 * 15ms = 150ms matching Seelen UI transition: opacity 150ms ease-out
    LastFlyout.fadeStep += 1
    t := LastFlyout.fadeStep / steps
    if (t >= 1.0) {
        SetTimer(StepFadeOut, 0)
        ToastGui.Hide()
        if (LastFlyout.hBmp) {
            DllCall("DeleteObject", "Ptr", LastFlyout.hBmp)
            LastFlyout.hBmp := 0
        }
        return
    }
    ; ease-out quadratic (matches transition: opacity 150ms ease-out)
    alpha := Round(255 * (1.0 - t) * (1.0 - t))
    ApplyLayeredFrame(Max(0, alpha))
}

; --- SPOTIFY VOLUME CONTROL ---

AdjustSpotifyVolume(delta) {
    global CurrentVol
    if (!EnsureSpotifyVolumeLoaded())
        return

    CurrentVol := Max(0, Min(100, CurrentVol + delta))
    ShowVolumeFlyout(CurrentVol, CurrentVol == 0)
    QueueSpotifyVolumeSync()
}

ToggleSpotifyMute() {
    global CurrentVol
    static LastVol := 50
    if (!EnsureSpotifyVolumeLoaded())
        return

    if (CurrentVol > 0) {
        LastVol := CurrentVol
        CurrentVol := 0
        ShowVolumeFlyout(0, true)
    } else {
        CurrentVol := (LastVol > 0 ? LastVol : 50)
        ShowVolumeFlyout(CurrentVol, false)
    }
    QueueSpotifyVolumeSync()
}

EnsureSpotifyVolumeLoaded() {
    global AccessToken, CurrentVol
    if (AccessToken == "" && !RefreshAccessToken())
        return false
    if (CurrentVol == -1 && !FetchCurrentVolume())
        CurrentVol := 50
    return true
}

QueueSpotifyVolumeSync() {
    SetTimer(FlushSpotifyVolume, -50)
}

FlushSpotifyVolume() {
    global CurrentVol
    url := "https://api.spotify.com/v1/me/player/volume?volume_percent=" . CurrentVol
    if (SpotifyRequest("PUT", url) == 401 && RefreshAccessToken())
        SpotifyRequest("PUT", url)
}

FetchCurrentVolume() {
    global CurrentVol
    status := SpotifyRequest("GET", "https://api.spotify.com/v1/me/player", &response)
    if (status == 401 && RefreshAccessToken())
        status := SpotifyRequest("GET", "https://api.spotify.com/v1/me/player", &response)

    if (status == 200 && RegExMatch(response, '"volume_percent"\s*:\s*(\d+)', &m)) {
        CurrentVol := Integer(m[1])
        return true
    }
    return false
}

; --- API & AUTHENTICATION HELPERS ---

SpotifyRequest(method, url, &outText := "") {
    global AccessToken
    try {
        http := ComObject("WinHttp.WinHttpRequest.5.1")
        http.Open(method, url, false)
        http.SetRequestHeader("Authorization", "Bearer " . AccessToken)
        if (method == "PUT")
            http.SetRequestHeader("Content-Length", "0")
        http.Send()
        outText := ""
        if (method == "GET") {
            try outText := http.ResponseText
        }
        return http.Status
    } catch {
        outText := ""
        return 0
    }
}

RefreshAccessToken() {
    global AccessToken
    try {
        http := ComObject("WinHttp.WinHttpRequest.5.1")
        http.Open("POST", "https://accounts.spotify.com/api/token", false)
        http.SetRequestHeader("Content-Type", "application/x-www-form-urlencoded")
        http.SetRequestHeader("Authorization", "Basic " . Base64Encode(ClientID . ":" . ClientSecret))
        http.Send("grant_type=refresh_token&refresh_token=" . RefreshToken)

        if (http.Status == 200 && RegExMatch(http.ResponseText, '"access_token"\s*:\s*"([^"]+)"', &m)) {
            AccessToken := m[1]
            return true
        }
    }
    return false
}

Base64Encode(str) {
    buf := Buffer(StrPut(str, "UTF-8") - 1)
    StrPut(str, buf, "UTF-8")

    len := 0
    DllCall("crypt32\CryptBinaryToStringW", "Ptr", buf, "UInt", buf.Size, "UInt", 0x40000001, "Ptr", 0, "UInt*", &len)

    out := Buffer(len * 2, 0)
    DllCall("crypt32\CryptBinaryToStringW", "Ptr", buf, "UInt", buf.Size, "UInt", 0x40000001, "Ptr", out, "UInt*", &len)

    return StrGet(out, "UTF-16")
}

ExitCleanUp(*) {
    global gToken, hGdiplus, FlyoutGdip, IconCache, LastFlyout

    SetTimer(StepFadeOut, 0)
    SetTimer(StartFadeOut, 0)

    if (LastFlyout.hBmp) {
        DllCall("DeleteObject", "Ptr", LastFlyout.hBmp)
        LastFlyout.hBmp := 0
    }

    for _, entry in IconCache {
        if (IsObject(entry) && entry.bitmap)
            DllCall("gdiplus\GdipDisposeImage", "Ptr", entry.bitmap)
    }
    IconCache.Clear()

    if (IsObject(FlyoutGdip)) {
        if (FlyoutGdip.fgAttr)
            DllCall("gdiplus\GdipDisposeImageAttributes", "Ptr", FlyoutGdip.fgAttr)
        if (FlyoutGdip.fmtRight)
            DllCall("gdiplus\GdipDeleteStringFormat", "Ptr", FlyoutGdip.fmtRight)
        if (FlyoutGdip.fmtLeft)
            DllCall("gdiplus\GdipDeleteStringFormat", "Ptr", FlyoutGdip.fmtLeft)
        if (FlyoutGdip.fontLabel)
            DllCall("gdiplus\GdipDeleteFont", "Ptr", FlyoutGdip.fontLabel)
        if (FlyoutGdip.fontTitle)
            DllCall("gdiplus\GdipDeleteFont", "Ptr", FlyoutGdip.fontTitle)
        if (FlyoutGdip.famSemi && FlyoutGdip.famSemi != FlyoutGdip.famRegular)
            DllCall("gdiplus\GdipDeleteFontFamily", "Ptr", FlyoutGdip.famSemi)
        if (FlyoutGdip.famRegular)
            DllCall("gdiplus\GdipDeleteFontFamily", "Ptr", FlyoutGdip.famRegular)
        if (FlyoutGdip.bgBrush)
            DllCall("gdiplus\GdipDeleteBrush", "Ptr", FlyoutGdip.bgBrush)
        if (FlyoutGdip.fgBrush)
            DllCall("gdiplus\GdipDeleteBrush", "Ptr", FlyoutGdip.fgBrush)
        if (FlyoutGdip.uiBrush)
            DllCall("gdiplus\GdipDeleteBrush", "Ptr", FlyoutGdip.uiBrush)
        if (FlyoutGdip.trackBrush)
            DllCall("gdiplus\GdipDeleteBrush", "Ptr", FlyoutGdip.trackBrush)
        if (FlyoutGdip.graphics)
            DllCall("gdiplus\GdipDeleteGraphics", "Ptr", FlyoutGdip.graphics)
        if (FlyoutGdip.bitmap)
            DllCall("gdiplus\GdipDisposeImage", "Ptr", FlyoutGdip.bitmap)
        FlyoutGdip := ""
    }

    if (gToken) {
        DllCall("gdiplus\GdiplusShutdown", "Ptr", gToken)
        gToken := 0
    }
    if (hGdiplus) {
        DllCall("FreeLibrary", "Ptr", hGdiplus)
        hGdiplus := 0
    }
}
