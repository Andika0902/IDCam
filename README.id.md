# IDCam

[English](README.md) | Bahasa Indonesia

IDCam memungkinkan ponsel Android digunakan sebagai kamera di Windows.

## Tangkapan layar

### Jendela utama

<img src="docs/screenshots/main-window.png" alt="Jendela utama IDCam dengan ponsel terhubung" width="900">

<details>
<summary>Halaman pengaturan</summary>

<table>
  <tr><td align="center"><b>Kualitas Streaming</b><br><img src="docs/screenshots/streaming-quality.png" alt="Pengaturan kualitas streaming" width="420"></td><td align="center"><b>Kamera Virtual</b><br><img src="docs/screenshots/virtual-camera.png" alt="Pengaturan kamera virtual" width="420"></td></tr>
  <tr><td align="center"><b>Tampilan</b><br><img src="docs/screenshots/display.png" alt="Pengaturan tampilan dan rasio aspek" width="420"></td><td align="center"><b>Koneksi</b><br><img src="docs/screenshots/connection.png" alt="Pengaturan koneksi USB dan Wi-Fi" width="420"></td></tr>
  <tr><td align="center"><b>Tentang</b><br><img src="docs/screenshots/about.png" alt="Informasi versi dan komponen IDCam" width="420"></td><td></td></tr>
</table>

</details>

**Status proyek:** Aplikasi dan jalur kamera virtual DirectShow pernah dijalankan di Windows, dan feed ponsel telah diverifikasi tampil di OBS tanpa hak administrator. Perubahan terbaru memindahkan instalasi standar kamera virtual ke `HKLM`, memakai DLL di `Program Files` agar dapat ditemukan OBS yang dijalankan sebagai administrator. Perubahan machine-wide ini dilengkapi verifikasi registri eksplisit dan masih perlu divalidasi pada instalasi Windows target. Lihat [Kamera Virtual](docs/08-kamera-virtual.md).

## Unduhan

Lihat [IDCam Releases](https://github.com/Andika0902/IDCam/releases) untuk installer Windows dan paket portable.

## Persyaratan build (Windows)

- Windows 10 22H2 atau Windows 11
- .NET 10 SDK (lihat `global.json`)
- Visual Studio 2022/2026 atau CLI `dotnet`

## Build, tes, dan jalankan

```powershell
dotnet restore
dotnet build IDCam.slnx -c Debug
dotnet test IDCam.slnx
dotnet run --project src/IDCam.App
```

## Struktur proyek

| Proyek | Isi | Dependensi |
|---|---|---|
| `src/IDCam.Core` | Model dan kontrak (pengaturan, validasi); tanpa paket NuGet | - |
| `src/IDCam.Adb` | Pencarian dan klien adb, parser, validasi input, monitor perangkat | - |
| `src/IDCam.Streaming` | scrcpy-server melalui adb, parser H.264/SPS, decoder FFmpeg, `CameraStreamer` | Core, Adb |
| `src/IDCam.VirtualCamera` | Penulis shared memory, komposer frame, pemasang driver, layanan kamera virtual | Infrastructure |
| `native/vcam` | Filter DirectShow `idcam_vcam.dll` (C++), dibangun melalui `scripts/build-vcam.ps1` | - |
| `src/IDCam.Infrastructure` | Penyimpanan pengaturan JSON, logging Serilog, path data | Core |
| `src/IDCam.App` | WPF, MVVM, dependency injection, tema gelap, halaman utama dan Pengaturan | Core, Adb, Infrastructure |
| `tests/*` | Tes xUnit | Proyek yang diuji |

## Perangkat streaming

IDCam memerlukan `tools\scrcpy\scrcpy-server-v5.0.1` (disertakan dan SHA-256-nya telah diverifikasi) serta `ffmpeg.exe` di `tools\ffmpeg` atau di `PATH`. Lihat [Streaming](docs/05-streaming.md).

## adb

IDCam mencari `adb.exe` di samping `IDCam.exe` pada `tools\platform-tools`, di `PATH`, `ANDROID_HOME`, lalu folder SDK Android Studio. Pasang Android platform-tools jika belum tersedia.

## Data pengguna

Pengaturan dan log disimpan di `%LOCALAPPDATA%\IDCam\settings.json` dan `%LOCALAPPDATA%\IDCam\logs\`. Penggunaan aplikasi normal tidak memerlukan hak administrator.

## Dependensi

.NET/WPF (MIT), Microsoft.Extensions.* (MIT), dan Serilog (Apache-2.0). Lihat halaman Tentang untuk detail.

## Registrasi kamera virtual DirectShow untuk seluruh mesin (Windows)

Jalankan PowerShell **sebagai Administrator** dari direktori proyek yang sudah diekstrak:

```powershell
.\scripts\register-vcam-machine.ps1
.\scripts\register-vcam-machine.ps1 -Apply
```

`-Apply` terlebih dahulu menyalin binary x64/x86 dari `native\vcam\dist` ke `C:\Program Files\IDCam\vcam`, lalu mendaftarkan COM dan DirectShow di `HKLM`. Menjalankan skrip tanpa `-Apply` hanya memeriksa status; file tidak disalin dan registri tidak diubah. Jika binary belum tersedia, bangun dahulu dengan `scripts\build-vcam.ps1`.

## Kamera virtual Media Foundation (Windows 11)

Backend tambahan untuk aplikasi yang menggunakan Windows Frame Server dijelaskan di [Media Foundation](docs/09-media-foundation.md) dan dapat dipasang dengan `scripts\register-mfcam.ps1 -Apply` (Administrator). Backend DirectShow tetap tersedia untuk Windows 10, OBS, dan TikTok Live Studio. Lapisan yang tidak bergantung pada platform telah dites dengan g++; kode COM Windows belum dikompilasi di lingkungan dokumentasi.

## Installer Windows

Installer Inno Setup satu file (`IDCam-Setup.exe`) dan uninstaller dijelaskan di [dokumentasi Installer](docs/INSTALLER.md). Status build dan tes dicatat di `INSTALLER-BUILD-REPORT.md`. Build dengan `scripts\build-installer.ps1`.
