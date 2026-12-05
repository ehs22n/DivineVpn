$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$Out = Join-Path $Root "dist\linux"

Write-Host "Cross-publishing cipherVPN for Linux (linux-x64)..."
dotnet publish (Join-Path $Root "desktop\CipherVPN.Desktop\CipherVPN.Desktop.csproj") `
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

$DesktopEntry = @"
[Desktop Entry]
Name=cipherVPN
Comment=Universal Cross-Platform VPN Client (VLESS, Reality, VMess, Trojan, Hysteria2, WireGuard)
Exec=/opt/ciphervpn/cipherVPN
Terminal=false
Type=Application
Categories=Network;Security;
"@
[System.IO.File]::WriteAllText((Join-Path $Out "cipherVPN.desktop"), $DesktopEntry, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "Linux build ready at: $Out"
