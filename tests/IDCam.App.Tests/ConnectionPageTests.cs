using System.IO;
using System.Text.RegularExpressions;
using IDCam.Adb;
using IDCam.App.Localization;
using IDCam.App.ViewModels;
using Xunit;

namespace IDCam.App.Tests;

public class ConnectionPageTests
{
    private static string PageXaml() => File.ReadAllText(Path.Combine(XamlFiles.Root, "Views", "Settings", "ConnectionPage.xaml"));

    [Fact]
    public void Log_level_controls_are_gone_from_the_connection_page()
    {
        var xaml = PageXaml();
        Assert.DoesNotContain("VerbosityChoices", xaml);
        Assert.DoesNotContain("Verbosity", xaml);
        Assert.DoesNotContain("Conn_LogLevel", xaml);
        Assert.DoesNotContain("Conn_LogLevel", StringsId.Table.Keys);
        Assert.DoesNotContain("Conn_LogLevelAria", StringsId.Table.Keys);
        Assert.DoesNotContain("Conn_LogLevel", StringsEn.Table.Keys);
        Assert.DoesNotContain("Conn_LogLevelAria", StringsEn.Table.Keys);
    }

    [Fact]
    public void Connection_method_selector_is_gone_from_the_connection_page()
    {
        var xaml = PageXaml();
        Assert.DoesNotContain("ConnectionChoices", xaml);
        Assert.DoesNotContain("Conn_HowTo", xaml);
        Assert.DoesNotContain("ChoiceList", xaml);
        Assert.DoesNotContain("Conn_HowTo", StringsId.Table.Keys);
        Assert.DoesNotContain("Conn_HowTo", StringsEn.Table.Keys);
    }

    [Fact]
    public void Usb_and_wifi_tutorials_are_collapsible_accordions()
        => Assert.Equal(2, Regex.Matches(PageXaml(), @"<Expander\b[^>]*Style=""\{StaticResource AccordionExpander\}""").Count);

    [Fact]
    public void Tutorials_have_the_expected_number_of_steps()
    {
        var xaml = PageXaml();
        // Judul langkah memakai kunci tanpa akhiran _B#: Conn_UsbS1..5 dan Conn_WifiS1..6.
        Assert.Equal(5, Regex.Matches(xaml, @"Header=""\{loc:Loc Conn_UsbS\d\}""").Count);
        Assert.Equal(6, Regex.Matches(xaml, @"Header=""\{loc:Loc Conn_WifiS\d\}""").Count);
    }

    [Fact]
    public void Existing_wifi_controls_are_still_bound()
    {
        var xaml = PageXaml();
        foreach (var binding in new[] { "PairCommand", "ConnectCommand", "DisconnectWifiCommand", "PairAddress", "PairCode", "ConnectAddress" })
            Assert.Contains(binding, xaml);
    }

    [Fact]
    public void Wifi_note_warns_against_using_the_pairing_port_in_both_languages()
    {
        Assert.Contains("pairing port sebagai port koneksi", StringsId.Table["Conn_WifiNote"]);
        Assert.Contains("pairing port as the connection port", StringsEn.Table["Conn_WifiNote"]);
    }

    private static MonitoredDevice Usb(string serial, StreamReadiness readiness, DeviceState state = DeviceState.Device, string model = "Pixel 7")
        => new(new AdbDevice(serial, state, model), new DeviceProps("Google", model, "14", 34), readiness);

    private static DeviceSnapshot Snap(AdbStatus status, params MonitoredDevice[] devices)
        => new(status, devices, devices.FirstOrDefault()?.Device.Serial);

    [Fact]
    public void Usb_status_reports_adb_problems()
    {
        Assert.Equal("Conn_UsbStChecking", UsbStatusPresenter.Present(Snap(AdbStatus.Unknown)).Key);
        Assert.Equal("Conn_UsbStAdb", UsbStatusPresenter.Present(Snap(AdbStatus.NotFound)).Key);
        Assert.Equal("Conn_UsbStAdb", UsbStatusPresenter.Present(Snap(AdbStatus.Failed)).Key);
    }

    [Fact]
    public void Usb_status_without_a_usb_device_says_none_even_when_a_wifi_device_exists()
    {
        Assert.Equal("Conn_UsbStNone", UsbStatusPresenter.Present(Snap(AdbStatus.Ready)).Key);
        var wifiOnly = Snap(AdbStatus.Ready, Usb("192.168.1.20:41235", StreamReadiness.Ready));
        Assert.Equal("Conn_UsbStNone", UsbStatusPresenter.Present(wifiOnly).Key);
    }

    [Fact]
    public void Usb_status_for_a_ready_device_shows_the_model_but_never_the_serial()
    {
        var view = UsbStatusPresenter.Present(Snap(AdbStatus.Ready, Usb("R58M12345", StreamReadiness.Ready)));
        Assert.Equal("Conn_UsbStReady", view.Key);
        Assert.Equal("Pixel 7", view.Arg);
        Assert.True(view.IsOk);
        Assert.DoesNotContain("R58M12345", view.Arg);
    }

    [Theory]
    [InlineData(StreamReadiness.Checking, "Conn_UsbStChecking")]
    [InlineData(StreamReadiness.NotAuthorized, "Conn_UsbStAuth")]
    [InlineData(StreamReadiness.Offline, "Conn_UsbStOffline")]
    [InlineData(StreamReadiness.UnsupportedAndroid, "Conn_UsbStOld")]
    [InlineData(StreamReadiness.Unavailable, "Conn_UsbStUnavail")]
    public void Usb_status_maps_every_not_ready_state(StreamReadiness readiness, string key)
    {
        var view = UsbStatusPresenter.Present(Snap(AdbStatus.Ready, Usb("R58M12345", readiness)));
        Assert.Equal(key, view.Key);
        Assert.False(view.IsOk);
    }

    [Fact]
    public void Usb_status_prefers_a_ready_device_over_a_waiting_one()
    {
        var snapshot = Snap(AdbStatus.Ready, Usb("A-first", StreamReadiness.NotAuthorized), Usb("B-second", StreamReadiness.Ready, model: "Galaxy S23"));
        var view = UsbStatusPresenter.Present(snapshot);
        Assert.Equal("Conn_UsbStReady", view.Key);
        Assert.Equal("Galaxy S23", view.Arg);
    }

    [Fact]
    public void Every_usb_status_key_exists_in_both_languages()
    {
        var keys = new[] { "Conn_UsbStChecking", "Conn_UsbStAdb", "Conn_UsbStNone", "Conn_UsbStReady", "Conn_UsbStAuth", "Conn_UsbStOffline", "Conn_UsbStOld", "Conn_UsbStUnavail" };
        Assert.All(keys, k => Assert.Contains(k, StringsId.Table.Keys));
        Assert.All(keys, k => Assert.Contains(k, StringsEn.Table.Keys));
    }
}
