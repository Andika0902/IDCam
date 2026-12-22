using IDCam.Streaming.Device;
using IDCam.Streaming.H264;
using Xunit;

namespace IDCam.Streaming.Tests;

public class AndroidDisplaySizeTests
{
    [Fact]
    public void Ukuran_override_diprioritaskan_dan_dinormalisasi_ke_lanskap()
    {
        var size = AndroidDisplaySize.Parse("Physical size: 1080x2400\r\nOverride size: 1080x2340\r\n");
        Assert.Equal(new VideoDimensions(2340, 1080), size);
        Assert.Equal("13:6", AndroidDisplaySize.Ratio(size!.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Physical size: 0x0")]
    [InlineData("Physical size: 1x99999")]
    public void Ukuran_tidak_valid_dikembalikan_sebagai_null(string text)
        => Assert.Null(AndroidDisplaySize.Parse(text));
}
