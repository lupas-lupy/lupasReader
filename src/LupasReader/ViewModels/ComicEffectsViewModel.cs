using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;

namespace LupasReader.ViewModels;

public sealed partial class ComicEffectsViewModel : ViewModelBase
{
    private readonly EffectPresetRepository? _presetRepo;
    private readonly AppSettings _settings;
    private readonly LocalizationService _loc;
    private readonly LogService? _log;
    private bool _suppressSync;
    private bool _suppressPresetApply;

    public LocalizationService Loc => _loc;
    public bool ShowReaderBg { get; }

    public ObservableCollection<EffectPresetEntry> Presets { get; } = [];

    [ObservableProperty] private int _selectedPresetIndex = -1;
    [ObservableProperty] private bool _isSavePresetOpen;
    [ObservableProperty] private string _presetNameInput = "";
    public bool HasSelectedPreset => SelectedPresetIndex >= 0 && SelectedPresetIndex < Presets.Count;

    [ObservableProperty] private int _brightness = 100;
    [ObservableProperty] private int _contrast = 100;
    [ObservableProperty] private int _sharp;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GammaLabel))]
    private int _gamma = 100;
    public string GammaLabel => $"{Gamma / 100.0:0.00}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BlackLevelLabel))]
    private int _blackLevel;
    public string BlackLevelLabel => $"{BlackLevel / 100.0:0.00}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExposureLabel))]
    private int _exposure;
    public string ExposureLabel => $"{Exposure / 10.0:+0.0;-0.0;0.0} EV";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TempOriginalLabel))]
    private int _tempOriginal = 6500;
    public string TempOriginalLabel => $"{TempOriginal} K";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TempIntendedLabel))]
    private int _tempIntended = 6500;
    public string TempIntendedLabel => $"{TempIntended} K";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaturationLabel))]
    private int _saturation = 100;
    public string SaturationLabel => $"{Saturation}%";

    [ObservableProperty] private bool _autoLevels;
    [ObservableProperty] private bool _autoCrop;
    [ObservableProperty] private bool _warmPaperFilter;
    [ObservableProperty] private bool _grayscaleCleanFilter;
    [ObservableProperty] private bool _invertColorsFilter;

    [ObservableProperty] private int _comicReaderBgIndex;
    [ObservableProperty] private Color _comicReaderBgColor = Color.Parse("#0d0d16");
    public bool IsComicReaderBgCustom => ShowReaderBg && ComicReaderBgIndex == 5;

    public event Action<ComicImageSettings, bool>? SettingsChanged;
    public event Action? ResetToDefaultsRequested;
    public event Action? CloseRequested;

    public ComicEffectsViewModel(
        EffectPresetRepository? presetRepo,
        AppSettings settings,
        LocalizationService loc,
        bool showReaderBg = true,
        LogService? logService = null)
    {
        _presetRepo = presetRepo;
        _settings = settings;
        _loc = loc;
        _log = logService;
        ShowReaderBg = showReaderBg;
        RefreshPresets();
    }

    public void RefreshPresets(string? selectName = null)
    {
        _suppressPresetApply = true;
        try
        {
            Presets.Clear();
            if (_presetRepo is not null)
            {
                try
                {
                    foreach (var p in _presetRepo.GetAll())
                        Presets.Add(p);
                }
                catch (Exception ex)
                {
                    LogWarn("No se pudieron cargar los presets de efectos", ex);
                }
            }

            if (!string.IsNullOrWhiteSpace(selectName))
                SelectedPresetIndex = Presets.ToList().FindIndex(p => string.Equals(p.Name, selectName, StringComparison.OrdinalIgnoreCase));
            else
                SelectedPresetIndex = -1;

            OnPropertyChanged(nameof(HasSelectedPreset));
        }
        finally
        {
            _suppressPresetApply = false;
        }
    }

    public void LoadFrom(ComicImageSettings s)
    {
        _suppressSync = true;
        Brightness = s.Brightness;
        Contrast = s.Contrast;
        Sharp = s.Sharp;
        Gamma = Math.Clamp(s.Gamma, 30, 250);
        BlackLevel = Math.Clamp(s.BlackLevel, -20, 25);
        Exposure = Math.Clamp(s.Exposure, -30, 30);
        TempOriginal = Math.Clamp(s.TempOriginal, 2000, 12000);
        TempIntended = Math.Clamp(s.TempIntended, 2000, 12000);
        Saturation = Math.Clamp(s.Saturation, 0, 200);
        AutoLevels = s.AutoLevels;
        AutoCrop = s.AutoCrop;
        WarmPaperFilter = s.WarmPaperFilter;
        GrayscaleCleanFilter = s.GrayscaleCleanFilter;
        InvertColorsFilter = s.InvertColorsFilter;
        if (ShowReaderBg)
            SyncBackgroundFields(s.ReaderBg);
        _suppressSync = false;
    }

    public ComicImageSettings ToSettings(ComicImageSettings? existing = null)
    {
        var s = existing?.Clone() ?? new ComicImageSettings();
        s.Brightness = Brightness;
        s.Contrast = Contrast;
        s.Sharp = Sharp;
        s.Gamma = Math.Clamp(Gamma, 30, 250);
        s.BlackLevel = Math.Clamp(BlackLevel, -20, 25);
        s.Exposure = Math.Clamp(Exposure, -30, 30);
        s.TempOriginal = Math.Clamp(TempOriginal, 2000, 12000);
        s.TempIntended = Math.Clamp(TempIntended, 2000, 12000);
        s.Saturation = Math.Clamp(Saturation, 0, 200);
        s.AutoLevels = AutoLevels;
        s.AutoCrop = AutoCrop;
        s.WarmPaperFilter = WarmPaperFilter;
        s.GrayscaleCleanFilter = GrayscaleCleanFilter;
        s.InvertColorsFilter = InvertColorsFilter;
        if (ShowReaderBg)
            s.ReaderBg = GetSelectedBgKey();
        return s;
    }

    partial void OnSelectedPresetIndexChanged(int value)
    {
        OnPropertyChanged(nameof(HasSelectedPreset));
        if (_suppressPresetApply || value < 0 || value >= Presets.Count) return;

        var preset = Presets[value].Settings;
        bool reRender = preset.AutoLevels != AutoLevels || preset.AutoCrop != AutoCrop;
        _suppressSync = true;
        Brightness = preset.Brightness;
        Contrast = preset.Contrast;
        Sharp = preset.Sharp;
        Gamma = Math.Clamp(preset.Gamma, 30, 250);
        BlackLevel = Math.Clamp(preset.BlackLevel, -20, 25);
        Exposure = Math.Clamp(preset.Exposure, -30, 30);
        TempOriginal = Math.Clamp(preset.TempOriginal, 2000, 12000);
        TempIntended = Math.Clamp(preset.TempIntended, 2000, 12000);
        Saturation = Math.Clamp(preset.Saturation, 0, 200);
        AutoLevels = preset.AutoLevels;
        AutoCrop = preset.AutoCrop;
        WarmPaperFilter = preset.WarmPaperFilter;
        GrayscaleCleanFilter = preset.GrayscaleCleanFilter;
        InvertColorsFilter = preset.InvertColorsFilter;
        _suppressSync = false;

        SettingsChanged?.Invoke(ToSettings(), reRender);
    }

    [RelayCommand]
    private void OpenSavePreset()
    {
        PresetNameInput = HasSelectedPreset ? Presets[SelectedPresetIndex].Name : "";
        IsSavePresetOpen = true;
    }

    [RelayCommand]
    private void ConfirmSavePreset()
    {
        if (_presetRepo is null || string.IsNullOrWhiteSpace(PresetNameInput)) return;
        try
        {
            var saved = _presetRepo.Save(PresetNameInput, ToSettings());
            IsSavePresetOpen = false;
            RefreshPresets(saved.Name);
        }
        catch (Exception ex)
        {
            LogWarn($"No se pudo guardar el preset '{PresetNameInput}'", ex);
        }
    }

    [RelayCommand]
    private void CancelSavePreset()
    {
        IsSavePresetOpen = false;
    }

    [RelayCommand]
    private void DeleteSelectedPreset()
    {
        if (_presetRepo is null || !HasSelectedPreset) return;
        try
        {
            _presetRepo.Delete(Presets[SelectedPresetIndex].Id);
            RefreshPresets();
        }
        catch (Exception ex)
        {
            LogWarn("No se pudo eliminar el preset seleccionado", ex);
        }
    }

    private void LogWarn(string message, Exception? ex = null)
    {
        if (_log is not null) _log.Warn("ComicEffects", message, ex);
        else Trace.TraceWarning(ex is null ? $"[ComicEffects] {message}" : $"[ComicEffects] {message}: {ex.Message}");
    }

    [RelayCommand]
    private void CloseEffects() => CloseRequested?.Invoke();

    [RelayCommand]
    private void ResetEffectSlider(string key)
    {
        switch (key)
        {
            case nameof(Brightness): Brightness = 100; break;
            case nameof(Contrast): Contrast = 100; break;
            case nameof(Sharp): Sharp = 0; break;
            case nameof(Gamma): Gamma = 100; break;
            case nameof(BlackLevel): BlackLevel = 0; break;
            case nameof(Exposure): Exposure = 0; break;
            case nameof(TempOriginal): TempOriginal = 6500; break;
            case nameof(TempIntended): TempIntended = 6500; break;
            case nameof(Saturation): Saturation = 100; break;
        }
    }

    [RelayCommand]
    private void ResetComicEffects()
    {
        if (ResetToDefaultsRequested is not null)
        {
            ResetToDefaultsRequested.Invoke();
        }
        else
        {
            var defs = ComicImageSettings.FromDefaults(_settings);
            LoadFrom(defs);
            SettingsChanged?.Invoke(defs, true);
        }
    }

    partial void OnBrightnessChanged(int value) => NotifyChanged(false);
    partial void OnContrastChanged(int value) => NotifyChanged(false);
    partial void OnSharpChanged(int value) => NotifyChanged(false);
    partial void OnGammaChanged(int value) => NotifyChanged(false);
    partial void OnBlackLevelChanged(int value) => NotifyChanged(false);
    partial void OnExposureChanged(int value) => NotifyChanged(false);
    partial void OnTempOriginalChanged(int value) => NotifyChanged(false);
    partial void OnTempIntendedChanged(int value) => NotifyChanged(false);
    partial void OnSaturationChanged(int value) => NotifyChanged(false);
    partial void OnAutoLevelsChanged(bool value) => NotifyChanged(true);
    partial void OnAutoCropChanged(bool value) => NotifyChanged(true);
    partial void OnWarmPaperFilterChanged(bool value) => NotifyChanged(false);
    partial void OnGrayscaleCleanFilterChanged(bool value) => NotifyChanged(false);
    partial void OnInvertColorsFilterChanged(bool value) => NotifyChanged(false);

    partial void OnComicReaderBgIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsComicReaderBgCustom));
        if (_suppressSync) return;
        if (value != 5)
        {
            _suppressSync = true;
            SyncBackgroundFields(GetSelectedBgKey());
            _suppressSync = false;
        }
        NotifyChanged(false);
    }

    partial void OnComicReaderBgColorChanged(Color value)
    {
        if (_suppressSync) return;
        _suppressSync = true;
        ComicReaderBgIndex = 5;
        _suppressSync = false;
        OnPropertyChanged(nameof(IsComicReaderBgCustom));
        NotifyChanged(false);
    }

    private void NotifyChanged(bool requiresReRender)
    {
        if (_suppressSync) return;
        SettingsChanged?.Invoke(ToSettings(), requiresReRender);
    }

    private string GetSelectedBgKey() => ComicReaderBgIndex switch
    {
        1 => "black",
        2 => "gray",
        3 => "white",
        4 => "cream",
        5 => $"#{ComicReaderBgColor.R:X2}{ComicReaderBgColor.G:X2}{ComicReaderBgColor.B:X2}",
        _ => "default"
    };

    private void SyncBackgroundFields(string? readerBg)
    {
        string bg = string.IsNullOrWhiteSpace(readerBg) ? _settings.ReaderBg : readerBg;
        ComicReaderBgIndex = bg switch
        {
            "default" or null or "" => 0,
            "black" => 1,
            "gray" => 2,
            "white" => 3,
            "cream" => 4,
            _ => 5
        };
        string hex = bg switch
        {
            "black" => "#000000",
            "gray" => "#404040",
            "white" => "#FFFFFF",
            "cream" => "#F5F0E1",
            "default" or null or "" => _settings.Theme == "light" ? "#e8e8ee" : "#0d0d16",
            _ when bg.StartsWith('#') => bg,
            _ => "#0d0d16"
        };
        ComicReaderBgColor = Color.TryParse(hex, out var c) ? c : Color.Parse("#0d0d16");
        OnPropertyChanged(nameof(IsComicReaderBgCustom));
    }
}
