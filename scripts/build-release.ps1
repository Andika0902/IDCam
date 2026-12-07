<#
.SYNOPSIS
  Pipeline rilis IDCam: native x64/x86 + MF, solution .NET, tests, publish app/broker,
  lalu membuat paket ZIP siap dipasang dari Windows.
.DESCRIPTION
  Jalankan dari Windows x64 dengan .NET 10 SDK, CMake, Visual Studio C++ workload,
  dan Windows SDK 10.0.22000+. Script tidak memasang apa pun ke Program Files.
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$SkipX86,
    [ValidateSet('Release')][string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'IDCam.slnx'
$nativeScript = Join-Path $PSScriptRoot 'build-vcam.ps1'
$releaseRoot = Join-Path $root 'artifacts\release'
$package = Join-Path $releaseRoot 'package'
$appPublish = Join-Path $releaseRoot 'app-publish'
$brokerPublish = Join-Path $releaseRoot 'broker-publish'
$zipPath = Join-Path $releaseRoot 'IDCam-Release-win-x64.zip'

function Invoke-DotNet {
    param([string[]]$Arguments, [string]$FailureMessage)
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$FailureMessage (exit code $LASTEXITCODE)." }
}

if (-not [Environment]::Is64BitOperatingSystem) {
    throw 'Pipeline rilis ini membutuhkan Windows 64-bit.'
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '.NET 10 SDK tidak ditemukan.'
}
$sdk = (& dotnet --version).Trim()
if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^10\.') {
    throw "Diperlukan .NET 10 SDK; versi terdeteksi: $sdk"
}
if (-not (Test-Path -LiteralPath $solution)) { throw "Solution tidak ditemukan: $solution" }
if (-not (Test-Path -LiteralPath $nativeScript)) { throw "Script native tidak ditemukan: $nativeScript" }

if (Test-Path -LiteralPath $releaseRoot) {
    Remove-Item -LiteralPath $releaseRoot -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $package | Out-Null

Write-Host "`n=== 1/6 BUILD NATIVE ===" -ForegroundColor Cyan
$nativeArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $nativeScript,
    '-Config', $Configuration, '-RequireMediaFoundation')
if ($SkipX86) { $nativeArgs += '-SkipX86' }
& powershell.exe @nativeArgs
if ($LASTEXITCODE -ne 0) { throw "Build native gagal (exit code $LASTEXITCODE)." }

Write-Host "`n=== 2/6 RESTORE ===" -ForegroundColor Cyan
Invoke-DotNet @('restore', $solution) 'Restore solution gagal'

Write-Host "`n=== 3/6 BUILD SOLUTION ===" -ForegroundColor Cyan
Invoke-DotNet @('build', $solution, '-c', $Configuration, '--no-restore', '-p:DebugType=none', '-p:DebugSymbols=false') 'Build solution gagal'

if (-not $SkipTests) {
    Write-Host "`n=== 4/6 TEST SOLUTION ===" -ForegroundColor Cyan
    Invoke-DotNet @('test', $solution, '-c', $Configuration, '--no-build', '--no-restore') 'Unit tests gagal'
} else {
    Write-Warning 'Unit tests dilewati atas permintaan -SkipTests.'
}

Write-Host "`n=== 5/6 PUBLISH APP DAN BROKER ===" -ForegroundColor Cyan
$appProject = Join-Path $root 'src\IDCam.App\IDCam.App.csproj'
$brokerProject = Join-Path $root 'src\IDCam.SharedMemoryBroker\IDCam.SharedMemoryBroker.csproj'
Invoke-DotNet @('publish', $appProject, '-c', $Configuration, '-r', 'win-x64',
    '--self-contained', 'true', '-p:DebugType=none', '-p:DebugSymbols=false',
    '-o', $appPublish) 'Publish aplikasi gagal'
Invoke-DotNet @('publish', $brokerProject, '-c', $Configuration, '-r', 'win-x64',
    '--self-contained', 'true', '-p:DebugType=none', '-p:DebugSymbols=false',
    '-o', $brokerPublish) 'Publish broker gagal'

$appExe = Join-Path $appPublish 'IDCam.exe'
$brokerExe = Join-Path $brokerPublish 'IDCam.SharedMemoryBroker.exe'
if (-not (Test-Path -LiteralPath $appExe -PathType Leaf)) { throw "Hasil publish aplikasi tidak lengkap: $appExe" }
if (-not (Test-Path -LiteralPath $brokerExe -PathType Leaf)) { throw "Hasil publish broker tidak lengkap: $brokerExe" }

New-Item -ItemType Directory -Force -Path (Join-Path $package 'app') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $package 'broker-publish') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $package 'native\vcam\dist') | Out-Null
New-Item -ItemType Directory -Force -Path (Join-Path $package 'scripts') | Out-Null
Copy-Item -Path (Join-Path $appPublish '*') -Destination (Join-Path $package 'app') -Recurse -Force
Copy-Item -Path (Join-Path $brokerPublish '*') -Destination (Join-Path $package 'broker-publish') -Recurse -Force
Copy-Item -Path (Join-Path $root 'native\vcam\dist\*') -Destination (Join-Path $package 'native\vcam\dist') -Recurse -Force
Copy-Item -Path (Join-Path $PSScriptRoot '*') -Destination (Join-Path $package 'scripts') -Recurse -Force
$packageBrokerSource = Join-Path $package 'src\IDCam.SharedMemoryBroker'
New-Item -ItemType Directory -Force -Path $packageBrokerSource | Out-Null
Copy-Item -LiteralPath $brokerProject -Destination (Join-Path $packageBrokerSource 'IDCam.SharedMemoryBroker.csproj') -Force
Copy-Item -LiteralPath (Join-Path $root 'src\IDCam.SharedMemoryBroker\Program.cs') -Destination (Join-Path $packageBrokerSource 'Program.cs') -Force
$packageProtocolSource = Join-Path $package 'src\IDCam.VirtualCamera'
New-Item -ItemType Directory -Force -Path $packageProtocolSource | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'src\IDCam.VirtualCamera\VirtualCameraProtocol.cs') -Destination (Join-Path $packageProtocolSource 'VirtualCameraProtocol.cs') -Force
Copy-Item -LiteralPath (Join-Path $root 'Directory.Build.props') -Destination (Join-Path $package 'Directory.Build.props') -Force
Copy-Item -LiteralPath (Join-Path $root 'global.json') -Destination (Join-Path $package 'global.json') -Force

# App publish juga memuat satu apphost broker dari ProjectReference. Broker resmi
# yang lengkap berada di broker-publish; hapus folder parsial agar tidak rancu.
$partialBroker = Join-Path $package 'app\broker'
if (Test-Path -LiteralPath $partialBroker) {
    Remove-Item -LiteralPath $partialBroker -Recurse -Force
}

$installText = @'
IDCam Release — Windows x64

Isi:
- app\                 Aplikasi WPF self-contained (IDCam.exe)
- broker-publish\      Publish lengkap Shared Memory Broker self-contained
- native\vcam\dist\    DirectShow x64/x86 dan Media Foundation x64
- scripts\             Skrip build, diagnosis, dan registrasi kamera
- src\                 Source project broker untuk skrip pemasangan MF

Pemasangan:
1. Ekstrak seluruh ZIP ke folder tetap.
2. Tutup IDCam dan aplikasi kamera lain.
3. Buka PowerShell sebagai Administrator pada folder hasil ekstrak.
4. Jalankan: .\scripts\apply-release.ps1
5. Setelah selesai, jalankan C:\Program Files\IDCam\IDCam.exe.

Skrip apply-release menyalin aplikasi, memasang broker LocalSystem, memverifikasi mapping Global v2 dari sesi interaktif, mendaftarkan DirectShow, dan (Windows 11 build 22000+) mendaftarkan Media Foundation. Probe frame aktual dijalankan setelah streaming IDCam aktif dengan vcam\x64\idcam_mfcam_ctl.exe probe.

Catatan:
- Paket ini bukan MSI. Pemasangan ke Program Files, service, dan registrasi kamera memerlukan Administrator.
- Jangan menghapus atau mengganti driver kamera pihak ketiga.
- Jika registrasi MF gagal, simpan output dan jalankan scripts\diagnose-mfcam.ps1.
'@
Set-Content -LiteralPath (Join-Path $package 'INSTALL.txt') -Value $installText -Encoding UTF8

Write-Host "`n=== 6/6 HASH DAN ZIP ===" -ForegroundColor Cyan
$manifest = Get-ChildItem -LiteralPath $package -File -Recurse |
    Sort-Object FullName |
    ForEach-Object {
        $relative = $_.FullName.Substring($package.Length).TrimStart('\')
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
        [PSCustomObject]@{ Path = $relative; Length = $_.Length; SHA256 = $hash }
    }
$manifest | Export-Csv -LiteralPath (Join-Path $package 'SHA256-MANIFEST.csv') -NoTypeInformation -Encoding UTF8
Compress-Archive -Path (Join-Path $package '*') -DestinationPath $zipPath -CompressionLevel Optimal -Force

Write-Host "`nRILIS BERHASIL DIBANGUN: $zipPath" -ForegroundColor Green
Write-Host "Aplikasi: $appExe"
Write-Host "Broker:   $brokerExe"
Write-Host "Native:   $(Join-Path $package 'native\vcam\dist')"
