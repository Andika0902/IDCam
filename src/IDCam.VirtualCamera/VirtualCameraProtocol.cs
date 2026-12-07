namespace IDCam.VirtualCamera;

/// <summary>
/// Protokol memori bersama dengan filter DirectShow (native/vcam/src/protocol.h). Kedua berkas HARUS sama; tes memeriksa angka-angkanya.
/// Hanya nilai 32 bit yang dibaca/ditulis secara atomik (lihat komentar di protocol.h).
/// </summary>
public static class VirtualCameraProtocol
{
    public const string SharedMemoryName = @"Global\IDCam.VirtualCamera.Frames.v2";
    public const uint Magic = 0x56434449;   // bytes 49 44 43 56 = "IDCV"
    public const uint Version = 2;
    public const int SlotCount = 3;
    public const int HeaderSize = 4096;
    public const int MaxWidth = 3840;
    public const int MaxHeight = 2160;
    public const int SlotCapacity = MaxWidth * MaxHeight * 4;
    public const long TotalSize = HeaderSize + (long)SlotCount * SlotCapacity;

    public const int OffMagic = 0;
    public const int OffVersion = 4;
    public const int OffSlotCount = 8;
    public const int OffSlotCapacity = 12;
    public const int OffHeaderSize = 16;
    public const int OffWriterPid = 24;
    public const int OffActive = 28;
    public const int OffHeartbeat = 32;
    public const int OffFrameCounter = 36;
    public const int OffLatestSlot = 40;
    public const int OffFps = 44;
    public const int OffDescriptors = 64;
    public const int DescriptorSize = 32;
    public const int DescSeq = 0;
    public const int DescWidth = 4;
    public const int DescHeight = 8;
    public const int DescStride = 12;
    public const int DescTimestamp = 16;
}
