# Remediasi metadata debug PE untuk rilis IDCam

Tanggal: 4 Desember 2026

## Temuan
Pemeriksaan `IDCam.dll` hasil build Windows sebelumnya menemukan path PDB absolut pada CodeView debug record `RSDS`:
`C:\Users\Andika09\Downloads\IDCam-INSTALLER-REMEDIATED-SOURCE-v2\IDCam\src\IDCam.App\obj\Release\net10.0-windows\win-x64\IDCam.pdb`.

File `IDCam.pdb` yang kemudian diunggah (47,132 byte) tidak mengandung `C:\Users\Andika09` dalam byte ASCII maupun UTF-16LE. Ini konsisten dengan temuan bahwa path tersimpan pada PE debug directory milik DLL, bukan di dalam file PDB yang diperiksa.

## Perubahan source
1. `Directory.Build.props`: konfigurasi Release menetapkan `DebugType=none` dan `DebugSymbols=false`.
2. `scripts/build-release.ps1`: build solution dan publish aplikasi/broker meneruskan kedua properti tersebut secara eksplisit.
3. `scripts/build-installer.ps1`: validasi staging memeriksa file teks serta binary IDCam (`IDCam*.dll`, `IDCam*.exe`, `idcam_*.dll`, `idcam_*.exe`, dan `IDCam*.pdb`) dalam ASCII dan UTF-16LE. Path drive absolut yang mengarah ke `\Users\` akan menggagalkan staging.

## Batas verifikasi
ZIP hasil patch telah lolos pemeriksaan integritas arsip dan pemeriksaan statis atas perubahan. Lingkungan ini bukan Windows dan tidak menjalankan MSBuild Windows, PowerShell Windows, native MSVC, atau Inno Setup. Karena itu belum dapat dipastikan bahwa build Windows baru sudah bebas RSDS/path, seluruh tes masih lulus, atau `IDCam-Setup.exe` berhasil dibuat. Semua itu harus diverifikasi dengan menjalankan pipeline pada Windows.
