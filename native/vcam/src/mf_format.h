// Tabel mode dan aturan ukuran untuk backend Media Foundation. Murni: tanpa Windows API, sehingga dapat diuji dengan g++.
// Tabel ini sengaja terpisah dari kFormats milik filter DirectShow agar perubahan satu backend tidak mengubah negosiasi backend lain.
#pragma once

#include <cstddef>
#include <cstdint>

namespace idcam::mf {

enum class Pixel
{
    Nv12,    // MFVideoFormat_NV12: bidang Y (w*h) diikuti bidang UV berselang-seling 2x2 (w*h/2), atas ke bawah, stride = w.
    Yuy2,    // MFVideoFormat_YUY2: Y0 U Y1 V, atas ke bawah, stride = w*2.
    Rgb32    // MFVideoFormat_RGB32: B G R X, atas ke bawah (stride positif), stride = w*4.
};

struct Mode
{
    Pixel pixel;
    int width;
    int height;
    int fps;
};

// Urutan = urutan preferensi (resolusi dan frame rate tertinggi lebih dulu). Entri pertama menjadi tipe media saat ini (default) pada stream
// descriptor: NV12 1920x1080 @ 60 FPS. Aplikasi yang hanya memakai tipe saat ini atau tipe pertama langsung mendapat 1080p60;
// mode lain tetap ditawarkan untuk klien yang memilih sendiri.
inline constexpr Mode kModes[] = {
    {Pixel::Nv12, 1920, 1080, 60}, {Pixel::Nv12, 1920, 1080, 30},
    {Pixel::Nv12, 1280, 720, 60},  {Pixel::Nv12, 1280, 720, 30},
    {Pixel::Nv12, 1440, 1080, 60}, {Pixel::Nv12, 1440, 1080, 30},
    {Pixel::Nv12, 960, 720, 60},   {Pixel::Nv12, 960, 720, 30},
    {Pixel::Nv12, 1080, 1080, 60}, {Pixel::Nv12, 1080, 1080, 30},
    {Pixel::Nv12, 720, 720, 60},   {Pixel::Nv12, 720, 720, 30},
    {Pixel::Nv12, 480, 480, 60},   {Pixel::Nv12, 480, 480, 30},
    {Pixel::Nv12, 640, 480, 60},   {Pixel::Nv12, 640, 480, 30},
    {Pixel::Nv12, 2400, 1080, 60}, {Pixel::Nv12, 2400, 1080, 30},
    {Pixel::Nv12, 2340, 1080, 60}, {Pixel::Nv12, 2340, 1080, 30},
    {Pixel::Nv12, 1600, 720, 60}, {Pixel::Nv12, 1600, 720, 30},
    {Pixel::Nv12, 1560, 720, 60}, {Pixel::Nv12, 1560, 720, 30},
    {Pixel::Yuy2, 1920, 1080, 60}, {Pixel::Yuy2, 1920, 1080, 30},
    {Pixel::Yuy2, 1280, 720, 60},  {Pixel::Yuy2, 1280, 720, 30},
    {Pixel::Yuy2, 1440, 1080, 60}, {Pixel::Yuy2, 1440, 1080, 30},
    {Pixel::Yuy2, 960, 720, 60},   {Pixel::Yuy2, 960, 720, 30},
    {Pixel::Yuy2, 1080, 1080, 60}, {Pixel::Yuy2, 1080, 1080, 30},
    {Pixel::Yuy2, 720, 720, 60},   {Pixel::Yuy2, 720, 720, 30},
    {Pixel::Yuy2, 480, 480, 60},   {Pixel::Yuy2, 480, 480, 30},
    {Pixel::Yuy2, 640, 480, 60},   {Pixel::Yuy2, 640, 480, 30},
    {Pixel::Yuy2, 2400, 1080, 60}, {Pixel::Yuy2, 2400, 1080, 30},
    {Pixel::Yuy2, 2340, 1080, 60}, {Pixel::Yuy2, 2340, 1080, 30},
    {Pixel::Yuy2, 1600, 720, 60}, {Pixel::Yuy2, 1600, 720, 30},
    {Pixel::Yuy2, 1560, 720, 60}, {Pixel::Yuy2, 1560, 720, 30},
    {Pixel::Rgb32, 1920, 1080, 60}, {Pixel::Rgb32, 1920, 1080, 30},
    {Pixel::Rgb32, 1280, 720, 60},  {Pixel::Rgb32, 1280, 720, 30},
    {Pixel::Rgb32, 1440, 1080, 60}, {Pixel::Rgb32, 1440, 1080, 30},
    {Pixel::Rgb32, 960, 720, 60},   {Pixel::Rgb32, 960, 720, 30},
    {Pixel::Rgb32, 1080, 1080, 60}, {Pixel::Rgb32, 1080, 1080, 30},
    {Pixel::Rgb32, 720, 720, 60},   {Pixel::Rgb32, 720, 720, 30},
    {Pixel::Rgb32, 480, 480, 60},   {Pixel::Rgb32, 480, 480, 30},
    {Pixel::Rgb32, 640, 480, 60},   {Pixel::Rgb32, 640, 480, 30},
    {Pixel::Rgb32, 2400, 1080, 60}, {Pixel::Rgb32, 2400, 1080, 30},
    {Pixel::Rgb32, 2340, 1080, 60}, {Pixel::Rgb32, 2340, 1080, 30},
    {Pixel::Rgb32, 1600, 720, 60}, {Pixel::Rgb32, 1600, 720, 30},
    {Pixel::Rgb32, 1560, 720, 60}, {Pixel::Rgb32, 1560, 720, 30},
};
inline constexpr int kModeCount = static_cast<int>(sizeof(kModes) / sizeof(kModes[0]));
inline constexpr int kDefaultMode = 0;

/// Stride baris pertama (byte) untuk bidang utama.
constexpr int Stride(Pixel pixel, int width)
{
    return pixel == Pixel::Nv12 ? width : (pixel == Pixel::Yuy2 ? width * 2 : width * 4);
}

/// Ukuran satu frame dalam byte. Lebar dan tinggi harus genap.
constexpr size_t FrameBytes(Pixel pixel, int width, int height)
{
    const size_t w = static_cast<size_t>(width);
    const size_t h = static_cast<size_t>(height);
    return pixel == Pixel::Nv12 ? w * h * 3 / 2 : (pixel == Pixel::Yuy2 ? w * h * 2 : w * h * 4);
}

/// Durasi satu frame dalam satuan 100 ns (satuan waktu Media Foundation).
constexpr int64_t FrameDurationHns(int fps) { return 10000000LL / fps; }

/// Mencari mode yang cocok dengan piksel, ukuran, dan frame rate (rasio num/den). -1 bila tidak ditawarkan.
/// Rasio harus tepat: 30/1 dan 60/1 diterima, 30000/1001 tidak.
inline int FindMode(Pixel pixel, int width, int height, uint32_t rateNumerator, uint32_t rateDenominator)
{
    if (rateDenominator == 0) return -1;
    for (int i = 0; i < kModeCount; i++)
    {
        const Mode& m = kModes[i];
        if (m.pixel != pixel || m.width != width || m.height != height) continue;
        if (static_cast<uint64_t>(rateNumerator) == static_cast<uint64_t>(m.fps) * rateDenominator) return i;
    }
    return -1;
}

inline constexpr const wchar_t* kFriendlyName = L"IDCam Camera (Media Foundation)";

}  // namespace idcam::mf
