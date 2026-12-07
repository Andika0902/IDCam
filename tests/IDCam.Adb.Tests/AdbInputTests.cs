using IDCam.Adb;
using Xunit;

namespace IDCam.Adb.Tests;

public class AdbInputTests
{
    [Theory]
    [InlineData("192.168.1.20:5555", "192.168.1.20", 5555)]
    [InlineData(" 10.0.0.5:37123 ", "10.0.0.5", 37123)]
    [InlineData("[fe80::1]:5555", "fe80::1", 5555)]
    public void Valid_endpoints_with_port(string text, string host, int port)
    {
        Assert.True(AdbEndpoint.TryParse(text, out var ep));
        Assert.Equal(host, ep.Address.ToString());
        Assert.Equal(port, ep.Port);
    }

    [Theory]
    [InlineData("192.168.1.20")]
    [InlineData("192.168.1.20:")]
    [InlineData("[fe80::1]")]
    public void The_port_is_mandatory_and_there_is_no_default_port(string text)
        => Assert.False(AdbEndpoint.TryParse(text, out _));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("localhost:5555")]
    [InlineData("192.168.1:5555")]
    [InlineData("192.168.1.20:0")]
    [InlineData("192.168.1.20:65536")]
    [InlineData("192.168.1.20:-1")]
    [InlineData("192.168.1.20:55 55")]
    [InlineData("192.168.1.20:5555 -a")]
    [InlineData("fe80::1:5555")]
    [InlineData("--help:5555")]
    [InlineData("192.168.1.20:abc")]
    public void Invalid_endpoints_rejected(string text)
        => Assert.False(AdbEndpoint.TryParse(text, out _));

    [Fact]
    public void Overlong_input_rejected()
        => Assert.False(AdbEndpoint.TryParse(new string('1', 100), out _));

    [Fact]
    public void ToString_round_trips()
    {
        Assert.True(AdbEndpoint.TryParse("192.168.1.20:5555", out var v4));
        Assert.Equal("192.168.1.20:5555", v4.ToString());
        Assert.True(AdbEndpoint.TryParse("[fe80::1]:5555", out var v6));
        Assert.Equal("[fe80::1]:5555", v6.ToString());
    }

    [Theory]
    [InlineData("123456", true)]
    [InlineData("000000", true)]
    [InlineData("12345", false)]
    [InlineData("1234567", false)]
    [InlineData("12345a", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Pairing_code_must_be_six_digits(string? code, bool expected)
        => Assert.Equal(expected, AdbInput.IsValidPairingCode(code));

    [Theory]
    [InlineData("R58M123ABC", true)]
    [InlineData("192.168.1.20:5555", true)]
    [InlineData("adb-ABC-xyz._adb-tls-connect._tcp", true)]
    [InlineData("-s", false)]
    [InlineData("a b", false)]
    [InlineData("a;b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Serial_validation(string? serial, bool expected)
        => Assert.Equal(expected, AdbInput.IsValidSerial(serial));
}
