using System.Text.RegularExpressions;
using Xunit;

namespace IDCam.VirtualCamera.Tests;

/// <summary>Angka protokol di C# harus sama persis dengan native/vcam/src/protocol.h; kalau tidak, filter membaca memori yang salah.</summary>
public class ProtocolTests
{
    private static readonly string Header = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "native", "protocol.h"));

    private static long Native(string name)
    {
        var match = Regex.Match(Header, $@"constexpr\s+\w+\s+{name}\s*=\s*([^;]+);");
        Assert.True(match.Success, $"{name} tidak ada di protocol.h");
        var text = match.Groups[1].Value.Trim().TrimEnd('u', 'U');
        return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToInt64(text[2..].TrimEnd('u', 'U'), 16) : long.Parse(text);
    }

    [Theory]
    [InlineData("kMagic", VirtualCameraProtocol.Magic)]
    [InlineData("kVersion", VirtualCameraProtocol.Version)]
    [InlineData("kSlotCount", VirtualCameraProtocol.SlotCount)]
    [InlineData("kHeaderSize", VirtualCameraProtocol.HeaderSize)]
    [InlineData("kMaxWidth", VirtualCameraProtocol.MaxWidth)]
    [InlineData("kMaxHeight", VirtualCameraProtocol.MaxHeight)]
    [InlineData("kOffMagic", VirtualCameraProtocol.OffMagic)]
    [InlineData("kOffVersion", VirtualCameraProtocol.OffVersion)]
    [InlineData("kOffSlotCount", VirtualCameraProtocol.OffSlotCount)]
    [InlineData("kOffSlotCapacity", VirtualCameraProtocol.OffSlotCapacity)]
    [InlineData("kOffHeaderSize", VirtualCameraProtocol.OffHeaderSize)]
    [InlineData("kOffWriterPid", VirtualCameraProtocol.OffWriterPid)]
    [InlineData("kOffActive", VirtualCameraProtocol.OffActive)]
    [InlineData("kOffHeartbeat", VirtualCameraProtocol.OffHeartbeat)]
    [InlineData("kOffFrameCounter", VirtualCameraProtocol.OffFrameCounter)]
    [InlineData("kOffLatestSlot", VirtualCameraProtocol.OffLatestSlot)]
    [InlineData("kOffFps", VirtualCameraProtocol.OffFps)]
    [InlineData("kOffDescriptors", VirtualCameraProtocol.OffDescriptors)]
    [InlineData("kDescriptorSize", VirtualCameraProtocol.DescriptorSize)]
    [InlineData("kDescSeq", VirtualCameraProtocol.DescSeq)]
    [InlineData("kDescWidth", VirtualCameraProtocol.DescWidth)]
    [InlineData("kDescHeight", VirtualCameraProtocol.DescHeight)]
    [InlineData("kDescStride", VirtualCameraProtocol.DescStride)]
    [InlineData("kDescTimestamp", VirtualCameraProtocol.DescTimestamp)]
    public void Constant_matches_the_native_header(string nativeName, long managedValue) => Assert.Equal(Native(nativeName), managedValue);

    [Fact]
    public void Shared_memory_name_matches_the_native_header()
        => Assert.Contains(VirtualCameraProtocol.SharedMemoryName.Replace(@"\", @"\\"), Header);

    [Fact]
    public void Protocol_uses_global_mapping_name_only()
    {
        Assert.StartsWith("Global\\", VirtualCameraProtocol.SharedMemoryName);
        Assert.DoesNotContain("kLocalSharedMemoryName", Header);
    }

    [Fact]
    public void Layout_fits_in_the_header_and_slot_capacity_is_one_4k_frame()
    {
        Assert.True(VirtualCameraProtocol.OffDescriptors + VirtualCameraProtocol.SlotCount * VirtualCameraProtocol.DescriptorSize <= VirtualCameraProtocol.HeaderSize);
        Assert.Equal(3840 * 2160 * 4, VirtualCameraProtocol.SlotCapacity);
        Assert.Equal(VirtualCameraProtocol.HeaderSize + (long)VirtualCameraProtocol.SlotCount * VirtualCameraProtocol.SlotCapacity, VirtualCameraProtocol.TotalSize);
    }
}
