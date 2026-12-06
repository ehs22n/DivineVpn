$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$AndroidDir = Join-Path $Root "android"
$Out = Join-Path $Root "dist\android"

if (Test-Path "C:\Program Files\Microsoft\jdk-21.0.12.101-hotspot") {
    $env:JAVA_HOME = "C:\Program Files\Microsoft\jdk-21.0.12.101-hotspot"
}
if (-not $env:ANDROID_HOME) {
    $env:ANDROID_HOME = Join-Path $env:LOCALAPPDATA "Android\Sdk"
}

$CachedGradle = Get-ChildItem "$env:USERPROFILE\.gradle\wrapper\dists\gradle-8.14.3-all" -Recurse -Filter "gradle.bat" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
$GradleCmd = if ($CachedGradle) { $CachedGradle } else { Join-Path $AndroidDir "gradlew.bat" }

Push-Location $AndroidDir
try {
    & $GradleCmd assembleRelease --no-daemon
    if ($LASTEXITCODE -ne 0) { throw "Gradle build failed with exit code $LASTEXITCODE" }
} finally {
    Pop-Location
}

New-Item -ItemType Directory -Force -Path $Out | Out-Null
Remove-Item (Join-Path $Out "*.apk") -Force -ErrorAction SilentlyContinue
Get-ChildItem (Join-Path $AndroidDir "app\build\outputs\apk\release") -Filter "*.apk" | ForEach-Object {
    $newName = if ($_.Name -eq "app-release.apk") { "DivineVpn-universal-release.apk" } else { $_.Name -replace "^app-", "DivineVpn-" }
    Copy-Item $_.FullName (Join-Path $Out $newName) -Force
}
Write-Host "Android APKs ready at: $Out"
