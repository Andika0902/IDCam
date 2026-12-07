# IDCam Media Foundation — Audit & Remediasi (2 Desember 2026)

## Cakupan

Pemeriksaan dan perubahan dilakukan pada source tree dari `IDCam-mf-backend.zip`. Backend DirectShow inti dipertahankan; beberapa bagian protokol pembukaan shared-memory disesuaikan agar kedua backend dapat mencoba namespace lintas sesi.

## Perbaikan yang diterapkan

1. **Pemulihan seqlock** — `SharedFrameWriter.cs`, `mf_tests.cpp`, `native_tests.cpp`, dan `mfcam_selftest.cpp` mempertahankan sequence ganjil selama payload ditulis dan baru menerbitkan sequence genap setelah payload utuh. Ditambahkan regresi untuk sequence tertinggal ganjil.
2. **Model pull Media Foundation** — `MfStream::Run()` tidak lagi mengirim frame periodik tanpa permintaan. `RequestSample()` menaruh token FIFO, dan satu `MEMediaSample` hanya diterbitkan untuk setiap request. Request saat PAUSED tetap diantrikan hingga stream RUNNING.
3. **Buffer sampel** — ukuran frame divalidasi, kapasitas buffer diperiksa, hasil `Unlock()` dan `SetCurrentLength()` diperiksa, token dipasang dengan HRESULT yang diperiksa, dan kesalahan asinkron dikirim sebagai `MEError`.
4. **Thread stream** — pembuatan waitable timer/event yang tidak diperlukan dihilangkan. Thread menunggu request menggunakan condition variable, sehingga tidak bergantung pada hak membuat timer resolusi tinggi di proses Frame Server.
5. **Shared memory lintas sesi** — C# mencoba `Global\\IDCam.VirtualCamera.Frames.v2`, mencoba mengaktifkan `SeCreateGlobalPrivilege`, memberi ACL baca untuk LocalService, lalu fallback ke `Local\\...` agar DirectShow tetap kompatibel. DirectShow dan MF reader mencoba Global terlebih dahulu lalu Local. `VirtualCameraService` mencatat warning jika hanya Local yang berhasil dibuat.
6. **Enumerasi nama kamera** — `FindIdCam()` menerima nama dasar dan suffix resmi `Windows Virtual Camera` yang ditambahkan `MFCreateVirtualCamera`; sebelumnya perbandingan nama harus identik sehingga kamera yang sudah terdaftar berpotensi salah dilaporkan tidak terlihat.
7. **Kategori perangkat** — pembuatan kamera menggunakan kategori default platform (`categories=nullptr`, `categoryCount=0`) sehingga perangkat didaftarkan pada kategori kamera/video/capture standar.
8. **Rollback instalasi** — kegagalan verifikasi mencoba menghapus kamera. Registrasi COM hanya dilepas jika penghapusan kamera berhasil; bila tidak, COM dipertahankan agar perangkat tidak menjadi yatim. Kegagalan `MFStartup` setelah registrasi juga membatalkan registrasi COM.
9. **Selftest** — `mfcam_selftest` kini memanggil `RequestSample()` pertama dan meminta sampel berikutnya setelah menerima setiap sampel, sesuai kontrak pull Media Foundation.
11. **Diagnostik Windows** — ditambahkan `scripts/diagnose-mfcam.ps1` untuk mengumpulkan status/probe, versi Windows, perangkat PnP, dan event log Frame Server/Camera.
12. **Kompilasi tes portabel** — `<cstdlib>` ditambahkan pada `mf_tests.cpp` agar `std::abs` terdeklarasi secara standar.

## Pengujian yang benar-benar dijalankan

Lingkungan: Linux x86_64, GCC 14.2.0, CMake; tidak tersedia `dotnet`, PowerShell, MSVC, atau Windows SDK.

```bash
cmake -S native/vcam -B /tmp/idcam-mf-build-final -DIDCAM_VCAM_TESTS=ON -DCMAKE_BUILD_TYPE=Release
cmake --build /tmp/idcam-mf-build-final --parallel 2
ctest --test-dir /tmp/idcam-mf-build-final --output-on-failure
/tmp/idcam-mf-build-final/native_tests
/tmp/idcam-mf-build-final/mf_tests
```

Hasil:
- CMake configure: berhasil.
- Build portable targets: berhasil.
- CTest: **2/2 lulus**.
- `native_tests`: **192 pemeriksaan, 0 gagal**.
- `mf_tests`: **891 pemeriksaan, 0 gagal**.
- Race stress pada run ini: 32.419 frame utuh, 0 ditolak karena tertimpa, 0 frame campuran (jumlah dapat berubah antar-run).

## Belum dapat diuji / batasan tersisa

1. **Build native Windows belum dijalankan.** `mf_source.cpp`, `mf_dll.cpp`, `mfcam_ctl.cpp`, `mfcam_selftest.cpp`, serta C# belum dapat dikompilasi di lingkungan ini. Diperlukan Windows 11 + Visual Studio 2022 C++ workload + Windows SDK 10.0.22000 atau lebih baru.
2. **Global mapping memerlukan privilege.** Jika proses IDCam tidak memiliki `SeCreateGlobalPrivilege`, penulis fallback ke Local agar DirectShow tetap berjalan. Dalam kondisi itu, Frame Server di sesi lain tidak akan dapat membaca frame ponsel dan MF dapat menampilkan slate. Log warning baru akan menyebutkan kondisi ini. Jalankan IDCam elevated untuk menguji; jika kebijakan tidak memberikan privilege, solusi final adalah broker/service elevated yang membuat mapping Global dan memberikan ACL tulis terbatas kepada proses IDCam.
3. **Frame Server dan aplikasi nyata belum diverifikasi.** `idcam_mfcam_ctl install` harus berhasil, lalu `status` dan `probe` harus lulus. Jalankan IDCam bersamaan untuk memastikan frame ponsel (bukan slate) diterima. Setelah itu uji aplikasi Kamera Windows, Chrome/Edge, Teams, Zoom, dan Discord.
4. **Probe memakai `IMFSourceReader::ReadSample` sinkron.** Deadline loop tidak dapat memotong pemanggilan sinkron yang macet; jika probe hang, hentikan proses dan periksa event log Frame Server. Penggantian ke callback asynchronous masih pekerjaan tersisa.
5. **Integrasi UI belum otomatis.** Pemasangan MF masih melalui `scripts\\register-mfcam.ps1 -Apply` sebagai Administrator. Tombol pemasangan driver pada UI belum mengelola backend MF.

## Kesimpulan

Bug model pull, matching nama kamera, kategori perangkat, validasi buffer, pemulihan seqlock, dan jalur percobaan Global shared memory telah diperbaiki pada source. Tes portabel lulus. **Belum boleh disebut kamera Windows sudah berfungsi** sampai source Windows berhasil dibangun, `idcam_mfcam_ctl selftest` dan `probe` lulus di Windows 11, dan aplikasi Kamera Windows benar-benar menampilkan frame ponsel. Paket ini adalah source hasil remediasi untuk validasi Windows, bukan binary rilis terverifikasi.


## Remediasi broker lintas sesi (3 Desember 2026)

Perubahan source lanjutan pada paket `IDCam-mf-backend-remediated(2).zip`:

1. Ditambahkan project `src/IDCam.SharedMemoryBroker`, Windows Service self-contained yang berjalan sebagai `LocalSystem` dan mempertahankan `Global\\IDCam.VirtualCamera.Frames.v2`.
2. ACL broker memberi `Interactive Users` read/write, `LocalService` read, serta sandbox/AppContainer read-only. Tujuannya agar WPF pada Session 4 dapat menulis dan FrameServer LocalService pada Session 0 dapat membaca.
3. `SharedFrameWriter` kini mencoba membuka mapping Global milik broker terlebih dahulu, lalu mencoba membuat Global sendiri. Fallback Local tetap ada untuk DirectShow pada mesin tanpa broker.
4. Pemeriksaan `AdjustTokenPrivileges` kini memeriksa hasil API dan `ERROR_NOT_ALL_ASSIGNED`, serta mencatat detail kegagalan.
5. `register-mfcam.ps1 -Apply` memastikan broker dipasang sebelum kamera MF.
6. `mf_feed_win.h` mengeluarkan diagnostik `OutputDebugStringW` saat open/map/protocol gagal dan saat mapping berhasil dibuka.
7. Alur `FramePipeline` dan backend DirectShow tidak diubah.

### Pengujian paket ini

- Build CMake core portable dan CTest dijalankan kembali pada lingkungan Linux: **2/2 test lulus**.
- Build .NET broker/C# dan build native Windows belum dijalankan karena lingkungan ini bukan Windows dan tidak memiliki Windows SDK/MSVC. Service installation dan live Media Foundation masih harus divalidasi pada Windows 11.


## Audit lanjutan: Streaming Quality dan shared memory v2 (3 Desember 2026)

### Perubahan source yang diterapkan pada paket ini

- `AppSettings` tidak lagi memiliki `VirtualCameraResolution` / `VirtualCameraFrameRate`; `VirtualCameraEnabled` tetap dipertahankan.
- `SettingsViewModel` dan halaman Virtual Camera tidak lagi menyediakan pilihan resolusi/FPS. Halaman tetap menyediakan enable/disable dan pengelolaan driver.
- `CameraViewModel` membangun ukuran dan FPS Virtual Camera dari `StreamResolution` / `DefaultFrameRate` yang sama dengan permintaan streaming. Decoder preview meminta lebar sumber sesuai Streaming Quality aktif.
- JSON lama yang masih mengandung dua properti kualitas Virtual Camera dapat dibaca karena properti tak dikenal diabaikan oleh `System.Text.Json`; pengujian regresi ditambahkan.
- Shared memory dinaikkan menjadi protokol v2, kapasitas slot 3840×2160 BGRA, nama object `Frames.v2`. C# writer, broker, dan native header diselaraskan. Perubahan kapasitas memerlukan mapping v2 baru; mapping lama tidak boleh ditimpa.
- `SharedFrameWriter` memakai named mutex global dengan timeout 2 detik, menangani abandoned mutex, dan memvalidasi header mapping existing sebelum menulis. Mapping existing yang magic/version/slot/capacity/header-size-nya tidak cocok ditolak.
- DirectShow `FrameSource` dan MF `MappingFeed` kini memeriksa `WriterAlive` serta kesegaran frame sebelum memilih mapping. Bila Global belum sehat, Local dapat dipilih; saat Local sedang dipakai, keduanya memeriksa ulang Global secara berkala dan mempromosikannya tanpa menyalin dari mapping yang tidak aktif. Kegagalan MF open/map/protocol dicatat dengan deduplikasi/rate limit.
- ACE AppContainer eksplisit dihapus dari ACL writer dan broker; `LocalService` tetap memiliki read access. Broker masih memakai ACE Interactive Users read/write untuk writer aplikasi, sehingga belum memenuhi pembatasan ke SID proses/logon tertentu.
- Streaming frame-rate validator menerima 24, 30, dan 60 FPS.

### Pengujian yang dijalankan dalam sesi audit ini

- Baseline sebelum perubahan: CMake Debug configure/build berhasil; CTest **2/2 lulus**.
- .NET SDK tidak tersedia pada environment ini (`dotnet` tidak ditemukan); seluruh solution build dan unit tests C# belum dapat dijalankan.
- Environment ini Linux, bukan Windows; MSVC, Windows SDK, PowerShell, Media Foundation, DirectShow, COM registration, service ACL runtime, OBS, dan Windows Camera tidak tersedia.

### Masalah kritis yang masih terbuka — jangan anggap remediasi total

1. `native/vcam/src/mf_format.h` masih memakai daftar media type statis dan tipe pertama 1080p60. DirectShow `kFormats` juga statis. Negosiasi ulang saat consumer sudah tersambung belum diimplementasikan/diuji; source dimensions berubah, tetapi format yang sudah dipilih consumer dapat tetap berbeda.
2. Pengujian failover Global/Local baru berupa logika source dan C++ portable freshness tests; perpindahan mapping antarproses Windows nyata belum diuji.
3. Broker masih memberi `Interactive Users` hak read/write. Named mutex mencegah konflik antar-instance IDCam yang patuh, tetapi tidak membatasi proses interaktif tak tepercaya. ACL per-logon-SID atau IPC writer broker diperlukan untuk jaminan least-privilege yang kuat.
4. Native DirectShow/MF format tables, media type events, `IAMStreamConfig`, `SetCurrentMediaType`, sample timestamps/durations, dan graph rebuild belum diremediasi dalam paket ini.
5. Uji runtime Windows, dua instance, ACL lintas sesi, mapping stale/restart, dan pergantian kualitas saat OBS/Windows Camera sedang memakai device belum dilakukan.

**Kesimpulan:** Perubahan C# untuk menghilangkan kualitas Virtual Camera ganda dan penyelarasan kapasitas/protokol shared memory sudah diterapkan pada source. Namun target utama renegosiasi otomatis end-to-end Media Foundation + DirectShow belum terpenuhi. Paket ini harus diperlakukan sebagai remediasi parsial untuk diuji lanjut, bukan rilis final yang dinyatakan siap produksi.

### Perbandingan kode lama dan pengganti

| Area | Sebelumnya | Pengganti yang diterapkan | Dampak / batas |
|---|---|---|---|
| Sumber kualitas | `new VirtualCameraOptions(w, h, _vcamFrameRate, ...)` dengan `_vcamResolution` / `_vcamFrameRate` terpisah | `new VirtualCameraOptions(w, h, _frameRate, ...)` dengan `w/h = _resolution.ToSize()` | Kualitas yang diminta berasal dari Streaming Quality. Saat perubahan kualitas disimpan ketika stream aktif, sesi stream dihentikan dan dimulai ulang memakai pilihan baru. |
| Pengaturan | `AppSettings.VirtualCameraResolution` dan `VirtualCameraFrameRate`; dua ComboBox di halaman Virtual Camera | Properti/enum/validator/binding kualitas virtual dihapus; halaman hanya menyisakan enable dan driver | JSON lama tetap terbaca; properti lama tidak dikenal diabaikan. Schema dinaikkan ke 3. |
| Batas frame | `MaxWidth=1920`, `MaxHeight=1080`, slot 8.294.400 byte | `3840 × 2160`, slot 33.177.600 byte, tiga slot | Perubahan breaking dibungkus sebagai protokol/nama mapping v2. Kapasitas total sekitar 99,5 MB. |
| Mapping existing | Writer menginisialisasi header tanpa validasi menyeluruh | Ukuran view diminta sebesar ukuran protokol; magic/version/slot/capacity/header size divalidasi sebelum dipakai | Mapping tak kompatibel ditolak, bukan ditimpa. |
| Single writer | Tidak ada kepemilikan antarproses | Named mutex v2 melindungi operasi; `WriterPid` + `Active` menjaga pemilik sesi; PID mati dapat dipulihkan setelah abandoned mutex | Implementasi C# belum diuji pada Windows dua proses. |
| Global/Local reader | Mapping pertama yang berhasil dibuka dipakai terus | Reader mensyaratkan writer aktif dan frame terbaru segar; Local yang sedang dipakai memeriksa Global berkala dan mempromosikannya bila sehat | Source code diperbaiki; pengujian Windows lintas sesi masih diperlukan. |
| Logging MF | Gagal Open/Map berulang dikirim terus ke Debug Output | Deduplication dan rate limit 5 detik per sebab/nama mapping | Perlu verifikasi runtime DebugView. |
| ACL | AppContainer ACE eksplisit pada writer/broker | ACE AppContainer eksplisit dihapus; LocalService tetap read-only | Broker masih memberi Interactive Users read/write untuk writer; belum least-privilege per SID proses. |

### Daftar file source yang diubah

- `src/IDCam.Core/Settings/AppSettings.cs`
- `src/IDCam.Core/Settings/Enums.cs`
- `src/IDCam.Core/Settings/SettingsValidator.cs`
- `src/IDCam.App/ViewModels/SettingsViewModel.cs`
- `src/IDCam.App/ViewModels/CameraViewModel.cs`
- `src/IDCam.App/Views/Settings/VirtualCameraPage.xaml`
- `src/IDCam.App/Localization/Strings.Id.cs`
- `src/IDCam.App/Localization/Strings.En.cs`
- `src/IDCam.VirtualCamera/VirtualCameraProtocol.cs`
- `src/IDCam.VirtualCamera/SharedFrameWriter.cs`
- `src/IDCam.VirtualCamera/VirtualCameraService.cs`
- `src/IDCam.SharedMemoryBroker/Program.cs`
- `native/vcam/src/protocol.h`
- `native/vcam/src/frame_reader.h`
- `native/vcam/src/frame_source.h`
- `native/vcam/src/mf_feed_win.h`
- `native/vcam/src/mf_renderer.h`
- `native/vcam/src/vcam_filter.cpp`
- `native/vcam/tools/vcam_diag.cpp`
- `native/vcam/tests/native_tests.cpp`
- `native/vcam/tests/mf_tests.cpp`
- `tests/IDCam.Core.Tests/VirtualCameraSettingsTests.cs`
- `tests/IDCam.VirtualCamera.Tests/ProtocolTests.cs`
- `scripts/install-shared-memory-broker.ps1`
- `docs/08-kamera-virtual.md`
- `docs/09-media-foundation.md`
- `docs/SHARED-MEMORY-BROKER.md`
- `docs/REMEDIATION-1080p60.md`
- `AUDIT-REMEDIATION-STATUS.md`

### Hasil verifikasi akhir yang tersedia

- Release + `-Wall -Wextra -Wpedantic`: build portable targets berhasil, CTest **2/2 lulus**; `native_tests` **194 pemeriksaan** dan `mf_tests` **1174 pemeriksaan**, tanpa kegagalan.
- Debug + AddressSanitizer + UndefinedBehaviorSanitizer + warning flags: build portable targets berhasil, CTest **2/2 lulus**.
- Tidak ada peringatan compiler yang tampil pada build portable yang dijalankan.
- `.NET` belum dibuild/test karena `dotnet`, `csc`, dan `msbuild` tidak tersedia. Native Windows source (`frame_source.h`, `mf_feed_win.h`, DirectShow COM, MF COM) tidak dikompilasi karena Windows SDK/MSVC tidak tersedia.

**Peringatan rilis:** walaupun perubahan source dan tes portable ini dikemas, target wajib pengguna — media type aktif MF/DirectShow otomatis renegosiasi mengikuti Streaming Quality saat device sudah dipakai — masih belum terpenuhi. Jangan gunakan laporan ini sebagai klaim bahwa Virtual Camera 1440p/4K atau live format switching sudah berfungsi.

## Audit performa P0–P2 (3 Desember 2026)

### Source changes tambahan

1. **P0 konfigurasi output:** menambahkan assertion regresi bahwa default aplikasi adalah `P1080` (1920×1080) @ 60 FPS. Default `kDefaultMode` Media Foundation dan urutan pertama DirectShow juga 1920×1080 @ 60 FPS; dokumentasi MF diperbaiki agar tidak lagi menyebut 720p30.
2. **P0 FPS aktual:** `VirtualCameraService` kini mengukur FPS frame yang masuk ke `Submit` dan FPS frame yang benar-benar ditulis ke shared memory, dilaporkan tiap sekitar 5 detik.
3. **P1 backpressure MF:** batas antrean token turun dari 32 menjadi 8 (sekitar 133 ms pada 60 FPS). Request saat penuh ditolak dengan `MF_E_NOTACCEPTING`; token yang sudah diterima tetap FIFO.
4. **P1 freshness:** `FrameReader` tetap menggunakan timestamp frame slot untuk stale detection, sedangkan heartbeat hanya untuk status writer. DirectShow menampilkan umur frame pada log.
5. **P1 diagnosis DirectShow:** log per 5 detik kini menyertakan scope mapping Global/Local, frame counter, umur frame, dan delta hasil `FrameReader::Read()` (Updated/Unchanged/Torn/NoFrame).
6. **P1 timing MF:** log MF menambahkan jitter deadline rata-rata/maksimum. High-resolution waitable timer yang sudah ada tetap dipakai, dengan fallback timer biasa dan spin terbatas.
7. **P2 buffer MF:** dievaluasi dan sengaja tidak dipool dengan buffer custom karena consumer dapat menahan sample setelah event dikirim. Reuse sebelum sample dilepas akan merusak frame in-flight; allocator MF resmi diperlukan untuk implementasi aman.
8. **P2 konversi warna:** jalur SSE2 BGRA→NV12 yang sudah ada dipertahankan; tes membandingkannya dengan referensi skalar.
9. **P2 FrameComposer:** peta scaling horizontal dan vertikal kini di-cache untuk ukuran sumber/tujuan yang sama; jalur ukuran sama/no-transform tetap menulis langsung.
10. **P2 FFmpeg:** hardware acceleration ditambahkan sebagai opt-in melalui `IDCAM_FFMPEG_HWACCEL=auto`; default software tidak berubah. Ditambahkan `tools/benchmark-ffmpeg.ps1` untuk membandingkan kedua jalur pada input H.264 yang sama.

Rincian keputusan dan batas ada di `docs/P0-P2-PERFORMANCE-REMEDIATION.md`.

### Pengujian tambahan

- Release CMake rebuild + CTest: **2/2 lulus**; `native_tests` **194 pemeriksaan**, `mf_tests` **1175 pemeriksaan**, 0 gagal.
- Debug CMake dengan `-Wall -Wextra -Wpedantic`, AddressSanitizer dan UndefinedBehaviorSanitizer: **2/2 lulus**, 0 gagal.
- `dotnet`, PowerShell, MSVC, Windows SDK dan runtime Windows tidak tersedia di lingkungan ini. Karena itu perubahan C# dan Windows-only COM/MF/DirectShow belum dibangun atau dijalankan di Windows; benchmark FFmpeg hardware juga belum dijalankan pada GPU target.
