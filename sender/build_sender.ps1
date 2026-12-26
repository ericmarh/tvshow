param(
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$FfmpegPath = $env:FFMPEG_PATH
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'TvShow.Sender\TvShow.Sender.csproj'
$dist = Join-Path $ProjectRoot 'dist\TVShow-Sender'
$receiverApk = Join-Path $ProjectRoot 'dist\tvshow-receiver.apk'
New-Item -ItemType Directory -Force -Path $dist | Out-Null

if (-not $FfmpegPath) {
    $cmd = Get-Command ffmpeg.exe -ErrorAction SilentlyContinue
    if ($cmd) { $FfmpegPath = $cmd.Source }
}
if (-not $FfmpegPath -or -not (Test-Path -LiteralPath $FfmpegPath)) {
    throw 'FFmpeg not found. Set FFMPEG_PATH to a Windows ffmpeg.exe with ddagrab and AMF support.'
}

Write-Host '[1/3] Publishing self-contained TVShow.exe (win-x64 single file)...'
& dotnet publish $project -c Release -r win-x64 --self-contained true --nologo `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false `
    -o $dist
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

Write-Host '[2/3] Copying FFmpeg and receiver APK...'
Copy-Item -LiteralPath $FfmpegPath -Destination (Join-Path $dist 'ffmpeg.exe') -Force
if (Test-Path -LiteralPath $receiverApk) {
    Copy-Item -LiteralPath $receiverApk -Destination (Join-Path $dist 'tvshow-receiver.apk') -Force
} else {
    Write-Warning "Receiver APK not found at $receiverApk. Run receiver\build_receiver.ps1 first."
}
$receiverMeta = Join-Path (Split-Path -Parent $receiverApk) 'receiver-version.json'
if (Test-Path -LiteralPath $receiverMeta) {
    Copy-Item -LiteralPath $receiverMeta -Destination (Join-Path $dist 'receiver-version.json') -Force
}

Write-Host '[3/3] Copying documentation...'
Write-Host "[3/3] Copying documentation and virtual-display driver..."
$driverSrc = Join-Path $ProjectRoot 'packaging\drivers'
if (Test-Path -LiteralPath $driverSrc) {
    $driverDst = Join-Path $dist 'drivers'
    New-Item -ItemType Directory -Force -Path $driverDst | Out-Null
    Copy-Item -Path (Join-Path $driverSrc '*') -Destination $driverDst -Recurse -Force
}
foreach ($doc in @('使用说明.md', 'THIRD-PARTY-NOTICES.md')) {
    $src = Join-Path $ProjectRoot "packaging\$doc"
    if (Test-Path -LiteralPath $src) {
        Copy-Item -LiteralPath $src -Destination (Join-Path $dist $doc) -Force
    }
}
Get-ChildItem -LiteralPath $dist -File | Select-Object Name, Length, LastWriteTime | Format-Table -AutoSize
Write-Host "Published to $dist"
