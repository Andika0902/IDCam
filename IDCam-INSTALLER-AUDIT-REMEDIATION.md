# Audit dan remediasi paket installer IDCam

Tanggal: 4 Desember 2026  
Basis: `IDCam-updated-source.zip` yang diunggah pengguna.  
Lingkungan pemeriksaan: Linux; tidak tersedia Windows, PowerShell (`pwsh`), .NET SDK (`dotnet`), MSVC, Windows SDK, maupun Inno Setup Compiler.

## Ringkasan

ZIP sumber valid dan dapat diekstrak. Paket ini adalah **source/build package**, bukan installer binary siap pasang. `adb.exe`, DLL ADB, `ffmpeg.exe`, dan `ffprobe.exe` tidak dibundel di ZIP sumber; `scripts/fetch-dependencies.ps1` mengunduhnya saat build Windows dari URL di `installer/dependencies.json`, memverifikasi SHA-256, lalu `build-installer.ps1` memasukkannya ke staging. `scrcpy-server-v5.0.1` dan lisensi Apache-2.0 memang ada di repository. `scrcpy.exe` sengaja tidak dibundel sesuai arsitektur IDCam.

## Perbaikan source yang diterapkan

1. **Uninstall policy dipisahkan dari efek samping.** Ditambahkan `installer/scripts/UninstallPolicy.ps1` berisi pure functions untuk daftar empat subkey DirectShow IDCam, pencocokan path `InprocServer32`, keputusan fallback, dan izin menghapus service setelah berhenti. File ini tidak mengakses Registry atau Service Control Manager.
2. **Unit test tanpa Registry nyata.** Ditambahkan `scripts/tests/Test-UninstallPolicy.ps1`. Tes mencakup daftar key persis, path cocok, path instalasi lain, orphan key, registrasi absen, fallback yang diizinkan/ditolak, dan keputusan penghapusan service.
3. **DirectShow cleanup dibatasi ke registrasi machine-wide milik installer.** Hanya HKLM yang diperiksa; Registry64 untuk DLL x64 dan Registry32 untuk DLL x86. Sebelum unregister atau fallback, path `InprocServer32` harus cocok dengan DLL di folder instalasi yang sedang dihapus. Jika menunjuk instalasi lain, skrip tidak menyentuhnya dan melaporkan kegagalan. HKCU tidak disentuh.
4. **Exit code `regsvr32` ditangani.** Fallback hanya berjalan jika unregister gagal atau ditemukan key yatim yang persis memakai CLSID IDCam. Jika unregister melaporkan sukses tetapi key masih ada, uninstall dinyatakan gagal.
5. **Service tidak dihapus jika gagal berhenti.** Jika status `Stopped` tidak tercapai, skrip mencatat masalah dan tidak memanggil `sc.exe delete`. Status service diverifikasi lagi.
6. **Media Foundation dilindungi dari instalasi lain.** Sebelum menjalankan `idcam_mfcam_ctl.exe`, skrip membandingkan path registrasi MF `InprocServer32` dengan `vcam\x64\idcam_mfcam.dll` instalasi ini. Path yang berbeda tidak disentuh. Hasil uninstall diverifikasi dengan memeriksa key COM MF.
7. **Inno Setup membatalkan uninstall jika cleanup gagal.** Cleanup dipindahkan ke `InitializeUninstall`, sebelum Inno menghapus file. Jika service/MF/DirectShow belum bersih, fungsi mengembalikan `False`, sehingga file program dipertahankan untuk perbaikan dan percobaan ulang.
8. **Registry metadata installer lebih sempit.** `uninsdeletekey` diganti `uninsdeletevalue` untuk hanya menghapus nilai `InstallDir` dan `Version`, bukan seluruh key `HKLM\SOFTWARE\IDCam`.
9. **Proteksi ACL diperluas.** `Install-IDCamComponents.ps1` kini mereset dan mengunci ACL seluruh pohon instalasi: SYSTEM/Administrators memiliki akses penuh, LocalService/Users/ALL APPLICATION PACKAGES hanya baca-eksekusi. Ini melindungi skrip elevated dan binary dari modifikasi pengguna biasa. Data dan log runtime aplikasi tetap berada di `%LOCALAPPDATA%\IDCam`.
10. **Kompatibilitas PowerShell 5.1.** Fetch dependency menggunakan TLS 1.2 saja; tidak lagi mereferensikan enum `Tls13` yang tidak tersedia pada semua .NET Framework yang dipakai Windows PowerShell 5.1.
11. **Pipeline build menjalankan tes policy.** `build-installer.ps1` menjalankan `Test-UninstallPolicy.ps1`, `Test-Installer.ps1`, dan `Test-VcamScripts.ps1` sebelum membangun release/staging. `Install-IDCamComponents.ps1` dan staging juga memeriksa keberadaan `UninstallPolicy.ps1`.

## Dependensi paket

| Komponen | Status dalam source ZIP | Cara masuk installer |
|---|---|---|
| `adb.exe` | Tidak dibundel | Diunduh dari scrcpy Windows release v5.0.1, hash arsip dan file dipin |
| `AdbWinApi.dll` | Tidak dibundel | Sama |
| `AdbWinUsbApi.dll` | Tidak dibundel | Sama |
| `scrcpy-server-v5.0.1` | Ada, 733,930 byte | Disalin dari repo dan hash diperiksa |
| `scrcpy.exe` | Tidak ada, disengaja | Tidak diperlukan oleh arsitektur IDCam |
| `ffmpeg.exe` | Tidak dibundel | Diunduh dari FFmpeg-Builds n8.1 LGPL dan hash diperiksa |
| `ffprobe.exe` | Tidak dibundel | Sama |
| Lisensi | scrcpy Apache-2.0 ada; FFmpeg license diekstrak saat fetch | Disalin ke folder `licenses` |

FFmpeg URL masih memakai tag `latest` rolling, tetapi arsip dan binary memiliki SHA-256 yang dipatok. Jika upstream mengganti asset, fetch harus gagal karena hash tidak cocok; cache lokal yang valid dapat dipakai ulang. Untuk reproduksibilitas jangka panjang, arsip dependency yang cocok hash perlu disimpan sebagai artefak internal.

## Pemeriksaan statis yang dilakukan di Linux

- ZIP sumber dapat diuji dengan `unzip -t` tanpa error.
- Hash scrcpy-server dibandingkan dengan manifest dan cocok.
- Semua lima binary ADB/FFmpeg yang dibutuhkan dideklarasikan pada manifest dengan hash per file; file memang tidak ada di source ZIP karena diambil saat build.
- CLSID dan empat key cleanup dibandingkan dengan `native/vcam/src/dll_main.cpp`.
- Kebijakan uninstall hanya menyebut subkey spesifik IDCam dan tidak menargetkan HKCU.
- Inno Setup menjalankan cleanup sebelum tahap penghapusan dan membatalkan proses jika cleanup gagal.
- Pemeriksaan statis internal: 33/33 pemeriksaan struktur dan deklarasi lulus. Ini bukan pengganti menjalankan tes PowerShell atau kompilasi installer.

## Belum diverifikasi

Tidak ada klaim bahwa perubahan ini sudah lolos eksekusi PowerShell atau Windows. Hal berikut tetap harus dijalankan di Windows 10/11 x64:

- `powershell -ExecutionPolicy Bypass -File scripts\tests\Test-UninstallPolicy.ps1`
- `powershell -ExecutionPolicy Bypass -File scripts\tests\Test-Installer.ps1`
- `powershell -ExecutionPolicy Bypass -File scripts\tests\Test-VcamScripts.ps1`
- `powershell -ExecutionPolicy Bypass -File scripts\build-installer.ps1`
- Verifikasi output `artifacts\installer\output\IDCam-Setup.exe` dan dependency manifest.
- Install, upgrade, uninstall di VM Windows bersih, termasuk simulasi service gagal berhenti, registrasi path konflik, MF gagal unregister, DLL terkunci, dan retry uninstall.
- Verifikasi OBS/Macaron/registrasi kamera pihak ketiga tetap utuh.

**Kesimpulan:** beberapa kelemahan konkret pada uninstall, pembatasan registry, ACL installer, dan kompatibilitas fetch telah diperbaiki pada source package. Namun ZIP ini tetap bukan `IDCam-Setup.exe`, dan belum boleh dianggap rilis final sebelum skrip PowerShell, Inno Setup, serta siklus install/uninstall benar-benar dijalankan pada Windows.

## Perbaikan lanjutan: deteksi versi Inno Setup 7

Build di Windows menemukan bahwa `ISCC.exe` Inno Setup 7 berjalan, tetapi `VersionInfo.ProductVersion` pada executable terbaca `0.0.0.0`. Pemeriksaan versi di `scripts/build-installer.ps1` sebelumnya mengandalkan metadata tersebut sehingga salah menolak compiler. Script kini memvalidasi metadata bila valid, lalu memakai output `ISCC.exe --version` sebagai fallback jika metadata kosong/tidak valid/`0.0.0.0`. Versi yang berhasil dibaca tetap harus minimal 6.5.0. Perubahan ini memperbaiki deteksi versi; kompatibilitas kompilasi file `.iss` dengan Inno Setup 7 tetap harus dibuktikan oleh build Windows.
