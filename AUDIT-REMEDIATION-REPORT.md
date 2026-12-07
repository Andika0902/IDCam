# IDCam — Audit dan Remediasi

Tanggal audit: 2026-12-03

## Ringkasan

- Sumber yang diaudit: arsip IDCam yang diunggah pada percakapan ini.
- Fokus: alur frame `decoder → Submit → SharedFrameWriter → Global shared memory → FrameReader → Media Foundation`.
- Perbaikan kode: Media Foundation sekarang mempertahankan frame lengkap terakhir selama grace period 2.000 ms ketika writer masih hidup. Slate/teks tunggu tetap ditampilkan bila writer berhenti/mati, atau bila tidak ada frame baru sampai grace period habis.
- Tidak ada antrean frame tambahan dan tidak ada perubahan pada protokol shared-memory v2.
- Binary Windows lama sengaja tidak disertakan pada arsip hasil remediasi. Binary harus dibangun ulang dari sumber yang sudah diperbaiki sebelum dipasang.

## Temuan utama

### 1. Placeholder dapat muncul saat stream hanya mengalami jeda sementara

`native/vcam/src/mf_renderer.h` sebelumnya menghapus `have_frame_` segera setelah umur frame melewati `FrameReader::StaleThresholdMs()`. Untuk writer nominal 60 FPS, batas minimum stale adalah 250 ms. Akibatnya, bila decoder/producer mengalami jeda singkat sementara heartbeat writer masih hidup, Media Foundation langsung mengganti frame dengan slate “Menunggu kamera dari IDCam”.

Perbaikan:
- Frame stale tidak langsung dibuang.
- Frame terakhir yang sudah berhasil dibaca tetap digunakan selama 2.000 ms tambahan.
- Penghitung `staleEvents` naik sekali per episode stale.
- Frame baru mengakhiri episode stale dan langsung mengganti frame lama.
- Jika writer mati/tidak lagi aktif, feed tetap ditutup dan slate tetap digunakan.
- Jika tidak ada frame baru setelah grace period, slate tetap muncul sebagai fallback.

### 2. Negosiasi 30 FPS bukan bukti bahwa mode 60 FPS tidak tersedia

Sumber MF mengiklankan mode NV12, YUY2, dan RGB32 pada 1080p/720p/480p, masing-masing 30 dan 60 FPS. Default descriptor adalah NV12 1920×1080@60. Hasil Webcam Test yang menunjukkan RGB dan 30 FPS hanya menunjukkan mode yang dipakai oleh sesi aplikasi tersebut; belum membuktikan bahwa semua klien memilih mode 30 FPS atau bahwa pipeline sumber selalu 30 FPS. Baris log `Start memilih mode ...` dan statistik `[IDCam MF] ... terkirim ... frame unik ...` tetap diperlukan untuk membedakan negosiasi klien dari batas producer.

### 3. Target latensi <2 ms belum dapat dinyatakan tercapai

Kode memiliki pengukuran jitter jadwal MF dan statistik FPS producer/writer, tetapi tidak mengukur seluruh latensi antar-tahap dengan satu clock yang konsisten. Karena itu audit ini tidak mengklaim latensi end-to-end <2 ms. Target tersebut perlu diukur terpisah pada PC Windows dengan QPC/Stopwatch timestamp di titik Submit, selesai tulis shared memory, selesai salin FrameReader, dan Deliver MF.

## Pemeriksaan konsistensi

- Protokol shared memory C# dan native diperiksa: versi 2, 3 slot, header 4096 byte, kapasitas slot, offset descriptor 64, dan ukuran descriptor 32 konsisten.
- Mode MF 30/60 FPS dan default 1080p60 diperiksa.
- Alur writer menggunakan satu worker, inbox/work buffer, dan latest-frame-wins. Saat producer lebih cepat dari writer, frame lama dapat ditimpa secara sengaja agar antrean/latensi tidak tumbuh.
- Pembaca memverifikasi sequence slot sebelum dan sesudah salin; frame yang tertimpa ditolak, bukan disajikan sebagai frame utuh.
- Service broker membuat mapping Global dan memvalidasi header v2 sebelum service dinyatakan siap.

## Perubahan file

1. `native/vcam/src/mf_renderer.h`
   - Tambah grace period stale 2.000 ms.
   - Pertahankan frame terakhir yang utuh selama jeda singkat.
   - Slate tetap muncul jika writer mati atau jeda melewati grace period.

2. `native/vcam/tests/mf_tests.cpp`
   - Perbarui pengujian freshness.
   - Uji bahwa frame terakhir tetap live selama jeda singkat, stale event tidak dihitung berulang, slate muncul setelah grace period, dan frame baru langsung pulih.

## Build dan test yang berhasil dijalankan

Lingkungan audit ini adalah Linux x64, bukan Windows. Build yang tersedia:

- CMake Release, target native portable: berhasil.
- `native_tests`: 194 pemeriksaan, 0 gagal.
- `mf_tests`: 1.178 pemeriksaan, 0 gagal.
- CTest: 2/2 test lulus.
- Build Debug dengan AddressSanitizer + UndefinedBehaviorSanitizer: berhasil.
- CTest sanitizer: 2/2 test lulus.
- Build tambahan dengan `-Wall -Wextra -Wpedantic -Wconversion -Wsign-conversion`: berhasil; muncul warning konversi signed/unsigned di beberapa perhitungan indeks/ukuran lama, bukan error build.

## Belum dapat diverifikasi di lingkungan ini

- `dotnet restore/build/test` seluruh solution .NET 10.
- Build MSVC x64/x86 untuk DirectShow dan Media Foundation COM DLL.
- Selftest COM/Media Foundation di Windows.
- Pemasangan Windows Service, registrasi DirectShow/MF, dan pengujian nyata di OBS/browser/Windows Camera.

Alasannya: lingkungan ini tidak memiliki .NET SDK, PowerShell, MSVC, Windows SDK, atau Windows Frame Server. Test native portable tidak menggantikan pengujian Windows tersebut.

## Cara build dan menerapkan pada Windows

Jangan jalankan `apply-release.ps1` langsung dari arsip sumber ini. Binary Windows lama sengaja dihilangkan agar tidak tertukar dengan kode yang sudah diperbaiki.

Di PowerShell pada Windows, dari folder hasil ekstrak `IDCam`:

```powershell
Set-Location "C:\path\ke\IDCam"
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force

# Tutup OBS, browser, Discord, Windows Camera, dan aplikasi lain yang sedang memakai kamera IDCam.
.\scripts\build-release.ps1
```

Jika build dan seluruh test Windows berhasil, paket siap pasang dibuat di:

```text
artifacts\release\package
```

Kemudian buka PowerShell sebagai Administrator pada folder paket tersebut dan jalankan:

```powershell
Set-Location ".\artifacts\release\package"
.\scripts\apply-release.ps1
```

Setelah pemasangan, jalankan IDCam, mulai streaming, lalu lakukan probe MF:

```powershell
& "C:\Program Files\IDCam\vcam\x64\idcam_mfcam_ctl.exe" probe
```

Jangan menganggap pemasangan atau probe berhasil sebelum output Windows menunjukkan hasilnya.
