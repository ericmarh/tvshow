param(
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$JdkHome = $env:JAVA_HOME
)

$ErrorActionPreference = 'Stop'
$receiver = $PSScriptRoot
$sdk = Join-Path $ProjectRoot '.tools\android-sdk'
$buildTools = Join-Path $sdk 'build-tools\35.0.0'
$androidJar = Join-Path $sdk 'platforms\android-33\android.jar'

if (-not $JdkHome -or -not (Test-Path (Join-Path $JdkHome 'bin\javac.exe'))) {
    $fallback = 'C:\Program Files\JetBrains\PyCharm Community Edition 2025.2.6\jbr'
    if (Test-Path (Join-Path $fallback 'bin\javac.exe')) { $JdkHome = $fallback }
}
if (-not $JdkHome -or -not (Test-Path (Join-Path $JdkHome 'bin\javac.exe'))) {
    throw 'JDK not found. Set JAVA_HOME to a JDK 17+ installation.'
}
foreach ($required in @($androidJar, (Join-Path $buildTools 'aapt2.exe'),
        (Join-Path $buildTools 'zipalign.exe'), (Join-Path $receiver 'src'))) {
    if (-not (Test-Path -LiteralPath $required)) { throw "Missing required path: $required" }
}

$env:JAVA_HOME = $JdkHome
$env:JAVA_TOOL_OPTIONS = '-Duser.language=en -Duser.country=US'
$javac = Join-Path $JdkHome 'bin\javac.exe'
$java = Join-Path $JdkHome 'bin\java.exe'
$keytool = Join-Path $JdkHome 'bin\keytool.exe'
$aapt2 = Join-Path $buildTools 'aapt2.exe'
$zipalign = Join-Path $buildTools 'zipalign.exe'
$apksignerJar = Join-Path $buildTools 'lib\apksigner.jar'
$d8Jar = Join-Path $buildTools 'lib\d8.jar'

$out = Join-Path $receiver 'build'
$dist = Join-Path $ProjectRoot 'dist'
New-Item -ItemType Directory -Force -Path $out, $dist, (Join-Path $receiver 'signing') | Out-Null
$gen = Join-Path $out 'gen'
$classes = Join-Path $out 'classes'
$dex = Join-Path $out 'dex'
foreach ($dir in @($gen, $classes, $dex)) {
    if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
}

Write-Host '[1/7] Compiling Android resources...'
$compiled = Join-Path $out 'res.zip'
$baseApk = Join-Path $out 'base.apk'
& $aapt2 compile --dir (Join-Path $receiver 'res') -o $compiled
if ($LASTEXITCODE -ne 0) { throw "aapt2 compile failed ($LASTEXITCODE)" }
& $aapt2 link -I $androidJar --manifest (Join-Path $receiver 'AndroidManifest.xml') `
    -o $baseApk --java $gen $compiled --auto-add-overlay `
    --min-sdk-version 26 --target-sdk-version 33 --version-code 35 --version-name 1.0.0
if ($LASTEXITCODE -ne 0) { throw "aapt2 link failed ($LASTEXITCODE)" }

Write-Host '[2/7] Compiling Java sources...'
$sources = @(Get-ChildItem -LiteralPath (Join-Path $receiver 'src'), $gen -Recurse -Filter '*.java' |
    ForEach-Object { $_.FullName })
& $javac --release 11 -encoding UTF-8 -cp $androidJar -d $classes @sources
if ($LASTEXITCODE -ne 0) { throw "javac failed ($LASTEXITCODE)" }

Write-Host '[3/7] Dexing...'
$classesJar = Join-Path $out 'classes.jar'
$jarScript = Join-Path $out 'pack_classes_jar.py'
@'
import os, sys, zipfile
classes, jar = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(jar, "w", compression=zipfile.ZIP_DEFLATED) as z:
    for root, _, files in os.walk(classes):
        for name in files:
            full = os.path.join(root, name)
            z.write(full, os.path.relpath(full, classes).replace(os.sep, "/"))
'@ | Set-Content -LiteralPath $jarScript -Encoding UTF8
& python $jarScript $classes $classesJar
if ($LASTEXITCODE -ne 0) { throw "packing classes.jar failed ($LASTEXITCODE)" }
& $java -cp $d8Jar com.android.tools.r8.D8 --release --lib $androidJar --min-api 26 `
    --output $dex $classesJar
if ($LASTEXITCODE -ne 0) { throw "d8 failed ($LASTEXITCODE)" }

Write-Host '[4/7] Packaging APK...'
$unsigned = Join-Path $out 'unsigned.apk'
Copy-Item -LiteralPath $baseApk -Destination $unsigned -Force
# Use Python's zipfile to append classes.dex without touching resource alignment.
$packScript = Join-Path $out 'pack_apk.py'
@'
import sys, zipfile
apk, dex = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(apk, "a", compression=zipfile.ZIP_DEFLATED) as z:
    z.write(dex, "classes.dex")
'@ | Set-Content -LiteralPath $packScript -Encoding UTF8
& python $packScript $unsigned (Join-Path $dex 'classes.dex')
if ($LASTEXITCODE -ne 0) { throw "packaging failed ($LASTEXITCODE)" }

$aligned = Join-Path $out 'aligned.apk'
& $zipalign -f 4 $unsigned $aligned | Out-Null
if ($LASTEXITCODE -ne 0) { throw "zipalign failed ($LASTEXITCODE)" }

Write-Host '[5/7] Signing APK (development key)...'
$keystore = Join-Path $receiver 'signing\tvshow-dev.jks'
if (-not (Test-Path -LiteralPath $keystore)) {
    & $keytool -genkeypair -keystore $keystore -alias tvshow -keyalg RSA -keysize 2048 `
        -validity 10000 -storepass tvshowdev -keypass tvshowdev `
        -dname 'CN=TVShow Dev, OU=TVShow, O=TVShow, L=Local, ST=Local, C=CN' -noprompt
    if ($LASTEXITCODE -ne 0) { throw "keytool failed ($LASTEXITCODE)" }
}
$final = Join-Path $out 'tvshow-receiver.apk'
& $java -jar $apksignerJar sign --ks $keystore --ks-key-alias tvshow `
    --ks-pass pass:tvshowdev --key-pass pass:tvshowdev `
    --v1-signing-enabled true --v2-signing-enabled true --v3-signing-enabled true `
    --out $final $aligned
if ($LASTEXITCODE -ne 0) { throw "apksigner sign failed ($LASTEXITCODE)" }

Write-Host '[6/7] Verifying...'
& $java -jar $apksignerJar verify --verbose --print-certs $final
if ($LASTEXITCODE -ne 0) { throw "apksigner verify failed ($LASTEXITCODE)" }
& $aapt2 dump badging $final | Select-Object -First 8

Write-Host '[7/7] Copying to dist...'
Copy-Item -LiteralPath $final -Destination (Join-Path $dist 'tvshow-receiver.apk') -Force
Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $dist 'tvshow-receiver.apk') |
    Select-Object Hash, Path | Format-List
$apkFile = Join-Path $dist 'tvshow-receiver.apk'
$meta = [ordered]@{
    versionCode = 35
    versionName = '1.0.0'
    size = (Get-Item -LiteralPath $apkFile).Length
    sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $apkFile).Hash.ToLowerInvariant()
    apk = '/tvshow-receiver.apk'
}
$meta | ConvertTo-Json -Compress | Set-Content -LiteralPath (Join-Path $dist 'receiver-version.json') -Encoding ascii
Write-Host 'Receiver APK built successfully.'
