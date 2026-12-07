// Jam frame untuk sumber Media Foundation. Murni (tanpa Windows API): waktu dimasukkan oleh pemanggil.
//
// Aturan:
//  - Cap waktu sampel = awal + n * 1e7 / fps (dihitung dari indeks n, bukan dijumlahkan), jadi tidak ada drift pembulatan:
//    jumlah durasi 'fps' frame berturut-turut tepat 10.000.000 satuan (1 detik).
//  - Cap waktu naik tegas (strictly monotonic). Durasi sampel = selisih ke cap frame berikutnya.
//  - Bila thread pengirim terlambat lebih dari 2 frame (mis. proses dibekukan), indeks dilompatkan ke waktu sekarang dan jumlah frame yang
//    dilewati dilaporkan, sehingga cap waktu mengikuti waktu nyata dan tidak ada ledakan frame menumpuk.
#pragma once

#include <cstdint>

namespace idcam::mf {

class FrameClock
{
public:
    struct Tick
    {
        int64_t time;        // cap waktu sampel (100 ns)
        int64_t duration;    // durasi sampel (100 ns)
        uint32_t dropped;    // frame yang dilewati sebelum tick ini karena keterlambatan
    };

    void Reset(int64_t nowHns, int fps)
    {
        start_ = nowHns;
        fps_ = fps < 1 ? 1 : fps;
        index_ = 0;
    }

    /// Saat (100 ns) frame berikutnya jatuh tempo.
    int64_t DueTime() const { return start_ + At(index_); }

    /// Sisa waktu tunggu sampai frame berikutnya jatuh tempo (0 bila sudah lewat).
    int64_t WaitHns(int64_t nowHns) const
    {
        const int64_t d = DueTime() - nowHns;
        return d > 0 ? d : 0;
    }

    /// Mengambil frame berikutnya. Panggil saat sudah jatuh tempo (atau lebih).
    Tick Take(int64_t nowHns)
    {
        uint32_t dropped = 0;
        const int64_t frame = At(1);
        if (nowHns - DueTime() > 2 * frame)
        {
            const uint64_t elapsed = static_cast<uint64_t>(nowHns - start_);
            const uint64_t target = elapsed * static_cast<uint64_t>(fps_) / 10000000ull;
            if (target > index_)
            {
                dropped = static_cast<uint32_t>(target - index_);
                index_ = target;
            }
        }
        Tick t{start_ + At(index_), At(index_ + 1) - At(index_), dropped};
        index_++;
        return t;
    }

    uint64_t Index() const { return index_; }
    int Fps() const { return fps_; }

private:
    int64_t At(uint64_t n) const { return static_cast<int64_t>(n * 10000000ull / static_cast<uint64_t>(fps_)); }

    int64_t start_ = 0;
    int fps_ = 30;
    uint64_t index_ = 0;
};

}  // namespace idcam::mf
