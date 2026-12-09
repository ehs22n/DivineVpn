param(
    [ValidateSet("all", "windows", "linux", "android")]
    [string]$Target = "all",
    [string]$SingBoxVersion = "1.14.7",
    [string]$XrayVersion = "26.11.9",
    [string]$HevVersion = "2.20.0"
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$Root = Split-Path -Parent $PSScriptRoot
$Tmp = Join-Path $Root "core-bin\_tmp"
New-Item -ItemType Directory -Force -Path $Tmp | Out-Null

if ($Target -in @("all", "windows")) {
    $winDir = Join-Path $Root "core-bin\win-x64"
    New-Item -ItemType Directory -Force -Path $winDir | Out-Null

    $zip = Join-Path $Tmp "sing-box-win.zip"
    Invoke-WebRequest -Uri "https://github.com/SagerNet/sing-box/releases/download/v$SingBoxVersion/sing-box-$SingBoxVersion-windows-amd64.zip" -OutFile $zip
    Expand-Archive -Path $zip -DestinationPath $Tmp -Force
    Copy-Item (Join-Path $Tmp "sing-box-$SingBoxVersion-windows-amd64\sing-box.exe") (Join-Path $winDir "sing-box.exe") -Force

    $xrayZip = Join-Path $Tmp "xray-win.zip"
    $xrayExtract = Join-Path $Tmp "xray-win"
    Invoke-WebRequest -Uri "https://github.com/XTLS/Xray-core/releases/download/v$XrayVersion/Xray-windows-64.zip" -OutFile $xrayZip
    Expand-Archive -Path $xrayZip -DestinationPath $xrayExtract -Force
    Copy-Item (Join-Path $xrayExtract "xray.exe") (Join-Path $winDir "xray.exe") -Force
}

if ($Target -in @("all", "linux")) {
    $linDir = Join-Path $Root "core-bin\linux-x64"
    New-Item -ItemType Directory -Force -Path $linDir | Out-Null

    $tgz = Join-Path $Tmp "sing-box-linux.tar.gz"
    Invoke-WebRequest -Uri "https://github.com/SagerNet/sing-box/releases/download/v$SingBoxVersion/sing-box-$SingBoxVersion-linux-amd64.tar.gz" -OutFile $tgz
    tar -xzf $tgz -C $Tmp
    Copy-Item (Join-Path $Tmp "sing-box-$SingBoxVersion-linux-amd64\sing-box") (Join-Path $linDir "sing-box") -Force

    $xrayLinZip = Join-Path $Tmp "xray-linux.zip"
    $xrayLinExtract = Join-Path $Tmp "xray-linux"
    Invoke-WebRequest -Uri "https://github.com/XTLS/Xray-core/releases/download/v$XrayVersion/Xray-linux-64.zip" -OutFile $xrayLinZip
    Expand-Archive -Path $xrayLinZip -DestinationPath $xrayLinExtract -Force
    Copy-Item (Join-Path $xrayLinExtract "xray") (Join-Path $linDir "xray") -Force
}

if ($Target -in @("all", "android")) {
    $libsDir = Join-Path $Root "android\app\libs"
    New-Item -ItemType Directory -Force -Path $libsDir | Out-Null
    Invoke-WebRequest -Uri "https://github.com/heiher/hev-socks5-tunnel/releases/download/$HevVersion/hev-socks5-tunnel.aar" -OutFile (Join-Path $libsDir "hev-socks5-tunnel.aar")

    $map = @{
        "arm64" = "arm64-v8a"
        "arm"   = "armeabi-v7a"
        "amd64" = "x86_64"
    }
    foreach ($arch in $map.Keys) {
        $abi = $map[$arch]
        $tgz = Join-Path $Tmp "sing-box-android-$arch.tar.gz"
        Invoke-WebRequest -Uri "https://github.com/SagerNet/sing-box/releases/download/v$SingBoxVersion/sing-box-$SingBoxVersion-android-$arch.tar.gz" -OutFile $tgz
        tar -xzf $tgz -C $Tmp
        $jniDir = Join-Path $Root "android\app\src\main\jniLibs\$abi"
        New-Item -ItemType Directory -Force -Path $jniDir | Out-Null
        Copy-Item (Join-Path $Tmp "sing-box-$SingBoxVersion-android-$arch\sing-box") (Join-Path $jniDir "libsing-box.so") -Force
    }

    $xrayMap = @{
        "arm64-v8a" = "arm64-v8a"
        "amd64"     = "x86_64"
    }
    foreach ($xArch in $xrayMap.Keys) {
        $abi = $xrayMap[$xArch]
        $xZip = Join-Path $Tmp "xray-android-$xArch.zip"
        $xExtract = Join-Path $Tmp "xray-android-$xArch"
        Invoke-WebRequest -Uri "https://github.com/XTLS/Xray-core/releases/download/v$XrayVersion/Xray-android-$xArch.zip" -OutFile $xZip
        Expand-Archive -Path $xZip -DestinationPath $xExtract -Force
        $jniDir = Join-Path $Root "android\app\src\main\jniLibs\$abi"
        New-Item -ItemType Directory -Force -Path $jniDir | Out-Null
        Copy-Item (Join-Path $xExtract "xray") (Join-Path $jniDir "libxray.so") -Force
    }
}

Remove-Item -Recurse -Force $Tmp -ErrorAction SilentlyContinue
Write-Host "Fetched sing-box + Xray core binaries for target: $Target"
