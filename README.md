# IDCam

Aplikasi Windows untuk memakai ponsel Android sebagai virtual camera. Proyek independen: tidak memakai kode, aset, atau binary dari Plugcam maupun Macaron Cam.

**Status:** aplikasi dan alur kamera virtual DirectShow sudah pernah dijalankan di Windows; pengguna telah memverifikasi feed kamera ponsel tampil di OBS non-elevated. Perubahan terbaru memindahkan instalasi standar kamera virtual ke HKLM dengan DLL dari `Program Files` agar dapat ditemukan OBS Administrator. Perubahan machine-wide diperketat dengan verifikasi registry eksplisit; tetap membutuhkan build dan validasi pada Windows lokal. Detail: `docs/08-kamera-virtual.md`.

## Persyaratan build (Windows)
- Windows 10 22H2 atau Windows 11
- .NET 10 SDK (lihat `global.json`)
- Visual Studio 2022/2026 atau `dotnet` CLI

## Build, tes, jalankan
```powershell
dotnet restore
dotnet build IDCam.slnx -c Debug
dotnet test  IDCam.slnx
dotnet run --project src/IDCam.App
```

## Struktur
| Project | Isi | Boleh bergantung pada |
|---|---|---|
| `src/IDCam.Core` | Model dan kontrak (pengaturan, validasi). Tanpa NuGet. | - |
| `src/IDCam.Adb` | Pencarian adb, klien adb, parser, validasi input, monitor perangkat | - |
| `src/IDCam.Streaming` | scrcpy-server via adb, parser H.264/SPS, decoder (ffmpeg), `CameraStreamer` | Core, Adb |
| `src/IDCam.VirtualCamera` | Penulis memori bersama, komposer frame, pemasang driver, layanan kamera virtual | Infrastructure |
| `native/vcam` | Filter DirectShow `idcam_vcam.dll` (C++), dibangun lewat `scripts/build-vcam.ps1` | - |
| `src/IDCam.Infrastructure` | Penyimpanan pengaturan JSON, logging Serilog, path data | Core |
| `src/IDCam.App` | WPF, MVVM, DI, tema gelap, layar utama + halaman Pengaturan | Core, Adb, Infrastructure |
| `tests/*` | xUnit | project yang diuji |


## Streaming
Butuh `tools\scrcpy\scrcpy-server-v5.0.1` (sudah disertakan, diverifikasi SHA-256) dan `ffmpeg.exe` di `tools\ffmpeg` atau PATH. Detail: `docs/05-streaming.md`.

## adb
IDCam mencari `adb.exe` di `tools\platform-tools` (samping IDCam.exe), PATH, ANDROID_HOME, lalu folder SDK Android Studio. Pasang Android platform-tools bila belum ada.

## Data pengguna
`%LOCALAPPDATA%\IDCam\settings.json` dan `%LOCALAPPDATA%\IDCam\logs\`. Tidak butuh hak administrator.

## Dependency
.NET/WPF (MIT), Microsoft.Extensions.* (MIT), Serilog (Apache-2.0). Detail di halaman Tentang.


## Registrasi kamera virtual machine-wide (Windows)
Jalankan PowerShell **sebagai Administrator** dari direktori proyek yang sudah diekstrak:
```powershell
.\scripts\register-vcam-machine.ps1
.\scripts\register-vcam-machine.ps1 -Apply
```
Perintah `-Apply` menyalin binary x64/x86 dari `native\vcam\dist` ke `C:\Program Files\IDCam\vcam` terlebih dahulu, lalu mendaftarkan COM dan DirectShow ke HKLM. Perintah tanpa `-Apply` hanya memeriksa status; ia tidak menyalin atau mengubah registri. Jika binary tidak ada, bangun dahulu dengan `scripts\build-vcam.ps1`.

## Kamera virtual Media Foundation (Windows 11)
Backend tambahan untuk aplikasi yang memakai Windows Frame Server: `docs/09-media-foundation.md`, pasang dengan `scripts\register-mfcam.ps1 -Apply` (Administrator). Backend DirectShow tetap dipakai untuk Windows 10, OBS, dan TikTok Live Studio. Status: lapisan murni dites dengan g++; kode COM Windows belum dikompilasi di lingkungan penulisan.


## Installer Windows
Installer satu-file `IDCam-Setup.exe` (Inno Setup) dan uninstaller: lihat `docs/INSTALLER.md`; status build/test: `INSTALLER-BUILD-REPORT.md`. Bangun dengan `scripts\build-installer.ps1`.
