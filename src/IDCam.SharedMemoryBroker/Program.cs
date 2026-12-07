using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using IDCam.VirtualCamera;

if (!OperatingSystem.IsWindows())
    throw new PlatformNotSupportedException("IDCam Shared Memory Broker hanya berjalan pada Windows.");

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "IDCamSharedMemoryBroker");
builder.Services.AddHostedService<MappingLifetime>();
await builder.Build().RunAsync();

// IHostedService sengaja dipakai, bukan BackgroundService: StartAsync harus selesai membuat,
// menginisialisasi, dan memvalidasi mapping sebelum Windows Service dianggap siap.
internal sealed class MappingLifetime : IHostedService, IDisposable
{
    private const string MappingName = VirtualCameraProtocol.SharedMemoryName;

    // SYSTEM/Admin penuh; Interactive Users baca-tulis; LocalService baca-saja.
    private const string Sddl =
        "D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGW;;;IU)(A;;GR;;;LS)S:(ML;;NW;;;LW)";

    private const uint PageReadWrite = 0x04;
    private const uint FileMapAllAccess = 0x000F001F;
    private const uint DaclSecurityInformation = 0x00000004;
    private const int SeKernelObject = 6;

    private const int HeaderSize = VirtualCameraProtocol.HeaderSize;
    private const int SlotCount = VirtualCameraProtocol.SlotCount;
    private const int SlotCapacity = VirtualCameraProtocol.SlotCapacity;
    private const long TotalSize = VirtualCameraProtocol.TotalSize;

    private const uint Magic = VirtualCameraProtocol.Magic;
    private const uint Version = VirtualCameraProtocol.Version;

    private readonly ILogger<MappingLifetime> _logger;
    private IntPtr _mapping;
    private IntPtr _view;

    public MappingLifetime(ILogger<MappingLifetime> logger) => _logger = logger;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CreateMapping();
        _logger.LogInformation(
            "READY: Global mapping tervalidasi dan tersedia: {Name}; ukuran {Size} byte; PID {Pid}.",
            MappingName, TotalSize, Environment.ProcessId);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        ReleaseMapping();
        _logger.LogInformation("Global mapping broker dihentikan.");
        return Task.CompletedTask;
    }

    public void Dispose() => ReleaseMapping();

    private unsafe void CreateMapping()
    {
        IntPtr descriptor = IntPtr.Zero;

        try
        {
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
                    Sddl, 1, out descriptor, out _))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(),
                    "Gagal membuat security descriptor broker.");
            }

            var attributes = new SecurityAttributes
            {
                Length = (uint)Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor,
                InheritHandle = 0
            };

            ulong size = (ulong)TotalSize;

            Marshal.SetLastPInvokeError(0);
            _mapping = CreateFileMappingW(
                new IntPtr(-1),
                ref attributes,
                PageReadWrite,
                (uint)(size >> 32),
                (uint)size,
                MappingName);

            if (_mapping == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(),
                    "Gagal membuat atau membuka Global shared memory.");

            int createError = Marshal.GetLastWin32Error();
            bool existed = createError == 183;

            // CreateFileMapping tidak mengganti DACL jika objek sudah ada.
            // Terapkan DACL eksplisit pada objek mapping yang sedang dibuka.
            if (!GetSecurityDescriptorDacl(
                    descriptor, out bool daclPresent,
                    out IntPtr dacl, out _)
                || !daclPresent || dacl == IntPtr.Zero)
            {
                throw new InvalidOperationException(
                    "DACL broker tidak tersedia pada security descriptor.");
            }

            uint securityResult = SetSecurityInfo(
                _mapping,
                SeKernelObject,
                DaclSecurityInformation,
                IntPtr.Zero,
                IntPtr.Zero,
                dacl,
                IntPtr.Zero);

            if (securityResult != 0)
                throw new Win32Exception((int)securityResult,
                    "Gagal menerapkan DACL pada Global mapping.");

            // Minta ukuran tepat sesuai protokol. Mapping yang terlalu kecil
            // harus gagal dibuka, bukan dipakai dengan panjang yang tidak valid.
            _view = MapViewOfFile(
                _mapping,
                FileMapAllAccess,
                0,
                0,
                new UIntPtr((ulong)TotalSize));

            if (_view == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(),
                    "Mapping tidak dapat dipetakan dengan ukuran protokol IDCam.");

            if (existed)
            {
                ValidateExistingHeader();
                _logger.LogInformation(
                    "Mapping sebelumnya ditemukan; DACL diperbarui dan header protokol tervalidasi.");
            }
            else
            {
                InitializeNewHeader();
                _logger.LogInformation("Mapping Global baru berhasil dibuat.");
            }
        }
        catch
        {
            ReleaseMapping();
            throw;
        }
        finally
        {
            if (descriptor != IntPtr.Zero)
                LocalFree(descriptor);
        }
    }

    private unsafe void InitializeNewHeader()
    {
        var header = new Span<byte>((void*)_view, HeaderSize);
        header.Clear();

        Write32(header, 4, Version);
        Write32(header, 8, SlotCount);
        Write32(header, 12, SlotCapacity);
        Write32(header, 16, HeaderSize);

        // Magic diterbitkan paling akhir.
        Write32(header, 0, Magic);
    }

    private void ValidateExistingHeader()
    {
        uint magic = Read32(0);
        uint version = Read32(4);
        uint slots = Read32(8);
        uint capacity = Read32(12);
        uint headerSize = Read32(16);

        if (magic != Magic ||
            version != Version ||
            slots != SlotCount ||
            capacity != SlotCapacity ||
            headerSize != HeaderSize)
        {
            throw new InvalidOperationException(
                $"Global mapping lama tidak kompatibel. " +
                $"Magic=0x{magic:X8}, Version={version}, Slots={slots}, " +
                $"Capacity={capacity}, HeaderSize={headerSize}. " +
                "Broker dihentikan agar mapping yang tidak valid tidak digunakan.");
        }
    }

    private uint Read32(int offset) =>
        unchecked((uint)Marshal.ReadInt32(_view, offset));

    private static void Write32(Span<byte> bytes, int offset, uint value) =>
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(
            bytes.Slice(offset, 4), value);

    private void ReleaseMapping()
    {
        if (_view != IntPtr.Zero)
        {
            UnmapViewOfFile(_view);
            _view = IntPtr.Zero;
        }

        if (_mapping != IntPtr.Zero)
        {
            CloseHandle(_mapping);
            _mapping = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public uint Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileMappingW(
        IntPtr file, ref SecurityAttributes attributes,
        uint protect, uint sizeHigh, uint sizeLow, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr MapViewOfFile(
        IntPtr mapping, uint access, uint offsetHigh,
        uint offsetLow, UIntPtr bytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UnmapViewOfFile(IntPtr address);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string sddl, uint revision, out IntPtr descriptor, out uint size);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetSecurityDescriptorDacl(
        IntPtr securityDescriptor, out bool daclPresent,
        out IntPtr dacl, out bool daclDefaulted);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint SetSecurityInfo(
        IntPtr handle, int objectType, uint securityInfo,
        IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);
}