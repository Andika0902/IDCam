using IDCam.App.ViewModels;
using IDCam.Core.Settings;
using System.IO;
using Xunit;

namespace IDCam.App.Tests;

/// <summary>
/// Tes regresi race penyimpanan filter: timer Flush vs Reset/Load/perubahan baru, urutan versi (yang terakhir menang), dan FlushAsync yang menunggu semua
/// penyimpanan yang sudah berjalan. Urutan dipaksa dengan <c>BeforeDeliverHook</c> (titik tahan satu kali), bukan dengan Task.Delay.
/// </summary>
public class FilterPersistenceRaceTests
{
    private sealed class OneShotGate
    {
        private int _used;
        public ManualResetEventSlim Reached { get; } = new();
        public ManualResetEventSlim Released { get; } = new();
        public void Hook() { if (Interlocked.Exchange(ref _used, 1) == 0) { Reached.Set(); Released.Wait(5000); } }
    }

    private static FilterViewModel Create(List<FilterSettings> persisted, TimeSpan debounce)
        => new(_ => { }, f => { lock (persisted) persisted.Add(f); }, debounce) { IsEnabled = true };

    // Cacat lama: timer yang sudah mengambil snapshot memanggil _persist(snapshot lama) SESUDAH Reset menyimpan nilai default.
    [Fact]
    public void Reset_tidak_ditimpa_snapshot_timer_yang_sudah_terambil()
    {
        var persisted = new List<FilterSettings>();
        using var vm = Create(persisted, TimeSpan.FromMilliseconds(1));
        var gate = new OneShotGate();
        vm.BeforeDeliverHook = gate.Hook;

        vm.Brightness = 20;                                          // timer menembak, mengambil snapshot, lalu tertahan di hook
        Assert.True(gate.Reached.Wait(5000));
        vm.Reset();                                                  // menyimpan default
        gate.Released.Set();                                         // snapshot lama dilepas

        Assert.True(SpinWait.SpinUntil(() => vm.StaleSnapshotsSkipped == 1, 5000));
        lock (persisted) Assert.Equal(new[] { FilterSettings.Default }, persisted.ToArray());
    }

    [Fact]
    public void Load_membuat_snapshot_timer_lama_basi_dan_tidak_menyimpannya()
    {
        var persisted = new List<FilterSettings>();
        using var vm = Create(persisted, TimeSpan.FromMilliseconds(1));
        var gate = new OneShotGate();
        vm.BeforeDeliverHook = gate.Hook;

        vm.Brightness = 20;
        Assert.True(gate.Reached.Wait(5000));
        vm.Load(new FilterSettings { Brightness = -10 });            // pengaturan dari penyimpanan menang
        gate.Released.Set();

        Assert.True(SpinWait.SpinUntil(() => vm.StaleSnapshotsSkipped == 1, 5000));
        lock (persisted) Assert.Empty(persisted);
        Assert.Equal(-10, vm.Brightness);
    }

    // Yang terakhir menang: perubahan kedua tersimpan, snapshot pertama yang terlambat dibuang.
    [Fact]
    public void Snapshot_lama_yang_terlambat_tidak_menimpa_perubahan_yang_lebih_baru()
    {
        var persisted = new List<FilterSettings>();
        using var vm = Create(persisted, TimeSpan.FromMilliseconds(1));
        var gate = new OneShotGate();
        vm.BeforeDeliverHook = gate.Hook;

        vm.Brightness = 10;
        Assert.True(gate.Reached.Wait(5000));
        vm.Brightness = 30;                                          // timer kedua tidak tertahan (hook satu kali) dan menyimpan 30
        Assert.True(SpinWait.SpinUntil(() => { lock (persisted) return persisted.Count == 1; }, 5000));
        gate.Released.Set();                                         // snapshot 10 dilepas

        Assert.True(SpinWait.SpinUntil(() => vm.StaleSnapshotsSkipped == 1, 5000));
        lock (persisted)
        {
            Assert.Equal(30, Assert.Single(persisted).Brightness);
        }
    }

    // Cacat lama: FlushPendingAsync hanya melihat flag dirty; penyimpanan yang sudah berjalan tidak ditunggu.
    [Fact]
    public async Task FlushAsync_menunggu_penyimpanan_yang_sudah_berjalan_dan_yang_tertunda()
    {
        var started = new List<(FilterSettings Value, TaskCompletionSource Done)>();
        using var vm = new FilterViewModel(_ => { }, f =>
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (started) started.Add((f, tcs));
            return tcs.Task;
        }, TimeSpan.FromSeconds(30)) { IsEnabled = true };

        vm.Brightness = 5;
        vm.Reset();                                                  // penyimpanan #1 sudah dimulai (default) dan belum selesai
        vm.Brightness = 7;                                           // tertunda di debounce

        var flush = vm.FlushAsync();                                 // menyerahkan 7 lalu menunggu SEMUANYA
        Assert.False(flush.IsCompleted);
        (FilterSettings Value, TaskCompletionSource Done)[] snapshot;
        lock (started) snapshot = started.ToArray();
        Assert.Equal(2, snapshot.Length);
        Assert.True(snapshot[0].Value.IsDefault);
        Assert.Equal(7, snapshot[1].Value.Brightness);

        snapshot[0].Done.SetResult();
        Assert.False(flush.IsCompleted, "masih ada satu penyimpanan yang berjalan");
        snapshot[1].Done.SetResult();
        await flush.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task FlushAsync_tidak_melempar_bila_penyimpanan_gagal_baik_sinkron_maupun_asinkron()
    {
        var calls = 0;
        using var vm = new FilterViewModel(_ => { }, f =>
        {
            return Interlocked.Increment(ref calls) == 1
                ? throw new InvalidOperationException("sinkron")
                : Task.FromException(new IOException("asinkron"));
        }, TimeSpan.FromSeconds(30)) { IsEnabled = true };

        vm.Brightness = 3;
        await vm.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));
        vm.Brightness = 4;
        await vm.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task FlushAsync_tanpa_apa_pun_yang_tertunda_langsung_selesai()
    {
        var persisted = new List<FilterSettings>();
        using var vm = Create(persisted, TimeSpan.FromSeconds(30));
        await vm.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(persisted);
    }

    // Reset yang dipanggil bersamaan dengan Change dari banyak thread: yang tersimpan terakhir selalu konsisten dengan nilai akhir ViewModel.
    [Fact]
    public async Task Reset_dan_perubahan_bersamaan_berakhir_dengan_nilai_tersimpan_sama_dengan_nilai_akhir()
    {
        for (var round = 0; round < 50; round++)
        {
            var persisted = new List<FilterSettings>();
            using var vm = Create(persisted, TimeSpan.FromMilliseconds(1));
            using var barrier = new Barrier(2);
            var changer = Task.Run(() => { barrier.SignalAndWait(); for (var i = 1; i <= 50; i++) vm.Brightness = i; });
            var resetter = Task.Run(() => { barrier.SignalAndWait(); for (var i = 0; i < 50; i++) vm.Reset(); });
            await Task.WhenAll(changer, resetter);
            await vm.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));

            FilterSettings last;
            lock (persisted) { if (persisted.Count == 0) continue; last = persisted[^1]; }
            Assert.Equal(vm.Current, last);
        }
    }
}
