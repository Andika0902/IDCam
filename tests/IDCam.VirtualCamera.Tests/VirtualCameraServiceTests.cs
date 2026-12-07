using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace IDCam.VirtualCamera.Tests;

public class VirtualCameraServiceTests
{
    private sealed class FakeDriver : IVirtualCameraDriver
    {
        public DriverState State = DriverState.Registered;
        public bool InstallSucceeds = true;
        public int Installs;

        public DriverState Check() => State;

        public Task<DriverResult> InstallAsync(CancellationToken cancellationToken = default)
        {
            Installs++;
            if (InstallSucceeds) State = DriverState.Registered;
            return Task.FromResult(new DriverResult(InstallSucceeds, "fake"));
        }

        public int Ensures;

        public Task<DriverResult> EnsureRegisteredAsync(CancellationToken cancellationToken = default)
        {
            Ensures++;
            return Task.FromResult(new DriverResult(State == DriverState.Registered, "fake"));
        }

        public Task<DriverResult> UninstallAsync(CancellationToken cancellationToken = default) => Task.FromResult(new DriverResult(true, "fake"));
    }

    private static VirtualCameraService Create(FakeDriver driver) => new(driver, NullLogger<VirtualCameraService>.Instance);

    private static readonly VirtualCameraOptions Options = new(640, 480, 30, 0, false);

    [Fact]
    public async Task Missing_driver_files_fail_without_trying_to_install()
    {
        var driver = new FakeDriver { State = DriverState.FilesMissing };
        await using var service = Create(driver);
        var status = await service.StartAsync(Options);
        Assert.Equal(new VirtualCameraStatus(VirtualCameraState.Failed, VirtualCameraIssue.DriverFilesMissing), status);
        Assert.Equal(0, driver.Installs);
    }

    [Fact]
    public async Task Unregistered_driver_is_installed_and_a_failed_install_is_reported()
    {
        var driver = new FakeDriver { State = DriverState.NotRegistered, InstallSucceeds = false };
        await using var service = Create(driver);
        var status = await service.StartAsync(Options);
        Assert.Equal(VirtualCameraIssue.DriverInstallFailed, status.Issue);
        Assert.Equal(1, driver.Installs);
    }

    [Fact]
    public async Task Stop_after_a_failed_start_leaves_the_service_off()
    {
        var driver = new FakeDriver { State = DriverState.FilesMissing };
        await using var service = Create(driver);
        await service.StartAsync(Options);
        await service.StopAsync();
        Assert.Equal(VirtualCameraStatus.Off, service.Status);
    }

    [Fact]
    public async Task Metrics_snapshot_is_safe_and_zero_before_start()
    {
        await using var service = Create(new FakeDriver());
        var metrics = service.Metrics;
        Assert.Equal(0, metrics.SubmittedFrames);
        Assert.Equal(0, metrics.ReplacedFrames);
        Assert.Equal(0, metrics.WrittenFrames);
        Assert.Equal(0, metrics.WriterFailures);
        Assert.Equal(0, metrics.PendingFrames);
        Assert.Equal(0, metrics.SubmitLockWaitAverageMs);
        Assert.Equal(0, metrics.SubmitLockWaitMaxMs);
        Assert.Equal(0, metrics.SubmitCopyAverageMs);
        Assert.Equal(0, metrics.WriterAverageMs);
        Assert.Equal(0, metrics.WriterMaxMs);
    }

    [Fact]
    public async Task Submit_before_start_is_ignored_and_never_throws()
    {
        await using var service = Create(new FakeDriver());
        service.Submit(new byte[640 * 480 * 4], 640, 480);
        service.Submit(new byte[3], 640, 480);   // panjang salah
        Assert.Equal(VirtualCameraStatus.Off, service.Status);
    }

    [Fact]
    public async Task A_start_that_was_superseded_by_stop_does_not_activate()
    {
        var driver = new FakeDriver { State = DriverState.NotRegistered };
        await using var service = Create(driver);
        var start = service.StartAsync(Options);   // tiket diambil sinkron
        await service.StopAsync();                 // tiket lebih baru
        await start;
        Assert.NotEqual(VirtualCameraState.Active, service.Status.State);
    }
}
