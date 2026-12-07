# Verifikasi "implementasi lama gagal, baru lulus"

Lingkungan tempat perbaikan ini ditulis tidak punya .NET SDK, jadi tes BELUM pernah dijalankan. Untuk membuktikannya di mesin Windows Anda:

1. `dotnet test .\IDCam.slnx -c Debug` pada kode baru: semua tes harus lulus.
2. Salin `src/IDCam.Streaming/Processing/FramePipeline.cs` ke cadangan, timpa dengan `verification/legacy/FramePipeline.legacy.cs`, lalu
   `dotnet test tests/IDCam.Streaming.Tests --filter FramePipelineRaceTests`. Yang diharapkan GAGAL pada logika lama:
   - `Jalur_langsung_gambar_dari_sebelum_Reset_tidak_diserahkan_sesudah_Reset_kembali` (gambar 1 diserahkan setelah Reset)
   - `Dispose_melaporkan_shutdown_tidak_bersih_...` (lama: ctor timeout diabaikan dan `lock(_deliver){}` menunggu tanpa batas selama keluaran tersangkut, jadi tes menggantung atau gagal)
   Tes `Jalur_pemrosesan_...` dan `Reset_tidak_membuang_...` adalah penjaga regresi: logika lama sudah benar untuk keduanya (generasi diperiksa di `_deliver`).
3. Hal sama untuk `verification/legacy/PreviewCore.legacy.cs` -> `src/IDCam.App/Preview/PreviewCore.cs`, filter `PreviewCoreTests`. Yang diharapkan GAGAL:
   `Clear_lalu_OnFrame_lalu_Flush_lama_lalu_Flush_baru_...`, `Flush_lama_tidak_mengubah_status_jadwal_...`, `Clear_yang_terlambat_tidak_menghapus_...`,
   `Flush_kedua_tanpa_gambar_baru_...` (lama menggambar buffer basi).
4. FilterViewModel, DeviceConnectionService, StreamMetrics: cacat lama dibuktikan dengan membaca git diff terhadap IDCam-updated.zip (logika lama tidak punya
   versi/Task/loop kandidat/kunci), karena tes memakai API baru (`FlushAsync`, `Backlog`, `SlicesFed`) yang tidak ada di kode lama.
   `Disconnect_Wifi_bila_adb_gagal_tetapi_perangkat_sudah_hilang_dianggap_sukses` dan `Endpoint_pertama_gagal_...` dapat dijalankan pada kode lama
   (hanya memakai API publik) dan diharapkan gagal di sana.
