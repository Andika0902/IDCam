using System.Globalization;
using System.Windows.Input;
using IDCam.App.Localization;
using IDCam.App.Mvvm;
using IDCam.Core.Settings;

namespace IDCam.App.ViewModels;

/// <summary>
/// Panel Filter. Setiap perubahan slider langsung diteruskan ke pipeline preview (<c>apply</c>) dan disimpan sebagai preferensi setelah jeda singkat
/// (<c>persist</c>), agar menggeser slider tidak menulis berkas pengaturan ratusan kali. Reset mengembalikan nilai ke netral dan menyimpan seketika.
/// <para>
/// <see cref="IsEnabled"/> adalah saklar utama (default OFF, tidak disimpan, jadi OFF lagi setiap aplikasi dijalankan). Saklar hanya diteruskan ke
/// pipeline (<c>applyEnabled</c>), yang melewati seluruh tahap filter saat OFF; nilai slider tidak pernah dihapus atau di-reset olehnya, dan Reset
/// tidak mengubahnya. Saat OFF slider dikunci (<see cref="AreControlsEnabled"/> = false, dan setter menolak perubahan dari binding mana pun); nilai tetap
/// terlihat, tersimpan, dan langsung dipakai lagi saat ON. Kelas ini tidak bergantung pada WPF.
/// </para>
/// </summary>
public sealed class FilterViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(400);

    private readonly Action<FilterSettings> _apply;
    private readonly Func<FilterSettings, Task> _persist;
    private readonly Action<bool> _applyEnabled;
    private readonly TimeSpan _debounce;
    private readonly object _timerLock = new();     // melindungi _current, _version, _dirty, _timer, _disposed
    private readonly object _persistLock = new();    // mengserialkan penyerahan ke penyimpanan; boleh mengambil _timerLock di dalamnya, tidak sebaliknya
    private readonly List<Task> _saves = new();      // penyimpanan yang sudah dimulai dan belum selesai (dijaga _saves)
    private long _version;                           // naik pada setiap perubahan nilai (Change/Reset/Load); dijaga _timerLock
    private Timer? _timer;
    private FilterSettings _current = FilterSettings.Default;
    private bool _enabled;   // selalu OFF saat dibuat: tidak dibaca dari pengaturan tersimpan
    private bool _disposed;
    private bool _dirty;     // ada perubahan slider yang belum diserahkan ke penyimpanan (dijaga _timerLock)

    public FilterViewModel(Action<FilterSettings> apply, Action<FilterSettings> persist, TimeSpan? debounce = null, Action<bool>? applyEnabled = null)
        : this(apply, ToTask(persist), debounce, applyEnabled) { }

    /// <summary>
    /// <paramref name="persist"/> mengembalikan Task penyimpanan yang dilacak: <see cref="FlushAsync"/> menunggu semuanya selesai, sehingga aplikasi tidak menutup layanan
    /// selagi ada penyimpanan yang masih berjalan. Task tidak boleh melempar ke pemanggil; kegagalan dicatat oleh pemilik penyimpanan.
    /// </summary>
    public FilterViewModel(Action<FilterSettings> apply, Func<FilterSettings, Task> persist, TimeSpan? debounce = null, Action<bool>? applyEnabled = null)
    {
        _apply = apply;
        _persist = persist;
        _applyEnabled = applyEnabled ?? (_ => { });
        _debounce = debounce ?? DefaultDebounce;
        ResetCommand = new RelayCommand(Reset, () => !_current.IsDefault);
    }

    private static Func<FilterSettings, Task> ToTask(Action<FilterSettings> persist) => snapshot => { persist(snapshot); return Task.CompletedTask; };

    public ICommand ResetCommand { get; }

    private long _staleSkipped;

    /// <summary>Titik sinkronisasi untuk tes: dipanggil setelah snapshot diambil dan sebelum kunci penyerahan diambil. Null di produksi.</summary>
    internal Action? BeforeDeliverHook { get; set; }

    /// <summary>Jumlah snapshot basi (sudah didahului Reset/Load/perubahan) yang dibuang. Untuk tes dan diagnosis.</summary>
    internal long StaleSnapshotsSkipped => Interlocked.Read(ref _staleSkipped);

    public FilterSettings Current => _current;

    /// <summary>
    /// Saklar utama Filter. OFF (default): preview menampilkan gambar kamera asli; slider tetap bisa diubah dan nilainya tersimpan, tetapi belum diterapkan.
    /// ON: nilai slider terakhir diterapkan. Hanya menyentuh pipeline, tidak pernah stream atau sesi scrcpy.
    /// </summary>
    public bool IsEnabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            _applyEnabled(value);
            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(AreControlsEnabled));
            OnPropertyChanged(nameof(StatusText));
        }
    }

    /// <summary>Slider hanya bisa diubah saat Filter ON. Saat OFF nilainya tetap tampil dan tersimpan, tetapi terkunci.</summary>
    public bool AreControlsEnabled => _enabled;

    /// <summary>Status di samping saklar: "ON"/"OFF" (mengikuti bahasa).</summary>
    public string StatusText => Loc.Get(_enabled ? "Cam_FilterOn" : "Cam_FilterOff");

    /// <summary>Dipanggil saat bahasa berganti agar <see cref="StatusText"/> ikut diterjemahkan.</summary>
    public void OnLanguageChanged() => OnPropertyChanged(nameof(StatusText));

    public double Brightness { get => _current.Brightness; set => Change(_current with { Brightness = ToInt(value) }); }
    public double Contrast { get => _current.Contrast; set => Change(_current with { Contrast = ToInt(value) }); }
    public double Saturation { get => _current.Saturation; set => Change(_current with { Saturation = ToInt(value) }); }
    public double Temperature { get => _current.Temperature; set => Change(_current with { Temperature = ToInt(value) }); }
    public double Sharpness { get => _current.Sharpness; set => Change(_current with { Sharpness = ToInt(value) }); }
    public double Gamma { get => _current.Gamma; set => Change(_current with { Gamma = Math.Round(double.IsNaN(value) ? FilterSettings.GammaDefault : value, 2) }); }

    // Nilai aktual untuk ditampilkan di samping slider (angka tidak bergantung bahasa).
    public string BrightnessText => Signed(_current.Brightness);
    public string ContrastText => Percent(_current.Contrast);
    public string SaturationText => Percent(_current.Saturation);
    public string TemperatureText => Signed(_current.Temperature);
    public string SharpnessText => Percent(_current.Sharpness);
    public string GammaText => _current.Gamma.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Mengisi dari pengaturan tersimpan: diterapkan ke pipeline, tidak disimpan ulang. Membatalkan simpan tertunda dan membuat snapshot lama yang sedang berjalan basi.</summary>
    public void Load(FilterSettings filters)
    {
        var clean = (filters ?? FilterSettings.Default).Clamped();
        lock (_timerLock)
        {
            if (clean == _current) return;
            _current = clean;
            _version++;
            CancelPendingSaveLocked();
        }
        _apply(clean);
        NotifyAll();
    }

    public void Reset()
    {
        long version;
        lock (_timerLock)
        {
            if (_current.IsDefault) return;
            _current = FilterSettings.Default;
            version = ++_version;
            CancelPendingSaveLocked();
        }
        _apply(FilterSettings.Default);
        NotifyAll();
        Deliver(FilterSettings.Default, version);
    }

    private void Change(FilterSettings next)
    {
        if (!_enabled)
        {
            // Filter OFF: nilai terkunci. Slider juga disabled di XAML; ini menutup jalur lain (binding, UI Automation). Beri tahu UI agar kembali ke nilai sebenarnya.
            NotifyAll();
            return;
        }
        next = next.Clamped();
        lock (_timerLock)
        {
            if (next == _current) return;
            _current = next;
            _version++;
            ScheduleSaveLocked();
        }
        _apply(next);   // seketika: tidak lewat jeda
        NotifyAll();
    }

    private static int ToInt(double value) => double.IsNaN(value) ? 0 : (int)Math.Round(Math.Clamp(value, int.MinValue / 2.0, int.MaxValue / 2.0));

    private static string Signed(int v) => v > 0 ? "+" + v.ToString(CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture);

    private static string Percent(int v) => v.ToString(CultureInfo.InvariantCulture) + "%";

    private void NotifyAll()
    {
        foreach (var name in new[]
                 {
                     nameof(Brightness), nameof(Contrast), nameof(Saturation), nameof(Temperature), nameof(Sharpness), nameof(Gamma),
                     nameof(BrightnessText), nameof(ContrastText), nameof(SaturationText), nameof(TemperatureText), nameof(SharpnessText), nameof(GammaText)
                 })
            OnPropertyChanged(name);
        (ResetCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void ScheduleSaveLocked()
    {
        if (_disposed) return;
        _dirty = true;
        _timer ??= new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        _timer.Change(_debounce, Timeout.InfiniteTimeSpan);
    }

    private void CancelPendingSaveLocked()
    {
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        _dirty = false;
    }

    /// <summary>
    /// Mengambil perubahan slider yang belum tersimpan (dan membatalkan jeda): dipakai saat aplikasi ditutup agar nilai terakhir tidak hilang karena
    /// jeda debounce. False bila tidak ada yang tertunda.
    /// </summary>
    public bool TryTakePending(out FilterSettings snapshot) => TryTakePending(out snapshot, out _);

    private bool TryTakePending(out FilterSettings snapshot, out long version)
    {
        lock (_timerLock)
        {
            snapshot = _current;
            version = _version;
            if (!_dirty) return false;
            _timer?.Change(Timeout.Infinite, Timeout.Infinite);
            _dirty = false;
            return true;
        }
    }

    /// <summary>
    /// Menyerahkan perubahan yang masih menunggu jeda, lalu menunggu SEMUA penyimpanan yang sudah dimulai (dari timer, Reset, maupun pemanggilan ini) selesai.
    /// Dipakai saat aplikasi ditutup. Tidak melempar; kegagalan penyimpanan dicatat oleh pemilik penyimpanan.
    /// </summary>
    public async Task FlushAsync()
    {
        if (TryTakePending(out var snapshot, out var version)) Deliver(snapshot, version);
        while (true)
        {
            Task[] running;
            lock (_saves) running = _saves.Where(t => !t.IsCompleted).ToArray();
            if (running.Length == 0) return;
            try { await Task.WhenAll(running).ConfigureAwait(false); }
            catch { /* kegagalan sudah dicatat pemilik penyimpanan; di sini hanya menunggu */ }
        }
    }

    private void Flush()
    {
        FilterSettings snapshot;
        long version;
        lock (_timerLock)
        {
            if (_disposed || !_dirty) return;
            snapshot = _current;
            version = _version;
            _dirty = false;
        }
        Deliver(snapshot, version);
    }

    /// <summary>
    /// Satu-satunya jalan ke penyimpanan. Snapshot hanya diserahkan bila masih versi terbaru; snapshot lama yang terlambat (timer yang sudah mengambil snapshot
    /// sebelum Reset/Load/perubahan baru) dibuang, jadi nilai yang tersimpan selalu yang terbaru. Pemeriksaan dan penyerahan berada di bawah satu kunci.
    /// </summary>
    private void Deliver(FilterSettings snapshot, long version)
    {
        BeforeDeliverHook?.Invoke();
        lock (_persistLock)
        {
            lock (_timerLock)
            {
                if (version != _version) { Interlocked.Increment(ref _staleSkipped); return; }
            }
            Task task;
            try { task = _persist(snapshot) ?? Task.CompletedTask; }
            catch (Exception ex) { task = Task.FromException(ex); }
            lock (_saves) _saves.Add(task);
            task.ContinueWith(
                finished =>
                {
                    _ = finished.Exception;   // amati agar tidak menjadi UnobservedTaskException
                    lock (_saves) _saves.Remove(finished);
                },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    public void Dispose()
    {
        lock (_timerLock)
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
        }
    }
}
