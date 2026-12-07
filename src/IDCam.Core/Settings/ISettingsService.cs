namespace IDCam.Core.Settings;

public interface ISettingsService
{
    /// <summary>Pengaturan aktif (sudah tervalidasi).</summary>
    AppSettings Current { get; }

    /// <summary>Dipicu setelah <see cref="SaveAsync"/> atau <see cref="ResetAsync"/> berhasil.</summary>
    event EventHandler<AppSettings>? Changed;

    /// <summary>Membaca dari disk. File hilang atau rusak menghasilkan default, bukan exception.</summary>
    Task LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Memvalidasi lalu menulis atomik ke disk. Mengembalikan nilai yang benar-benar disimpan.</summary>
    Task<AppSettings> SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);

    Task<AppSettings> ResetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Membaca-mengubah-menulis secara atomik terhadap nilai TERBARU: <paramref name="change"/> dijalankan di dalam kunci penyimpanan, bukan pada salinan
    /// yang dibaca sebelumnya. Dua penyimpanan bersamaan yang menyentuh bagian berbeda (mis. filter dan rotasi) tidak saling menimpa.
    /// </summary>
    Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> change, CancellationToken cancellationToken = default);
}
