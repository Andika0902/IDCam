using IDCam.Adb;
using Xunit;

namespace IDCam.Adb.Tests;

public class ReadinessAndLocatorTests
{
    private static AdbDevice Dev(DeviceState s) => new("S", s);
    private static DeviceProps Props(int api) => new("Google", "Pixel", "14", api);

    [Theory]
    [InlineData(DeviceState.Unauthorized, StreamReadiness.NotAuthorized)]
    [InlineData(DeviceState.Authorizing, StreamReadiness.NotAuthorized)]
    [InlineData(DeviceState.Offline, StreamReadiness.Offline)]
    [InlineData(DeviceState.Connecting, StreamReadiness.Offline)]
    [InlineData(DeviceState.Recovery, StreamReadiness.Unavailable)]
    [InlineData(DeviceState.NoPermissions, StreamReadiness.Unavailable)]
    [InlineData(DeviceState.Unknown, StreamReadiness.Unavailable)]
    public void Non_device_states(DeviceState state, StreamReadiness expected)
        => Assert.Equal(expected, DeviceReadiness.Evaluate(Dev(state), null));

    [Fact]
    public void Connected_device_without_props_is_checking_then_unavailable_after_failures()
    {
        Assert.Equal(StreamReadiness.Checking, DeviceReadiness.Evaluate(Dev(DeviceState.Device), null));
        Assert.Equal(StreamReadiness.Unavailable, DeviceReadiness.Evaluate(Dev(DeviceState.Device), null, propsFailed: true));
    }

    [Theory]
    [InlineData(29, StreamReadiness.UnsupportedAndroid)]
    [InlineData(30, StreamReadiness.UnsupportedAndroid)]
    [InlineData(31, StreamReadiness.Ready)]
    [InlineData(35, StreamReadiness.Ready)]
    public void Api_level_gates_camera_source(int api, StreamReadiness expected)
        => Assert.Equal(expected, DeviceReadiness.Evaluate(Dev(DeviceState.Device), Props(api)));

    [Fact]
    public void Locator_prefers_bundled_then_path_then_sdk()
    {
        var existing = new HashSet<string>();
        string? Env(string k) => k switch
        {
            "PATH" => "/usr/local/bin" + Path.PathSeparator + "/opt/pt",
            "ANDROID_HOME" => "/sdk",
            "LOCALAPPDATA" => "/local",
            _ => null
        };
        var locator = new AdbLocator("/app", Env, existing.Contains, "adb");

        Assert.Null(locator.Locate());

        existing.Add(Path.Combine("/local", "Android", "Sdk", "platform-tools", "adb"));
        Assert.Equal(Path.Combine("/local", "Android", "Sdk", "platform-tools", "adb"), locator.Locate());

        existing.Add(Path.Combine("/sdk", "platform-tools", "adb"));
        Assert.Equal(Path.Combine("/sdk", "platform-tools", "adb"), locator.Locate());

        existing.Add(Path.Combine("/opt/pt", "adb"));
        Assert.Equal(Path.Combine("/opt/pt", "adb"), locator.Locate());

        existing.Add(Path.Combine("/app", "tools", "platform-tools", "adb"));
        Assert.Equal(Path.Combine("/app", "tools", "platform-tools", "adb"), locator.Locate());
    }

    [Fact]
    public void Locator_ignores_relative_path_entries()
    {
        var locator = new AdbLocator("/app", k => k == "PATH" ? "relatif" + Path.PathSeparator + "." : null, _ => true, "adb");
        // Satu-satunya kandidat yang valid adalah folder tools di samping aplikasi.
        Assert.Equal(Path.Combine("/app", "tools", "platform-tools", "adb"), locator.Locate());
    }
}
