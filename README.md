# IDCam

English | [Bahasa Indonesia](README.id.md)

IDCam lets you use an Android phone as a camera on Windows.

## Screenshots

### Main window

<img src="docs/screenshots/main-window.png" alt="IDCam main window with a connected phone" width="900">

<details>
<summary>Settings screens</summary>

<table>
  <tr><td align="center"><b>Streaming Quality</b><br><img src="docs/screenshots/streaming-quality.png" alt="Streaming quality settings" width="420"></td><td align="center"><b>Virtual Camera</b><br><img src="docs/screenshots/virtual-camera.png" alt="Virtual camera settings" width="420"></td></tr>
  <tr><td align="center"><b>Display</b><br><img src="docs/screenshots/display.png" alt="Display and aspect ratio settings" width="420"></td><td align="center"><b>Connection</b><br><img src="docs/screenshots/connection.png" alt="USB and Wi-Fi connection settings" width="420"></td></tr>
  <tr><td align="center"><b>About</b><br><img src="docs/screenshots/about.png" alt="IDCam version and component information" width="420"></td><td></td></tr>
</table>

</details>

**Project status:** The app and the DirectShow virtual-camera path have been run on Windows, and the phone feed was verified in OBS without administrator elevation. The latest change moves standard virtual-camera installation to `HKLM`, using DLLs under `Program Files` so OBS running as administrator can find them. The machine-wide change includes explicit registry verification and still needs validation on the target Windows installation. See [Virtual Camera](docs/08-kamera-virtual.md).

## Download

See [IDCam Releases](https://github.com/Andika0902/IDCam/releases) for the Windows installer and portable package.

## Build requirements (Windows)

- Windows 10 22H2 or Windows 11
- .NET 10 SDK (see `global.json`)
- Visual Studio 2022/2026 or the `dotnet` CLI

## Build, test, and run

```powershell
dotnet restore
dotnet build IDCam.slnx -c Debug
dotnet test IDCam.slnx
dotnet run --project src/IDCam.App
```

## Project structure

| Project | Contents | Dependencies |
|---|---|---|
| `src/IDCam.Core` | Models and contracts (settings, validation); no NuGet packages | - |
| `src/IDCam.Adb` | adb discovery and client, parsers, input validation, device monitor | - |
| `src/IDCam.Streaming` | scrcpy server over adb, H.264/SPS parser, FFmpeg decoder, `CameraStreamer` | Core, Adb |
| `src/IDCam.VirtualCamera` | Shared-memory writer, frame composer, driver installer, virtual-camera service | Infrastructure |
| `native/vcam` | DirectShow `idcam_vcam.dll` filter (C++), built by `scripts/build-vcam.ps1` | - |
| `src/IDCam.Infrastructure` | JSON settings storage, Serilog logging, data paths | Core |
| `src/IDCam.App` | WPF, MVVM, dependency injection, dark theme, main and Settings pages | Core, Adb, Infrastructure |
| `tests/*` | xUnit tests | Project under test |

## Streaming tools

IDCam needs `tools\scrcpy\scrcpy-server-v5.0.1` (included and SHA-256 verified) and `ffmpeg.exe` in `tools\ffmpeg` or on `PATH`. See [Streaming](docs/05-streaming.md).

## adb

IDCam searches for `adb.exe` beside `IDCam.exe` in `tools\platform-tools`, on `PATH`, in `ANDROID_HOME`, and then in Android Studio SDK folders. Install Android platform-tools if it is not already available.

## User data

Settings and logs are stored in `%LOCALAPPDATA%\IDCam\settings.json` and `%LOCALAPPDATA%\IDCam\logs\`. Administrator rights are not required for normal app use.

## Dependencies

.NET/WPF (MIT), Microsoft.Extensions.* (MIT), and Serilog (Apache-2.0). See the About page for details.

## Machine-wide DirectShow virtual-camera registration (Windows)

Run PowerShell **as Administrator** from the extracted project directory:

```powershell
.\scripts\register-vcam-machine.ps1
.\scripts\register-vcam-machine.ps1 -Apply
```

`-Apply` first copies the x64/x86 binaries from `native\vcam\dist` to `C:\Program Files\IDCam\vcam`, then registers COM and DirectShow under `HKLM`. Running the script without `-Apply` only checks status; it does not copy files or change the registry. If the binaries are missing, build them first with `scripts\build-vcam.ps1`.

## Media Foundation virtual camera (Windows 11)

An additional backend for apps using Windows Frame Server is documented in [Media Foundation](docs/09-media-foundation.md) and can be installed with `scripts\register-mfcam.ps1 -Apply` (Administrator). The DirectShow backend remains available for Windows 10, OBS, and TikTok Live Studio. The platform-independent layer has been tested with g++; the Windows COM code was not compiled in the documentation environment.

## Windows installer

The single-file Inno Setup installer (`IDCam-Setup.exe`) and uninstaller are described in [Installer documentation](docs/INSTALLER.md). Build and test status is recorded in `INSTALLER-BUILD-REPORT.md`. Build it with `scripts\build-installer.ps1`.
