using IDCam.Adb;
using Microsoft.Extensions.Logging;

namespace IDCam.Adb.Tests;

internal sealed class FakeAdbClient : IAdbClient
{
    private int _running;

    public Func<IReadOnlyList<AdbDevice>> Devices { get; set; } = () => Array.Empty<AdbDevice>();
    public Func<string, DeviceProps> Props { get; set; } = _ => new DeviceProps("Xiaomi", "22071212AG", "13", 33);
    public TimeSpan ListDelay { get; set; } = TimeSpan.Zero;
    public int ListCalls { get; private set; }
    public int PropsCalls { get; private set; }
    public int MaxConcurrentList { get; private set; }

    // Koneksi Wi-Fi
    public List<string> Calls { get; } = new();                         // urutan jenis panggilan
    public List<(AdbEndpoint Endpoint, string Code)> Paired { get; } = new();
    public List<AdbEndpoint> Connected { get; } = new();
    public List<AdbEndpoint> Disconnected { get; } = new();
    public Exception? PairError { get; set; }
    public Func<AdbEndpoint, int, Exception?> ConnectError { get; set; } = (_, _) => null;   // (endpoint, nomor percobaan)
    public Exception? DisconnectError { get; set; }
    public Func<IReadOnlyList<AdbEndpoint>> Mdns { get; set; } = () => Array.Empty<AdbEndpoint>();
    public Action<AdbEndpoint>? OnConnect { get; set; }
    public Action<AdbEndpoint>? OnDisconnect { get; set; }
    private int _connectAttempts;

    public Task<string> GetVersionAsync(CancellationToken ct = default) => Task.FromResult("adb");

    public async Task<IReadOnlyList<AdbDevice>> ListDevicesAsync(CancellationToken ct = default)
    {
        var now = Interlocked.Increment(ref _running);
        MaxConcurrentList = Math.Max(MaxConcurrentList, now);
        ListCalls++;
        try
        {
            if (ListDelay > TimeSpan.Zero) await Task.Delay(ListDelay, ct);
            return Devices();
        }
        finally { Interlocked.Decrement(ref _running); }
    }

    public Task<DeviceProps> GetPropsAsync(string serial, CancellationToken ct = default) { PropsCalls++; return Task.FromResult(Props(serial)); }

    public Task PairAsync(AdbEndpoint e, string c, CancellationToken ct = default)
    {
        Calls.Add("pair");
        if (PairError is not null) throw PairError;
        Paired.Add((e, c));
        return Task.CompletedTask;
    }

    public Task ConnectAsync(AdbEndpoint e, CancellationToken ct = default)
    {
        Calls.Add("connect");
        _connectAttempts++;
        var error = ConnectError(e, _connectAttempts);
        if (error is not null) throw error;
        Connected.Add(e);
        OnConnect?.Invoke(e);
        return Task.CompletedTask;
    }

    public Task DisconnectAsync(AdbEndpoint e, CancellationToken ct = default)
    {
        Calls.Add("disconnect");
        if (DisconnectError is not null) throw DisconnectError;
        Disconnected.Add(e);
        OnDisconnect?.Invoke(e);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<AdbEndpoint>> DiscoverConnectEndpointsAsync(CancellationToken ct = default)
    {
        Calls.Add("mdns");
        return Task.FromResult(Mdns());
    }
}

/// <summary>Mengumpulkan pesan log agar tes dapat membuktikan tidak ada data sensitif yang tercatat.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = new();
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        Messages.Add(formatter(state, exception));
        if (exception is not null) Messages.Add(exception.ToString());
    }
}

internal sealed class ListProgress : IProgress<WifiProgress>
{
    public List<WifiProgress> Items { get; } = new();
    public void Report(WifiProgress value) => Items.Add(value);
}
