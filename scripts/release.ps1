<#
.SYNOPSIS
    Automatic version incrementer, installer builder, and GitHub Release publisher for Wonder Widgets.
.EXAMPLE
    .\scripts\release.ps1 -Bump patch -Publish
    .\scripts\release.ps1 -Bump minor -Notes "Added Discord RPC and Game Mode" -Publish
    .\scripts\release.ps1 -Bump none
#>
param(
    [ValidateSet("patch", "minor", "major", "none")]
    [string]$Bump = "patch",
    [string]$Notes = "",
    [switch]$Publish
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
Set-Location $Root

# 1. Read & increment version.json
$verFile = Join-Path $Root "version.json"
$verObj = Get-Content $verFile -Raw | ConvertFrom-Json
$parts = $verObj.version.Split(".")
[int]$maj = $parts[0]; [int]$min = $parts[1]; [int]$pat = $parts[2]

switch ($Bump) {
    "major" { $maj++; $min = 0; $pat = 0 }
    "minor" { $min++; $pat = 0 }
    "patch" { $pat++ }
    "none"  { }
}

$newVersion = "$maj.$min.$pat"
Write-Host "==> Target Version: v$newVersion (bump: $Bump)" -ForegroundColor Green

@{ version = $newVersion } | ConvertTo-Json | Set-Content $verFile -Encoding UTF8

# Update Directory.Build.props
$propsPath = Join-Path $Root "Directory.Build.props"
@"
<Project>
  <PropertyGroup>
    <Version>$newVersion</Version>
    <AssemblyVersion>$newVersion.0</AssemblyVersion>
    <FileVersion>$newVersion.0</FileVersion>
    <Company>Wonder-Warrior</Company>
    <Product>Wonder Widgets</Product>
  </PropertyGroup>
</Project>
"@ | Set-Content $propsPath -Encoding UTF8

# Stop running WonderWidgets if open so bin files aren't locked
Get-Process -Name "WonderWidgets" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

# 2. Build Host (also builds SDK)
Write-Host "==> Building WonderWidgets.Host (Release)..." -ForegroundColor Cyan
dotnet build "WonderWidgets.Host\WonderWidgets.Host.csproj" -c Release
if ($LASTEXITCODE -ne 0) { throw "Host build failed" }

$hostBin = Join-Path $Root "WonderWidgets.Host\bin\Release\net11.0-windows"
$addonsDir = Join-Path $hostBin "Addons"
New-Item -ItemType Directory -Force -Path $addonsDir | Out-Null

# 3. Build & pack all 9 addons
$addons = @(
    @{ Proj = "Addons\WonderClock\WonderClock.csproj";           Dll = "WonderClock.dll";      Wwa = "Clock.wwa";        Id = "wonder-clock";      Name = "Clock";             Desc = "Customizable desktop clock with curated presets and Google Fonts." },
    @{ Proj = "Addons\WonderSpotify\WonderSpotify.csproj";       Dll = "WonderSpotify.dll";    Wwa = "Music.wwa";        Id = "wonder-spotify";    Name = "Music & Equalizer"; Desc = "Desktop music player & real-time audio spectrum equalizer with beat effects." },
    @{ Proj = "Addons\WonderLyrics\WonderLyrics.csproj";         Dll = "WonderLyrics.dll";     Wwa = "Lyrics.wwa";       Id = "wonder-lyrics";     Name = "Lyrics";            Desc = "Live synced lyrics with Floating Lyrics, AI word focus, and per-song offsets." },
    @{ Proj = "Addons\WonderStreamDeck\WonderStreamDeck.csproj"; Dll = "WonderStreamDeck.dll"; Wwa = "StreamDeck.wwa";   Id = "wonder-streamdeck"; Name = "Stream Deck";       Desc = "Custom keyboard & mouse macro deck with smart app toggling and notifications." },
    @{ Proj = "Addons\WonderGameMode\WonderGameMode.csproj";     Dll = "WonderGameMode.dll";   Wwa = "GameMode.wwa";     Id = "wonder-gamemode";   Name = "Game Mode";         Desc = "Universal Game Mode that pauses selected widgets while gaming." },
    @{ Proj = "Addons\WonderDiscordRpc\WonderDiscordRpc.csproj"; Dll = "WonderDiscordRpc.dll"; Wwa = "DiscordRPC.wwa";   Id = "wonder-discordrpc"; Name = "Discord RPC";       Desc = "Customizable Discord Rich Presence status changer with live preview." },
    @{ Proj = "Addons\WonderWallpaper\WonderWallpaper.csproj";   Dll = "WonderWallpaper.dll";  Wwa = "Wallpaper.wwa";    Id = "wonder-wallpaper";  Name = "Live Wallpaper";    Desc = "Lightweight hardware-accelerated video desktop wallpaper that pauses when covered." },
    @{ Proj = "Addons\WonderDock\WonderDock.csproj";             Dll = "WonderDock.dll";       Wwa = "Dock.wwa";         Id = "wonder-dock";       Name = "Dock";              Desc = "Floating glass dock with macOS wave magnification, custom Start menu, and auto-hide." },
    @{ Proj = "Addons\WonderToolbar\WonderToolbar.csproj";       Dll = "WonderToolbar.dll";    Wwa = "FancyToolbar.wwa"; Id = "wonder-toolbar";    Name = "Fancy Toolbar";     Desc = "Modular 3-zone status bar with custom telemetry & calendar flyouts, audio controls, and power menu." }
)

# Remove legacy standalone Equalizer.wwa if present
$legacyEq = Join-Path $addonsDir "Equalizer.wwa"
if (Test-Path $legacyEq) { Remove-Item $legacyEq -Force }

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

foreach ($a in $addons) {
    Write-Host "==> Building $($a.Name)..." -ForegroundColor Cyan
    dotnet build $a.Proj -c Release
    if ($LASTEXITCODE -ne 0) { throw "Build failed for $($a.Proj)" }

    $dllPath = Join-Path $addonsDir $a.Dll
    $wwaPath = Join-Path $addonsDir $a.Wwa
    if (Test-Path $wwaPath) { Remove-Item $wwaPath -Force }

    $manifest = @{
        id            = $a.Id
        name          = $a.Name
        version       = $newVersion
        entryAssembly = $a.Dll
        description   = $a.Desc
    } | ConvertTo-Json

    $zip = [System.IO.Compression.ZipFile]::Open($wwaPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $mEntry = $zip.CreateEntry("manifest.json")
        $sw = New-Object System.IO.StreamWriter($mEntry.Open())
        $sw.Write($manifest)
        $sw.Dispose()
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $dllPath, $a.Dll) | Out-Null
    }
    finally {
        $zip.Dispose()
    }
}

# Clean loose non-.wwa files from Addons\
Get-ChildItem $addonsDir -File | Where-Object { $_.Extension -ne ".wwa" } | Remove-Item -Force

# 4. Stage clean release payload (excluding Config\ and *.pdb)
$distDir = Join-Path $Root "dist"
$stageDir = Join-Path $distDir "stage"
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $stageDir "Addons") | Out-Null

Get-ChildItem $hostBin -File | Where-Object { $_.Extension -ne ".pdb" } | Copy-Item -Destination $stageDir -Force
Get-ChildItem $addonsDir -Filter "*.wwa" | Copy-Item -Destination (Join-Path $stageDir "Addons") -Force

$portableZip = Join-Path $distDir "WonderWidgets-Portable-$newVersion.zip"
if (Test-Path $portableZip) { Remove-Item $portableZip -Force }
[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $portableZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# 5. Embed payload.zip into WonderWidgets.Installer and publish single-file Setup EXE
$payloadZip = Join-Path $Root "WonderWidgets.Installer\payload.zip"
Copy-Item $portableZip $payloadZip -Force

$instOut = Join-Path $distDir "installer-pub"
if (Test-Path $instOut) { Remove-Item $instOut -Recurse -Force }

Write-Host "==> Publishing WonderWidgets-Setup-$newVersion.exe..." -ForegroundColor Cyan
dotnet publish "WonderWidgets.Installer\WonderWidgets.Installer.csproj" -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o $instOut
if ($LASTEXITCODE -ne 0) { throw "Installer publish failed" }

$setupExe = Join-Path $distDir "WonderWidgets-Setup-$newVersion.exe"
Copy-Item (Join-Path $instOut "WonderWidgets-Setup.exe") $setupExe -Force

# Clean temporary staging files
Remove-Item $payloadZip -Force -ErrorAction SilentlyContinue
Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $instOut -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "==> Built artifacts:" -ForegroundColor Green
Write-Host "    Installer : $setupExe"
Write-Host "    Portable  : $portableZip"

# 6. Optional Git commit, tag, push & GitHub Release
if ($Publish) {
    Write-Host "==> Committing & publishing GitHub Release v$newVersion..." -ForegroundColor Green
    git add version.json Directory.Build.props
    $hasDiff = git diff --cached --name-only
    if ($hasDiff) {
        git commit -m "Release v$newVersion"
    }
    git tag -f "v$newVersion"
    git push origin main
    git push origin "v$newVersion" --force

    $relNotes = if ([string]::IsNullOrWhiteSpace($Notes)) {
        "Wonder Widgets v$newVersion - includes Windows Installer (.exe) and Portable (.zip) bundles with all 9 addons."
    } else { $Notes }

    gh release create "v$newVersion" $setupExe $portableZip --title "Wonder Widgets v$newVersion" --notes $relNotes
    if ($LASTEXITCODE -ne 0) { throw "gh release create failed" }
    Write-Host "==> Published v$newVersion to GitHub Releases!" -ForegroundColor Green
}
