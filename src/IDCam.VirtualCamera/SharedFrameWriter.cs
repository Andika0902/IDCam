using System.ComponentModel;
using System.Runtime.InteropServices;

namespace IDCam.VirtualCamera;

/// <summary>
/// Penulis memori bersama. Membuka section Global milik broker yang dibaca filter DirectShow dan Media Foundation lintas sesi.
/// Seqlock tiga slot: penulis tidak pernah menunggu pembaca, pembaca membuang salinan yang tertimpa. Tidak aman dipanggil dari beberapa thread sekaligus.
/// </summary>
public sealed unsafe class SharedFrameWriter : IDisposable
{
    // Broker LocalSystem membuat mapping Global dan memberikan hak tulis kepada Interactive Users.
    // Aplikasi tidak membuat mapping sendiri dan tidak pernah fallback ke Local: Frame Server berada
    // di Session 0 sehingga mapping Local hanya menghasilkan kamera placeholder lintas sesi.
    private const uint FileMapReadWrite = 0x0006; // FILE_MAP_READ | FILE_MAP_WRITE

    private IntPtr _mapping;
    private byte* _base;
    private uint _next;
    private bool _disposed;
    private SharedFrameWriter(IntPtr mapping, byte* @base)
    {
        _mapping = mapping;
        _base = @base;
    }

    /// <summary>Membuka mapping Global milik broker, memvalidasi protokol, lalu menandai penulis aktif.</summary>
    public static SharedFrameWriter Create(int fps)
    {
        if (fps is < 1 or > 240) throw new ArgumentOutOfRangeException(nameof(fps));

        Mutex? writerMutex = null;
        bool ownsMutex = false;
        IntPtr mapping = IntPtr.Zero;
        IntPtr view = IntPtr.Zero;
        try
        {
            writerMutex = new Mutex(false, @"Global\IDCam.VirtualCamera.Writer.v2");
            ownsMutex = EnterMutex(writerMutex);
            if (!ownsMutex) throw new TimeoutException("Writer kamera virtual lain sedang mengubah mapping.");

            mapping = OpenFileMappingW(FileMapReadWrite, false, VirtualCameraProtocol.SharedMemoryName);
            if (mapping == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                throw new Win32Exception(error,
                    "Mapping Global milik IDCam Shared Memory Broker tidak tersedia atau akses ditolak. " +
                    "Pastikan service IDCamSharedMemoryBroker berjalan dan mapping v2 tervalidasi.");
            }

            view = MapViewOfFile(mapping, FileMapReadWrite, 0, 0,
                new UIntPtr((ulong)VirtualCameraProtocol.TotalSize));
            if (view == IntPtr.Zero)
            {
                var error = Marshal.GetLastWin32Error();
                throw new Win32Exception(error,
                    "Mapping Global broker ditemukan tetapi tidak dapat dipetakan dengan ukuran protokol IDCam v2.");
            }

            ValidateExistingHeader((byte*)view);
            var active = Volatile.Read(ref *((uint*)view + VirtualCameraProtocol.OffActive / 4));
            var ownerPid = Volatile.Read(ref *((uint*)view + VirtualCameraProtocol.OffWriterPid / 4));
            if (active == 1 && ownerPid != 0 && IsProcessAlive(ownerPid))
                throw new InvalidOperationException($"Shared memory masih dimiliki proses IDCam PID {ownerPid}.");

            // Mutex hanya melindungi proses klaim/initialisasi. Frame writer tunggal berjalan di satu
            // worker; mengambil named kernel Mutex pada setiap frame menambah syscall dan dapat
            // membuat producer tertahan oleh consumer yang tidak semestinya.
            var writer = new SharedFrameWriter(mapping, (byte*)view);
            writer.InitializeHeader(fps);
            writerMutex.ReleaseMutex();
            ownsMutex = false;
            writerMutex.Dispose();
            writerMutex = null;
            mapping = IntPtr.Zero;
            view = IntPtr.Zero;
            return writer;
        }
        finally
        {
            if (view != IntPtr.Zero) UnmapViewOfFile(view);
            if (mapping != IntPtr.Zero) CloseHandle(mapping);
            if (writerMutex is not null)
            {
                if (ownsMutex) writerMutex.ReleaseMutex();
                writerMutex.Dispose();
            }
        }
    }

    private static bool EnterMutex(Mutex mutex)
    {
        try { return mutex.WaitOne(TimeSpan.FromSeconds(2)); }
        catch (AbandonedMutexException)
        {
            System.Diagnostics.Trace.TraceWarning("Writer mutex ditinggalkan proses sebelumnya; pemilik header akan diperiksa.");
            return true;
        }
    }

    private static bool IsProcessAlive(uint processId)
    {
        if (processId == 0) return false;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(unchecked((int)processId));
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; } // tidak dapat membuktikan proses sudah mati: fail closed
    }

    private void EnsureOwnership()
    {
        if (Volatile.Read(ref *((uint*)(_base + VirtualCameraProtocol.OffActive))) != 1 ||
            Volatile.Read(ref *((uint*)(_base + VirtualCameraProtocol.OffWriterPid))) != (uint)Environment.ProcessId)
            throw new InvalidOperationException("Proses ini bukan pemilik aktif shared-memory writer.");
    }

    private static void ValidateExistingHeader(byte* view)
    {
        var magic = Volatile.Read(ref *(uint*)(view + VirtualCameraProtocol.OffMagic));
        var version = Volatile.Read(ref *(uint*)(view + VirtualCameraProtocol.OffVersion));
        var slots = Volatile.Read(ref *(uint*)(view + VirtualCameraProtocol.OffSlotCount));
        var capacity = Volatile.Read(ref *(uint*)(view + VirtualCameraProtocol.OffSlotCapacity));
        var headerSize = Volatile.Read(ref *(uint*)(view + VirtualCameraProtocol.OffHeaderSize));
        if (magic != VirtualCameraProtocol.Magic || version != VirtualCameraProtocol.Version ||
            slots != VirtualCameraProtocol.SlotCount || capacity != VirtualCameraProtocol.SlotCapacity ||
            headerSize != VirtualCameraProtocol.HeaderSize)
            throw new InvalidOperationException($"Shared memory existing tidak kompatibel; magic=0x{magic:X8}, version={version}, slots={slots}, capacity={capacity}, header={headerSize}. Mapping tidak ditimpa.");
    }

    private void InitializeHeader(int fps)
    {
        // Slot dan penghitung tidak direset: bila pembaca masih memegang bagian ini, urutan seqlock dan penghitung frame harus tetap naik.
        Store(VirtualCameraProtocol.OffVersion, VirtualCameraProtocol.Version);
        Store(VirtualCameraProtocol.OffSlotCount, VirtualCameraProtocol.SlotCount);
        Store(VirtualCameraProtocol.OffSlotCapacity, VirtualCameraProtocol.SlotCapacity);
        Store(VirtualCameraProtocol.OffHeaderSize, VirtualCameraProtocol.HeaderSize);
        Store(VirtualCameraProtocol.OffWriterPid, (uint)Environment.ProcessId);
        Store(VirtualCameraProtocol.OffFps, (uint)fps);
        Store(VirtualCameraProtocol.OffHeartbeat, (uint)Environment.TickCount64);
        _next = Load(VirtualCameraProtocol.OffLatestSlot) + 1;
        Store(VirtualCameraProtocol.OffMagic, VirtualCameraProtocol.Magic);   // magic terakhir: pembaca baru menerima blok setelah kepala lengkap
        Store(VirtualCameraProtocol.OffActive, 1);
    }

    /// <summary>Menulis satu frame BGRA (width*height*4 byte, baris berurutan tanpa padding) sebagai frame terbaru.</summary>
    public void Write(ReadOnlySpan<byte> bgra, int width, int height)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureOwnership();
        if (width < 2 || height < 2 || width > VirtualCameraProtocol.MaxWidth || height > VirtualCameraProtocol.MaxHeight)
            throw new ArgumentOutOfRangeException(nameof(width), "Ukuran frame di luar rentang protokol.");
        if (bgra.Length != width * height * 4) throw new ArgumentException("Panjang data tidak cocok dengan ukuran frame.", nameof(bgra));

        var slot = _next % VirtualCameraProtocol.SlotCount;
        _next++;
        var descriptor = VirtualCameraProtocol.OffDescriptors + (int)slot * VirtualCameraProtocol.DescriptorSize;

        var seq = Load(descriptor + VirtualCameraProtocol.DescSeq);
        // Jika penulis sebelumnya crash saat sequence ganjil, pertahankan penanda ganjil
        // selama pemulihan. Jangan membuatnya genap sebelum payload baru selesai ditulis.
        if ((seq & 1u) == 0) seq++;
        Store(descriptor + VirtualCameraProtocol.DescSeq, seq);       // ganjil: sedang ditulis
        Store(descriptor + VirtualCameraProtocol.DescWidth, (uint)width);
        Store(descriptor + VirtualCameraProtocol.DescHeight, (uint)height);
        Store(descriptor + VirtualCameraProtocol.DescStride, (uint)(width * 4));
        Store(descriptor + VirtualCameraProtocol.DescTimestamp, (uint)Environment.TickCount64);

        var destination = new Span<byte>(_base + VirtualCameraProtocol.HeaderSize + (long)slot * VirtualCameraProtocol.SlotCapacity, bgra.Length);
        bgra.CopyTo(destination);

        Store(descriptor + VirtualCameraProtocol.DescSeq, seq + 1);   // genap: utuh
        Store(VirtualCameraProtocol.OffLatestSlot, slot);
        Store(VirtualCameraProtocol.OffFrameCounter, Load(VirtualCameraProtocol.OffFrameCounter) + 1);
        Store(VirtualCameraProtocol.OffHeartbeat, (uint)Environment.TickCount64);
    }

    /// <summary>Menandai penulis masih hidup walau belum ada frame baru.</summary>
    public void Heartbeat()
    {
        if (_disposed) return;
        EnsureOwnership();
        Store(VirtualCameraProtocol.OffHeartbeat, (uint)Environment.TickCount64);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_base != null)
        {
            try
            {
                if (Volatile.Read(ref *((uint*)(_base + VirtualCameraProtocol.OffWriterPid))) == (uint)Environment.ProcessId)
                    Store(VirtualCameraProtocol.OffActive, 0);   // pembaca langsung menampilkan layar tunggu
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning("Tidak dapat menandai writer nonaktif saat dispose: {0}", ex.Message);
            }
        }
        UnmapViewOfFile((IntPtr)_base);
        CloseHandle(_mapping);
        _base = null;
        _mapping = IntPtr.Zero;
    }

    private uint Load(int offset) => Volatile.Read(ref *(uint*)(_base + offset));

    private void Store(int offset, uint value) => Volatile.Write(ref *(uint*)(_base + offset), value);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenFileMappingW(uint desiredAccess, bool inheritHandle, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr MapViewOfFile(IntPtr mapping, uint access, uint offsetHigh, uint offsetLow, UIntPtr bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UnmapViewOfFile(IntPtr address);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

}
