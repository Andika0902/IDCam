<div align="center">
  <img src="src/IDCam.App/Assets/Icon.png" alt="IDCam logo" width="112">
  <h1>IDCam</h1>
  <p><b>Turn your Android phone into a Windows webcam.</b></p>
  <p>
    <img src="https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4?logo=windows&logoColor=white" alt="Windows 10 and 11">
    <img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white" alt=".NET 10">
    <a href="https://github.com/Andika0902/IDCam/releases"><img src="https://img.shields.io/github/v/release/Andika0902/IDCam?label=Release" alt="Latest release"></a>
    <a href="https://github.com/Andika0902/IDCam/releases"><img src="https://img.shields.io/github/downloads/Andika0902/IDCam/total?label=Downloads" alt="Release downloads"></a>
    <a href="https://trakteer.id/Macaron09"><img src="https://img.shields.io/badge/Donate-Trakteer-EA4AAA" alt="Donate via Trakteer"></a>
    <a href="https://sociabuzz.com/macaron"><img src="https://img.shields.io/badge/Donate-SociaBuzz-009688" alt="Donate via SociaBuzz"></a>
  </p>
  <p><a href="https://github.com/Andika0902/IDCam/releases/latest"><img src="https://img.shields.io/badge/Download-IDCam%20for%20Windows-00A6AD?style=for-the-badge&logo=windows&logoColor=white" alt="Download IDCam for Windows"></a></p>
  <p>English · <a href="README.id.md">Bahasa Indonesia</a></p>
  <p><a href="#features">Features</a> · <a href="#screenshots">Screenshots</a> · <a href="#quick-start">Quick start</a> · <a href="#troubleshooting">Troubleshooting</a> · <a href="#build-requirements-windows">Build</a></p>
</div>

---

## Features

| Feature | What it does |
|---|---|
| USB and Wi-Fi | Connect an Android phone over USB or Android Wireless Debugging. |
| Virtual camera | Use the phone feed in apps such as OBS and Discord through the IDCam virtual camera. |
| Camera controls | Switch between front and back cameras and adjust zoom or flashlight when supported. |
| Image controls | Rotate, mirror, and adjust color filters from the desktop app. |
| Display options | Choose 1:1, 4:3, 16:9, or Full and enable the composition grid. |
| Streaming quality | Set resolution and frame rate; actual capture depends on the phone's capabilities. |

## Screenshots

<p align="center"><img src="docs/screenshots/main-window.png" alt="IDCam main window with a connected phone" width="900"></p>

<table>
  <tr><td align="center"><b>Streaming Quality</b><br><img src="docs/screenshots/streaming-quality.png" alt="Streaming quality settings" width="420"></td><td align="center"><b>Virtual Camera</b><br><img src="docs/screenshots/virtual-camera.png" alt="Virtual camera settings" width="420"></td></tr>
  <tr><td align="center"><b>Display</b><br><img src="docs/screenshots/display.png" alt="Display and aspect ratio settings" width="420"></td><td align="center"><b>Connection</b><br><img src="docs/screenshots/connection.png" alt="USB and Wi-Fi connection settings" width="420"></td></tr>
  <tr><td align="center"><b>About</b><br><img src="docs/screenshots/about.png" alt="IDCam version and component information" width="420"></td><td></td></tr>
</table>

## Quick start

1. Download `IDCam-Setup.exe` from [the latest release](https://github.com/Andika0902/IDCam/releases/latest) and install it on Windows.
2. Connect your Android phone via USB or use the Wi-Fi connection page in Settings. See the [connection guide](docs/04-koneksi-usb-wifi.md).
3. Select **Turn camera on** in IDCam.
4. In your video app, select **IDCam Virtual Camera** as the camera source. Reopen the video app if it was already running during installation.

For the portable package, download the ZIP from Releases and follow its `INSTALL.txt`.

## Troubleshooting

| Symptom | What to check |
|---|---|
| Phone is not listed | Check the USB data cable or the connection status in Settings. See the [connection guide](docs/04-koneksi-usb-wifi.md). |
| Virtual camera is missing | Check the installation status in Settings and reopen the video app. See [Virtual Camera](docs/08-kamera-virtual.md). |
| Resolution or FPS has not changed | Turn the camera off and on after saving Streaming Quality. Available modes depend on the phone. |
| Installer cannot replace `adb.exe` | Close IDCam and retry the installer. See [Installer documentation](docs/INSTALLER.md). |

## Project status

The Windows app and DirectShow camera path have been tested with OBS. Machine-wide registration still needs validation on the target Windows installation. See [Virtual Camera](docs/08-kamera-virtual.md) for details.

## Documentation and development

The sections below cover building, project structure, dependencies, and Windows camera backends.

| Topic | Technology or guide |
|---|---|
| Desktop | C#, .NET 10, WPF |
| Streaming | scrcpy, ADB, FFmpeg |
| Virtual camera | C++, DirectShow, Media Foundation |
| Installation | [Installer guide](docs/INSTALLER.md) |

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

## Contributing

Report reproducible issues in [GitHub Issues](https://github.com/Andika0902/IDCam/issues). Include your Windows version, phone model, and steps to reproduce. For code changes, run the build and tests above and describe the behavior you verified in your pull request.

## License

IDCam is available under the [MIT License](LICENSE). Third-party components retain their respective licenses; see [NOTICE.md](NOTICE.md).
