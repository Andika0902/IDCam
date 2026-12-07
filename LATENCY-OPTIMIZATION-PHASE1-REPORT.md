# IDCam — Latency Optimization Phase 1
Tanggal: 6 Desember 2026

## 1. Ringkasan kondisi awal

Arsip sumber lolos pemeriksaan integritas ZIP dan diekstrak. Inventaris awal berisi 327 entri, termasuk 224 file kode/proyek/konfigurasi/dokumentasi. Struktur mencakup aplikasi WPF .NET 10, ADB/scrcpy, FFmpeg decoder, pipeline BGRA, Virtual Camera C#, Shared Memory Broker, backend native DirectShow dan Media Foundation, serta unit tests.

Arsitektur yang ditemukan sudah menerapkan beberapa mekanisme latency-aware:
- FramePipeline memakai jalur langsung saat filter/zoom identitas, dan satu-slot latest-frame-wins saat pemrosesan diperlukan.
- PreviewCore memiliki producer/pending/render buffer dan paling banyak satu flush UI tertunda.
- VirtualCameraService memiliki worker khusus, staging buffer, inbox satu-slot, dan latest-frame-wins.
- SharedFrameWriter menulis shared memory melalui satu worker dan mempertahankan protokol yang sudah ada.
- FFmpeg software decoding menjadi default; hardware acceleration hanya opt-in melalui `IDCAM_FFMPEG_HWACCEL=auto`.

## 2. Temuan bottleneck

| File/Komponen | Masalah/temuan | Status bukti | Dampak | Perbaikan / tindak lanjut | Prioritas |
|---|---|---|---|---|---|
| `CameraViewModel.OnPipelineFrame` | Preview dipanggil lalu Virtual Camera secara sinkron dalam callback yang sama | Terbukti dari source | Waktu copy/submit kedua konsumen dijumlahkan pada thread pemanggil; keduanya belum terisolasi secara waktu | Perlu desain fan-out dengan ownership/ref-counted frame lease atau inbox independen; tidak diubah pada fase ini karena memerlukan perubahan ownership lintas komponen dan tes lifecycle | Tinggi |
| `PreviewCore.OnFrame` | Salinan BGRA dilakukan pada producer thread sebelum swap singkat | Terbukti dari source | UI tidak memblokir producer, tetapi producer tetap membayar satu full-frame copy | Dipertahankan karena ownership buffer aman dan lock pendek | Sedang |
| `VirtualCameraService.Submit` | Salinan BGRA dilakukan sinkron ke staging; `_submitLock` menserialkan producer | Terbukti dari source | Callback pemanggil menanggung biaya copy; waktu tunggu lock sebelumnya tidak terukur | Ditambahkan pengukuran lock wait, copy, replaced frame dan worker duration | Tinggi |
| `VirtualCameraService.Run` | Worker mengambil satu inbox terbaru; frame pending dapat ditimpa | Terbukti dari source | Backlog dibatasi, tetapi jumlah frame yang diganti sebelumnya tidak terekspos | Ditambahkan counter `ReplacedFrames` dan `PendingFrames` | Sedang |
| `FramePipeline.Submit` | Jalur menerima span tanpa validasi dimensi/panjang buffer pada batas API | Terbukti dari source | Buffer tidak konsisten dapat mencapai jalur output atau worker | Ditambahkan validasi dan penghitung dropped | Tinggi |
| `FramePipeline.Run` | Exception pemrosesan ditangkap agar worker tetap hidup, tetapi sebelumnya tidak terlihat | Terbukti dari source | Kegagalan frame dapat tersembunyi dari diagnosis | Ditambahkan `ProcessingFailures` dan Trace error | Sedang |
| `FfmpegProcessDecoder` | stdout dibaca per ukuran frame dengan `ReadExactlyAsync`; satu buffer frame dipakai ulang | Terbukti dari source | Kontrak sederhana dan bounded; callback sinkron dapat menahan pembaca stdout | Perlu profiling dengan sumber Android real sebelum mengubah model callback | Tinggi |
| FFmpeg args | `-flags low_delay`, `-probesize 32768`, `-analyzeduration 0`, `-fps_mode passthrough`; tidak menggunakan `-fflags nobuffer` | Terbukti dari source dan komentar implementasi | Menghindari CFR duplication/buffering tambahan; perubahan sembarang berisiko merusak frame output | Dipertahankan | Sedang |
| Streaming Quality | Request streaming membawa resolution/FPS; ViewModel membangun opsi Virtual Camera dari pilihan yang sama | Terbukti dari source | Konfigurasi sumber tunggal sudah sebagian diterapkan; resolusi aktual decoder dapat berbeda bila device menolak mode | Perlu uji runtime ponsel + negosiasi format client MF/DirectShow | Tinggi |
| Native frame conversion | Ada konversi BGRA→NV12/YUY2/RGB dan operasi scale/compose | Terbukti dari source | Potensi biaya konversi per frame, tetapi belum terbukti dominan | Belum diubah tanpa profiler Windows | Sedang |
| MF/DirectShow | Native portable core dapat dites di Linux; COM/Frame Server/DirectShow bergantung Windows | Terbukti dari struktur proyek | Kompatibilitas runtime tidak bisa disimpulkan dari tes portabel | Build dan probe Windows wajib dilakukan pengguna | Tinggi |

### Dugaan yang memerlukan runtime

1. FPS 28–30 pada target 60 dapat berasal dari batas sensor/camera2, scrcpy capture, USB/Wi-Fi transport, decoder throughput, callback BGRA copy, aplikasi konsumen, atau negosiasi format output. Source code saja tidak menentukan penyebab aktual.
2. Hardware decode belum tentu lebih cepat setelah transfer GPU→CPU dan konversi BGRA.
3. Shared-memory writer dapat menjadi bottleneck bila `writer avg/max` mendekati atau melampaui interval frame (16,67 ms pada 60 FPS).
4. End-to-end latency tidak dapat diukur dari durasi fungsi internal saja. Timestamp Android dan Windows perlu disinkronkan atau menggunakan metode visual/loopback yang tervalidasi.

## 3. Perbaikan yang diimplementasikan

### FramePipeline
- Validasi `width`, `height`, dan panjang BGRA di batas `Submit`.
- Frame dengan ukuran tidak valid ditolak dan dihitung sebagai dropped.
- Kegagalan pemrosesan kini dihitung melalui `ProcessingFailures` dan dicatat melalui `Trace.TraceError`; worker tetap hidup untuk frame berikutnya.

### VirtualCameraService
- Menambahkan snapshot `VirtualCameraMetricsSnapshot`.
- Mencatat total submitted, replaced, written, writer failures, dan pending frame.
- Mencatat rata-rata dan maksimum waktu tunggu `_submitLock`.
- Mencatat rata-rata waktu copy BGRA ke staging.
- Mencatat rata-rata dan maksimum waktu kerja writer (termasuk compose/write atau heartbeat).
- Log periodik lima detik kini menyertakan `replaced`, `pending`, lock wait, copy, serta writer duration.
- Tidak mengubah protokol shared memory, ukuran header, ABI native, atau semantics single-writer.
- Tidak menambah antrean frame.

## 4. File yang diubah

1. `src/IDCam.Streaming/Processing/FramePipeline.cs`
2. `src/IDCam.VirtualCamera/VirtualCameraService.cs`
3. `tests/IDCam.Streaming.Tests/FramePipelineRobustnessTests.cs`
4. `tests/IDCam.VirtualCamera.Tests/VirtualCameraServiceTests.cs`

## 5. Penjelasan teknis

FramePipeline tetap mempertahankan jalur identitas tanpa pemrosesan dan mekanisme latest-frame-wins. Validasi input mencegah dimensi/span yang tidak cocok memasuki callback. Kegagalan pemrosesan tidak menghentikan worker, tetapi sekarang mempunyai counter dan jejak diagnostik.

VirtualCameraService tetap menyalin span sumber ke buffer staging milik producer sebelum mempublikasikannya melalui swap di bawah `_frameLock`. Worker tetap satu-satunya penulis shared memory. Counter `ReplacedFrames` hanya bertambah ketika inbox masih berisi frame yang belum diambil worker saat frame baru dipublikasikan.

Durasi yang ditambahkan merupakan durasi internal terukur dengan `Stopwatch`; bukan end-to-end latency. Snapshot menggunakan agregat rata-rata/maksimum, belum p50/p95/p99.

## 6. Hasil build

| Target | Hasil |
|---|---|
| CMake native portable Release | Berhasil |
| `native_tests` Release | 195 pemeriksaan, 0 gagal |
| `mf_tests` Release | 1.178 pemeriksaan, 0 gagal |
| CTest Release | 2/2 lulus |
| CMake Debug + AddressSanitizer + UndefinedBehaviorSanitizer | Berhasil |
| CTest sanitizer | 2/2 lulus |
| CMake dengan `-Wall -Wextra -Wpedantic -Wconversion -Wsign-conversion` | Berhasil dengan warning konversi signed/unsigned lama |

Warning konversi berada pada kalkulasi ukuran/indeks di `native/vcam/src/frame_ops.cpp`, `mf_convert.cpp`, `mf_renderer.h`, `mf_timing.h`, dan kode tes. Tidak ada warning tersebut yang menyebabkan build gagal; belum diubah karena memerlukan audit batas input dan perubahan aritmetika yang terpisah.

## 7. Hasil unit/integration test

Pengujian C++ portabel dijalankan ulang dari source:
- `native_tests`: 195 pemeriksaan, 0 gagal.
- `mf_tests`: 1.178 pemeriksaan, 0 gagal.
- Release CTest: 2/2 lulus.
- ASan/UBSan CTest: 2/2 lulus.

Tes C# baru ditambahkan untuk:
- menolak frame dengan dimensi/panjang buffer tidak valid;
- memeriksa snapshot metrik Virtual Camera awal.

**Tes C# tersebut belum dijalankan.** Lingkungan ini tidak memiliki `dotnet`, C# compiler, MSBuild, PowerShell, MSVC, atau Windows SDK.

## 8. Benchmark sebelum/sesudah

Tidak ada angka benchmark Android/Windows sebelum atau sesudah yang dapat dinyatakan. Tidak ada perangkat Android live, sesi scrcpy aktif, Windows Frame Server, OBS, atau aplikasi kamera Windows pada lingkungan build ini. Karena itu tidak ada klaim peningkatan FPS atau pengurangan milidetik.

FFmpeg ada di lingkungan Linux, tetapi benchmark A/B software/hardware yang relevan terhadap pipeline IDCam Windows tidak dilakukan. Hardware acceleration tetap opt-in.

## 9. Pengujian yang belum dapat dilakukan

- `dotnet restore`, `dotnet build`, dan `dotnet test` untuk seluruh `IDCam.slnx`.
- Build MSVC x64/x86 untuk DirectShow dan Media Foundation COM DLL.
- Windows Service, broker Global mapping, ACL, COM registration, MF Frame Server, dan DirectShow registration.
- `idcam_mfcam_ctl selftest/status/probe` dan uji aplikasi Windows (OBS, browser, Windows Camera).
- USB dan Wi-Fi Android live, scrcpy negotiation, Camera2 mode, 1080p60 source, serta FFmpeg software-vs-hardware A/B.
- FPS source/decoded/preview/VCam writer dan end-to-end latency pada perangkat nyata.

## 10. Risiko/masalah tersisa

1. Preview dan Virtual Camera masih dipanggil berurutan dari `CameraViewModel.OnPipelineFrame`. Pemisahan konsumen yang benar membutuhkan desain frame ownership bersama dan tes race/lifecycle yang menyeluruh.
2. Metrik p50/p95/p99 belum ditambahkan; snapshot VCam saat ini menyediakan agregat rata-rata/maksimum dan counter.
3. Metrik timestamp end-to-end belum tersedia. Tidak ada timestamp sumber Android yang dipropagasikan ke frame BGRA.
4. Perubahan C# belum dapat dikompilasi di lingkungan ini.
5. Streaming Quality sudah mengalirkan resolusi/FPS ke stream dan opsi Virtual Camera, tetapi negosiasi format aktual di MF/DirectShow perlu diuji pada Windows dengan consumer aktif.
6. Belum ada bukti runtime apakah 1080p60 dapat dipertahankan oleh perangkat Android, koneksi, decoder, dan aplikasi konsumen.

## 11. Langkah build/test di Windows

Dari PowerShell di folder hasil ekstrak:

```powershell
Set-Location "C:\\path\\ke\\IDCam"

dotnet --info
dotnet clean .\\IDCam.slnx -c Release
dotnet restore .\\IDCam.slnx
dotnet build .\\IDCam.slnx -c Release --no-restore
dotnet test .\\IDCam.slnx -c Release --no-build
```

Native portable tests (Visual Studio Developer PowerShell atau terminal dengan CMake + compiler C++):

```powershell
cmake -S .\\native\\vcam -B .\\artifacts\\vcam-tests -DIDCAM_VCAM_TESTS=ON -DCMAKE_BUILD_TYPE=Release
cmake --build .\\artifacts\\vcam-tests --config Release --parallel
ctest --test-dir .\\artifacts\\vcam-tests -C Release --output-on-failure
```

Untuk pipeline rilis Windows setelah build/test lulus:

```powershell
.\\scripts\\build-release.ps1
```

Jangan pasang binary lama dari paket sumber. Build ulang DLL native di Windows terlebih dahulu. Untuk diagnosis Media Foundation gunakan `idcam_mfcam_ctl.exe` yang dihasilkan pipeline Windows, kemudian uji aplikasi konsumen dengan mode format/FPS yang dinegosiasikan.

## 12. Status fase

Phase 1 menghasilkan audit source, dua perbaikan defensif/diagnostik, dan hasil tes native portabel. Phase 1 **belum dapat dinyatakan selesai sepenuhnya** karena build/test .NET dan native Windows serta pengukuran Android→Windows end-to-end belum dilakukan. Perbaikan fan-out independen Preview/Virtual Camera ditahan sampai ownership frame dan lifecycle dapat diuji pada toolchain .NET/Windows.
