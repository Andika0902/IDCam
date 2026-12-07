# Laporan build dan test: installer IDCam

Tanggal: 4 Desember 2026. Lingkungan: sandbox Ubuntu 24.04 (Linux), tanpa Windows.

## Status ringkas
| Item | Status |
|---|---|
| `IDCam-Setup.exe` | **TIDAK dibuat.** Memerlukan publish `IDCam.exe` dan broker (butuh NuGet) serta ISCC. Tidak ada file pengganti/placeholder yang dibuat. |
| Script Inno Setup, skrip build/fetch/install/uninstall, manifest, dokumentasi | Selesai ditulis |
| `dotnet restore/build/test/publish` | **Tidak dapat dijalankan**: `api.nuget.org` tidak terjangkau (NU1301). SDK 10.0.115 terpasang dan berfungsi. |
| Build native C++ x64/x86/MF | **Tidak dijalankan** (tanpa MSVC/Windows SDK). Tidak ada perubahan C++; binary bawaan `native\vcam\dist` dipakai apa adanya. |
| Kompilasi `IDCam.iss` | **Tidak tervalidasi.** ISCC (Inno 6.3.1 repackaging npm) tidak bisa jalan di Wine sandbox (`free(): invalid pointer`, bahkan `cmd /c echo`). Script ditulis untuk Inno 6.5+. |
| Uji install/uninstall di Windows | **Tidak dilakukan.** Tidak ada klaim bahwa instalasi/uninstall berhasil. |

## Yang benar-benar diverifikasi
- Unduhan resmi dan hash: `scrcpy-win64-v5.0.1.zip` (SHA-256 cocok dengan `docs/scrcpy-integration.md`); `scrcpy-server` di zip identik byte-per-byte dengan `tools/scrcpy/scrcpy-server-v5.0.1` di repo; FFmpeg `n8.1` LGPL (171 MB) cocok dengan `checksums.sha256` upstream; string build tidak memuat `--enable-gpl`/`--enable-nonfree`. Semua hash dipin di `installer/dependencies.json`.
- Roslyn (`csc`) pada `InstallerLocation.cs`: kompilasi bersih dengan `-warnaserror`. `VirtualCameraDriver.cs` dan tes: tidak ada error sintaks; satu-satunya error adalah referensi paket yang hilang (CS0246/CS0234/CS0103), wajar tanpa NuGet.
- Audit statis otomatis: pesan Indonesia = Inggris, semua `CustomMessage` terdefinisi, `begin/end` seimbang di `[Code]`, AppId tidak bertabrakan dengan CLSID, GUID di uninstaller = GUID di source native (`{9D2C1F4A-…}` DirectShow, `{5B7E3C21-…}` MF), tidak ada path absolut hardcoded di skrip installer.
- Belum dieksekusi: skrip PowerShell (tidak ada `pwsh` di sandbox; hanya direview manual), `Test-Installer.ps1`, tes unit baru.

## Temuan audit yang mengubah desain
1. **Program Files dipaksa** oleh `apply-release.ps1`, `register-vcam-machine.ps1`, dan `VirtualCameraDriver`. Instalasi di `D:\IDCam` akan dianggap portable: app menulis override HKCU yang menutupi HKLM. Diperbaiki (lihat `docs/INSTALLER.md`).
2. Skrip registrasi mengasumsikan salinan dari `native\vcam\dist`; ditambah mode in-place.
3. Struktur tool yang dicari kode adalah `tools\platform-tools`, `tools\scrcpy`, `tools\ffmpeg` (bukan `platform-tools\` di root).
4. `scrcpy.exe` tidak dipakai dan tidak dibundel (keputusan arsitektur B di `docs/scrcpy-integration.md`).
5. `mfcam_ctl.exe` hanya menolak profil pengguna (`C:\Users\`), jadi drive lain aman tanpa rebuild native. Pesan galatnya masih menyebut "Program Files" (kosmetik).

## Daftar masalah/risiko yang belum selesai
1. Bangun dan jalankan seluruh pipeline di Windows (`scripts\build-installer.ps1`); belum ada yang membuktikan `IDCam.App` (WPF) build bersih (csproj sendiri mencatat "belum pernah dibuild di Windows").
2. Validasi sintaks/kompilasi `IDCam.iss` dengan Inno Setup 6.5+ resmi. `Indonesian.isl` bersifat unofficial (diunduh dari repo issrc).
3. Uji nyata install/upgrade/uninstall di Windows 10 dan 11 pada drive non-C: (checklist di `docs/INSTALLER.md`), termasuk perilaku `RaiseException` di `ssPostInstall` (rollback) dan DLL terkunci (`restartreplace`, bisa meminta restart).
4. Versi `adb` tidak dapat ditentukan dari Linux. `adb` berasal dari rilis scrcpy, bukan unduhan Google platform-tools (`dl.google.com` tidak terjangkau).
5. Tag `latest` FFmpeg-Builds bergulir: unduhan akan gagal bila upstream mengganti berkas; arsipkan zip bila perlu reprodusibilitas jangka panjang. Ukuran `ffmpeg.exe`+`ffprobe.exe` ±268 MB tak terkompresi (installer akan besar).
6. Installer tidak ditandatangani (SmartScreen akan memperingatkan).
7. Probe frame MF dilewati saat instalasi (`--defer-probe`), sama seperti `apply-release.ps1`; jalankan `idcam_mfcam_ctl.exe probe` setelah streaming aktif.
8. Data pengguna per-akun: uninstall hanya menawarkan penghapusan `%LOCALAPPDATA%\IDCam` untuk akun yang menjalankan uninstaller.


## Remediasi lanjutan oleh ChatGPT (4 Desember 2026)

Perubahan source yang diterapkan setelah audit paket:
- Menambahkan `installer/scripts/UninstallPolicy.ps1` berisi pure functions untuk daftar key DirectShow IDCam, pencocokan path server terdaftar dengan DLL instalasi, dan keputusan fallback. Tidak mengakses Registry.
- Menambahkan `scripts/tests/Test-UninstallPolicy.ps1` untuk menguji empat key yang tepat, path instalasi cocok/berbeda, key yatim, registrasi absen, serta kondisi fallback. Tes ini tidak menyentuh Registry atau service Windows.
- Mengubah uninstaller agar DirectShow hanya mengelola HKLM: Registry64 untuk x64 dan Registry32 untuk x86. Sebelum unregister/fallback, path `InprocServer32` harus cocok dengan DLL instalasi saat ini. Jika menunjuk instalasi lain, proses tidak menyentuh key tersebut dan mengembalikan kegagalan.
- Memeriksa exit code `regsvr32`; fallback hanya diizinkan untuk CLSID IDCam yang cocok dan ketika unregister gagal atau key yatim ditemukan. Setelahnya key diverifikasi.
- Jika service gagal dihentikan, service tidak dihapus. Jika MF/DirectShow/service masih tersisa, uninstaller mengembalikan exit code nonzero.
- Memindahkan eksekusi cleanup ke Inno Setup `InitializeUninstall`, sebelum file program dihapus. Jika cleanup gagal, Inno membatalkan uninstall sehingga file program dipertahankan.
- Mengubah registry metadata installer dari `uninsdeletekey` menjadi `uninsdeletevalue`, agar hanya nilai `InstallDir` dan `Version` milik IDCam yang dilepas.
- Menambahkan tiga skrip tes policy/statis ke tahap awal `build-installer.ps1`.

Status validasi: perubahan ini telah diperiksa secara statis di Linux. Lingkungan ini tidak menyediakan PowerShell, Windows Registry, Service Control Manager, MSVC, atau Inno Setup Windows, sehingga skrip PowerShell baru dan kompilasi `.iss` belum dieksekusi. Pengujian Windows tetap wajib sebelum installer dipakai pada komputer utama.

- Audit tambahan menemukan skrip PowerShell elevated berada di bawah folder instalasi yang sebelumnya hanya mengunci `broker\` dan `vcam\`. Ditambahkan `Protect-InstallTree` untuk reset dan mengunci ACL seluruh pohon instalasi agar pengguna biasa hanya dapat membaca/menjalankan; data/log runtime tetap di `%LOCALAPPDATA%\IDCam`. ACL ini belum dapat diuji di Linux dan wajib diverifikasi di Windows.

- `fetch-dependencies.ps1` dibatasi ke TLS 1.2 agar kompatibel dengan Windows PowerShell 5.1/.NET Framework yang tidak selalu menyediakan enum `Tls13`; GitHub asset fetch tetap memakai HTTPS dan hash pin.


## Remediasi metadata debug PE

Lihat `DEBUG-METADATA-REMEDIATION.md` untuk perubahan `DebugType=none`, `DebugSymbols=false`, dan pemeriksaan path pada binary staging. Patch source telah diperiksa secara statis; build Windows dan kompilasi Inno Setup tetap belum dijalankan oleh lingkungan pemeriksaan ini.
