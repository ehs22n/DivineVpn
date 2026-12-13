$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$Out = Join-Path $Root "dist\linux"

Write-Host "Cross-publishing DivineVpn for Linux (linux-x64)..."
dotnet publish (Join-Path $Root "desktop\DivineVpn.Desktop\DivineVpn.Desktop.csproj") `
    -c Release -r linux-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $Out
if ($LASTEXITCODE -ne 0) { throw "Linux publish failed with exit code $LASTEXITCODE" }

$CoreSrc = Join-Path $Root "core-bin\linux-x64\sing-box"
if (Test-Path $CoreSrc) {
    $CoreDst = Join-Path $Out "core"
    New-Item -ItemType Directory -Force -Path $CoreDst | Out-Null
    Copy-Item $CoreSrc (Join-Path $CoreDst "sing-box") -Force
}

$XraySrc = Join-Path $Root "core-bin\linux-x64\xray"
if (Test-Path $XraySrc) {
    $CoreDst = Join-Path $Out "core"
    New-Item -ItemType Directory -Force -Path $CoreDst | Out-Null
    Copy-Item $XraySrc (Join-Path $CoreDst "xray") -Force
}

$IconSrc = Join-Path $Root "desktop\DivineVpn.Desktop\Assets\divine-logo.png"
if (Test-Path $IconSrc) {
    Copy-Item $IconSrc (Join-Path $Out "divine-logo.png") -Force
}

$DesktopEntry = @"
[Desktop Entry]
Name=DivineVpn
Comment=Universal Cross-Platform VPN Client (VLESS, Reality, VMess, Trojan, Hysteria2, WireGuard)
Exec=/opt/DivineVpn/DivineVpn
Icon=/opt/DivineVpn/divine-logo.png
Terminal=false
Type=Application
Categories=Network;Security;
"@
[System.IO.File]::WriteAllText((Join-Path $Out "DivineVpn.desktop"), $DesktopEntry, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "Linux build ready at: $Out"
