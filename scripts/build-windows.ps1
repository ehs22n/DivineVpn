$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$Out = Join-Path $Root "dist\windows"

Write-Host "Publishing DivineVpn for Windows (win-x64, embedded sing-box)..."
dotnet publish (Join-Path $Root "desktop\DivineVpn.Desktop\DivineVpn.Desktop.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $Out
if ($LASTEXITCODE -ne 0) { throw "Windows publish failed with exit code $LASTEXITCODE" }

# sing-box is embedded inside DivineVpn.exe; remove any legacy loose core folder.
$LegacyCoreDir = Join-Path $Out "core"
if (Test-Path $LegacyCoreDir) {
    Remove-Item $LegacyCoreDir -Recurse -Force -ErrorAction SilentlyContinue
}

$PortableZip = Join-Path $Root "dist\DivineVpn-win-x64.zip"
if (Test-Path $PortableZip) { Remove-Item $PortableZip -Force }
Compress-Archive -Path (Join-Path $Out "*") -DestinationPath $PortableZip -Force
Write-Host "Windows portable zip ready at: $PortableZip"

$Iscc = $null
$isccCmd = Get-Command iscc -ErrorAction SilentlyContinue
if ($isccCmd) {
    $Iscc = $isccCmd.Source
}
if (-not $Iscc) {
    $DefaultIscc = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
    if (Test-Path $DefaultIscc) { $Iscc = $DefaultIscc }
}

if ($Iscc) {
    $IssPath = Join-Path $Root "installer\DivineVpn.iss"
    Write-Host "Building Windows Installer with Inno Setup..."
    & $Iscc $IssPath
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed with exit code $LASTEXITCODE" }
    Write-Host "Windows installer ready at: $(Join-Path $Root 'dist\DivineVpn-Setup-win-x64.exe')"
} else {
    Write-Host "Windows single-file executable ready at: $(Join-Path $Out 'DivineVpn.exe') (Inno Setup ISCC.exe not found; skipping Setup .exe)"
}
