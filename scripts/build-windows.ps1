$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$Out = Join-Path $Root "dist\windows"

Write-Host "Publishing DivineVpn for Windows (win-x64)..."
dotnet publish (Join-Path $Root "desktop\DivineVpn.Desktop\DivineVpn.Desktop.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $Out
if ($LASTEXITCODE -ne 0) { throw "Windows publish failed with exit code $LASTEXITCODE" }

$CoreSrc = Join-Path $Root "core-bin\win-x64\sing-box.exe"
if (Test-Path $CoreSrc) {
    $CoreDst = Join-Path $Out "core"
    New-Item -ItemType Directory -Force -Path $CoreDst | Out-Null
    Copy-Item $CoreSrc (Join-Path $CoreDst "sing-box.exe") -Force
}

Write-Host "Windows build ready at: $Out"
