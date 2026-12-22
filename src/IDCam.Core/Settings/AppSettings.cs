namespace IDCam.Core.Settings;

/// <summary>Pengaturan pengguna IDCam. Selalu lewati <see cref="SettingsValidator"/> sebelum dipakai.</summary>
public sealed record AppSettings
{
    public const string DefaultOverlayColor = "#5CE1E6";
    public const int CurrentSchemaVersion = 3;
    public static readonly int[] AllowedFrameRates = { 24, 30, 60 };
    public static readonly int[] AllowedRotations = { 0, 90, 180, 270 };

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public CameraFacing DefaultCamera { get; init; } = CameraFacing.Back;
    public StreamResolution DefaultResolution { get; init; } = StreamResolution.P1080;
    /// <remarks>Default 60 FPS. Berkas pengaturan lama yang sudah menyimpan nilainya tidak diubah: hanya properti yang tidak ada di JSON memakai default baru.</remarks>
    public int DefaultFrameRate { get; init; } = 60;
    public int Rotation { get; init; } = 0;
    public bool MirrorImage { get; init; } = false;
    public ConnectionPreference ConnectionPreference { get; init; } = ConnectionPreference.Usb;
    public LogVerbosity LogVerbosity { get; init; } = LogVerbosity.Information;

    /// <summary>Hamparan "Live Camera (1080p, 60 FPS)" di pojok preview.</summary>
    public bool ShowStreamInfo { get; init; } = true;

    /// <summary>Garis bantu komposisi 3x3 di atas preview.</summary>
    public bool ShowCompositionGrid { get; init; } = false;

    /// <summary>Titik status koneksi perangkat di pojok preview.</summary>
    public bool ShowConnectionIndicator { get; init; } = true;

    /// <summary>Warna teks info, indikator, dan grid pada preview, format #RRGGBB.</summary>
    public string OverlayColor { get; init; } = DefaultOverlayColor;

    public ThemeMode ThemeMode { get; init; } = ThemeMode.Dark;

    public PreviewAspect PreviewAspect { get; init; } = PreviewAspect.Ratio16x9;
    public bool AllowAspectCropFallback { get; init; }

    /// <summary>Skala UI 0-100; dipetakan ke faktor lewat <see cref="UiScale.ToFactor"/>. 50 = 1,00x.</summary>
    public int UiScalePercent { get; init; } = UiScale.DefaultPercent;

    public AppLanguage Language { get; init; } = AppLanguage.Indonesian;

    /// <summary>Kamera virtual menyala otomatis bersama kamera ponsel. Berkas pengaturan lama tanpa bagian ini memakai default (menyala).</summary>
    public bool VirtualCameraEnabled { get; init; } = true;

    /// <summary>Penyesuaian gambar preview (panel Filter). Berkas lama tanpa bagian ini memakai default. Senter tidak pernah disimpan.</summary>
    public FilterSettings Filters { get; init; } = new();
}
