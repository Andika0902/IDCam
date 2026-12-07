# Audit & Remediation — 3 Desember 2026

## Sumber dan metode

- Sumber: `IDCam(1).zip` yang diunggah pada percakapan ini.
- Audit dilakukan pada source tree hasil ekstraksi, bukan pada instalasi Windows pengguna.
- CMake portable tests dibangun ulang dari source pada Linux x86_64 menggunakan GCC 14.2.0.
- Lingkungan audit tidak menyediakan .NET SDK, PowerShell, MSVC, Windows SDK, Media Foundation, DirectShow, COM registry, atau Windows Service Control Manager.

## Hasil yang benar-benar dijalankan

Perintah:

```bash
cmake -S native/vcam -B /mnt/data/idcam-portable-build \
  -DIDCAM_VCAM_TESTS=ON -DCMAKE_BUILD_TYPE=Release
cmake --build /mnt/data/idcam-portable-build --parallel 2
ctest --test-dir /mnt/data/idcam-portable-build --output-on-failure
```

Hasil:
- CMake configure: berhasil.
- Build target portabel: berhasil.
- CTest: 2/2 lulus.
- `native_tests`: 194 pemeriksaan, 0 gagal.
- `mf_tests`: 1.175 pemeriksaan, 0 gagal.

Tes ini hanya mencakup kode C++ portabel. Tes tersebut bukan bukti bahwa DLL Windows, COM, Frame Server, atau kamera Android live telah berfungsi.

## Perbaikan pipeline yang diterapkan

### `scripts/build-vcam.ps1`

- Build dilakukan di direktori sementara unik (tidak memakai `native/vcam/build` bawaan ZIP yang CMakeCache-nya menunjuk ke path Windows lama), lalu hasil ditaruh ke staging; `native/vcam/dist` baru diganti setelah seluruh target yang diminta berhasil.
- Hasil lama tetap dipertahankan jika konfigurasi/build gagal sebelum commit.
- Build x86 yang diminta sekarang menggagalkan pipeline jika gagal, bukan hanya memberi warning dan membiarkan exit code sukses.
- Ditambahkan `-RequireMediaFoundation` untuk memastikan DLL dan control tool MF x64 benar-benar tersedia pada pipeline rilis.
- `-SkipX86` tetap tersedia untuk build yang memang hanya membutuhkan x64.

### `scripts/install-shared-memory-broker.ps1`

- Ditambahkan parameter `-PublishedDirectory` agar installer dapat memasang hasil publish self-contained yang sudah dibangun, tanpa membangun ulang broker saat pemasangan.

### `scripts/register-mfcam.ps1`

- Jika folder `broker-publish` tersedia di root paket rilis, script meneruskan folder tersebut ke installer broker.
- Jika tidak tersedia (misalnya pemasangan dari source tree), alur lama tetap membangun broker dari project source.

### `scripts/build-release.ps1`

- Ditambahkan pipeline Windows Release: build native, restore, build solution, test solution, publish WPF app, publish broker, susun paket, buat manifest SHA-256, dan arsip ZIP.
- Pipeline mewajibkan MF x64. x86 dapat dilewati hanya dengan `-SkipX86`.
- Script ini menghasilkan paket ZIP, bukan MSI.

## Temuan yang masih terbuka

1. **Belum ada proyek MSI/WiX di ZIP sumber.** Karena itu tidak ada MSI yang bisa dibangun dari paket ini. Pipeline baru menghasilkan ZIP deployment.
2. **Build .NET belum dijalankan.** Lingkungan audit tidak memiliki `dotnet`; `IDCam.App`, `IDCam.VirtualCamera`, broker, dan seluruh xUnit tests belum dikompilasi/dijalankan pada audit ini.
3. **Build native Windows belum dijalankan.** DLL DirectShow/MF dan control tools dalam ZIP adalah artefak bawaan ZIP, bukan hasil build ulang dalam audit ini.
4. **Apply/install belum dilakukan.** Lingkungan audit tidak terhubung ke Windows pengguna dan tidak dapat mengubah `C:\Program Files`, service, COM registry, atau Frame Server.
5. **Broker ACL masih luas.** `Program.cs` memberi `Interactive Users` hak read/write pada Global mapping. Ini memungkinkan proses interaktif lain di mesin yang sama mengakses mapping; belum mencapai least-privilege per-logon SID.
6. **Renegosiasi format MF/DirectShow dan perubahan kualitas ketika consumer aktif** masih dinyatakan belum selesai/terverifikasi dalam dokumen status sumber.
7. **Validasi end-to-end** tetap harus mencakup `idcam_mfcam_ctl selftest`, `status`, `probe`, frame ponsel aktual, Windows Camera, dan aplikasi konsumen seperti Discord/OBS.

## Batas klaim

Paket ini adalah source yang pipeline build-nya telah diperbaiki dan tes C++ portabelnya lulus. Paket ini belum boleh disebut sebagai rilis Windows yang telah dibangun, di-apply, atau di-install.


## Remediasi lanjutan — broker readiness dan fail-closed

Audit lanjutan atas gejala runtime (service `RUNNING`, tetapi `Global\IDCam.VirtualCamera.Frames.v2` tidak dapat dibuka dari sesi interaktif) menemukan bahwa alur sebelumnya memiliki dua kelemahan:

1. Broker membuat mapping dari `BackgroundService.ExecuteAsync`; status service yang dilihat operator tidak disertai pemeriksaan mapping/header dari sesi interaktif.
2. `SharedFrameWriter` mencoba membuat mapping Global sendiri, lalu fallback ke `Local\...v2` jika gagal. Ini memungkinkan producer menulis ke mapping yang tidak dapat dibaca Frame Server di Session 0 sementara aplikasi tetap melaporkan virtual camera `Active`.

Perubahan yang diterapkan pada source: `MappingLifetime` kini membuat mapping secara sinkron pada `IHostedService.StartAsync`, sehingga startup service gagal bila mapping tidak siap; installer menghentikan service sebelum menimpa executable, lalu membuka dan memvalidasi mapping/header dari sesi interaktif; `SharedFrameWriter` hanya membuka mapping Global broker dan tidak membuat/fallback ke mapping Local; ditambahkan `scripts/apply-release.ps1` untuk menyalin aplikasi ke Program Files, memasang broker, mendaftarkan DirectShow, dan memasang Media Foundation pada Windows 11+.

**Batas verifikasi:** perubahan source telah diterapkan ke arsip ini. Lingkungan ini tidak memiliki .NET SDK, PowerShell, MSVC, Windows SDK, atau Windows Service Control Manager. Karena itu build .NET, build native Windows, penerapan ke `C:\Program Files`, registrasi COM, dan pengujian live Windows Camera/OBS/Discord belum dijalankan. Jalankan `scripts\build-release.ps1` pada Windows 11 dengan toolchain proyek; setelah ZIP rilis dibuat, jalankan `scripts\apply-release.ps1` dari paket rilis sebagai Administrator.


## Verifikasi setelah patch lanjutan

- CMake configure/build pada Linux x86_64: berhasil.
- `ctest`: 2/2 test suite lulus.
- `native_tests`: 194 pemeriksaan, 0 gagal.
- `mf_tests`: 1.175 pemeriksaan, 0 gagal.
- .NET build/test dan native Windows build tetap belum dapat dijalankan di lingkungan ini karena .NET SDK, PowerShell, MSVC, dan Windows SDK tidak tersedia.
- Media Foundation install sekarang mendukung `--defer-probe` untuk registrasi awal tanpa mengklaim frame aktual telah diuji; setelah IDCam streaming, `idcam_mfcam_ctl.exe probe` tetap wajib untuk verifikasi frame lintas sesi.
