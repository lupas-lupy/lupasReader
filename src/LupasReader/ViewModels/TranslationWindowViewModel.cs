using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LupasReader.Services;
using LupasReader.Services.Translation;

namespace LupasReader.ViewModels;

public sealed class TranslationTargetOption
{
    public string Id { get; }
    public string DisplayName { get; }
    public DiscoveredTranslationModel? DirectModel { get; }
    public DiscoveredBridgePair? BridgePair { get; }
    public bool IsNllb => DirectModel?.Descriptor.Kind == TranslationModelKind.Nllb200;

    public TranslationTargetOption(
        string id,
        string displayName,
        DiscoveredTranslationModel? directModel = null,
        DiscoveredBridgePair? bridgePair = null)
    {
        Id = id;
        DisplayName = displayName;
        DirectModel = directModel;
        BridgePair = bridgePair;
    }

    public override string ToString() => DisplayName;
}

public sealed partial class TranslationWindowViewModel : ViewModelBase
{
    private readonly ITranslationService _translationService;
    private readonly LocalizationService _loc;
    private CancellationTokenSource? _cts;

    public LocalizationService Loc => _loc;
    public Action<string>? CopyToClipboardRequested { get; set; }

    public ObservableCollection<TranslationTargetOption> Targets { get; } = [];
    public ObservableCollection<NllbLanguageOption> NllbLanguages { get; } = [];

    [ObservableProperty] private TranslationTargetOption? _selectedTarget;
    [ObservableProperty] private NllbLanguageOption? _selectedNllbSource;
    [ObservableProperty] private NllbLanguageOption? _selectedNllbTarget;
    [ObservableProperty] private string _originalText = "";
    [ObservableProperty] private string _translatedText = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private bool _isTranslating;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _isIndeterminate = true;

    public bool IsNllbSelected => SelectedTarget?.IsNllb == true;

    public TranslationWindowViewModel(ITranslationService translationService, LocalizationService loc)
    {
        _translationService = translationService;
        _loc = loc;

        foreach (var lang in TranslationModelCatalog.NllbLanguages)
            NllbLanguages.Add(lang);

        SelectedNllbSource = NllbLanguages.FirstOrDefault(l => l.ShortCode == "en") ?? NllbLanguages.FirstOrDefault();
        SelectedNllbTarget = NllbLanguages.FirstOrDefault(l => l.ShortCode == "es") ?? NllbLanguages.FirstOrDefault();
    }

    partial void OnSelectedTargetChanged(TranslationTargetOption? value)
    {
        OnPropertyChanged(nameof(IsNllbSelected));
    }

    public void RefreshTargets(TranslationModelInventory inventory, string? preferredTargetId = null)
    {
        Targets.Clear();

        foreach (var model in inventory.Models)
        {
            if (model.Descriptor.Kind == TranslationModelKind.OpusMt)
            {
                Targets.Add(new TranslationTargetOption(
                    id: model.Descriptor.Id,
                    displayName: model.Descriptor.DisplayName,
                    directModel: model));
            }
        }

        foreach (var bridge in inventory.BridgePairs)
        {
            string label = $"{bridge.SourceLang.ToUpperInvariant()} → {bridge.TargetLang.ToUpperInvariant()} ({_loc["epub.translateLocalBridgeSuffix"]})";
            Targets.Add(new TranslationTargetOption(
                id: $"bridge:{bridge.SourceLang}-{bridge.TargetLang}",
                displayName: label,
                bridgePair: bridge));
        }

        if (inventory.NllbModel is { } nllb)
        {
            Targets.Add(new TranslationTargetOption(
                id: nllb.Descriptor.Id,
                displayName: nllb.Descriptor.DisplayName,
                directModel: nllb));
        }

        if (!string.IsNullOrEmpty(preferredTargetId))
        {
            SelectedTarget = Targets.FirstOrDefault(t =>
                string.Equals(t.Id, preferredTargetId, StringComparison.OrdinalIgnoreCase))
                ?? Targets.FirstOrDefault();
        }
        else
        {
            SelectedTarget ??= Targets.FirstOrDefault();
        }
    }

    public void StartTranslation(
        string text,
        TranslationModelInventory inventory,
        string? targetId,
        string? nllbSrcShort = null,
        string? nllbTgtShort = null)
    {
        RefreshTargets(inventory, targetId);

        if (!string.IsNullOrEmpty(nllbSrcShort))
            SelectedNllbSource = NllbLanguages.FirstOrDefault(l => l.ShortCode == nllbSrcShort) ?? SelectedNllbSource;
        if (!string.IsNullOrEmpty(nllbTgtShort))
            SelectedNllbTarget = NllbLanguages.FirstOrDefault(l => l.ShortCode == nllbTgtShort) ?? SelectedNllbTarget;

        OriginalText = text.Trim();
        _ = RunTranslationAsync();
    }

    [RelayCommand]
    private async Task TranslateAsync()
    {
        await RunTranslationAsync();
    }

    [RelayCommand]
    public void Cancel()
    {
        _cts?.Cancel();
    }

    [RelayCommand]
    private void SwapNllbLanguages()
    {
        var tmp = SelectedNllbSource;
        SelectedNllbSource = SelectedNllbTarget;
        SelectedNllbTarget = tmp;
    }

    [RelayCommand]
    private void CopyTranslation()
    {
        if (string.IsNullOrWhiteSpace(TranslatedText)) return;
        CopyToClipboardRequested?.Invoke(TranslatedText);
        StatusText = _loc["translation.copied"];
    }

    private async Task RunTranslationAsync()
    {
        if (SelectedTarget is null || string.IsNullOrWhiteSpace(OriginalText))
            return;

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        IsTranslating = true;
        IsIndeterminate = true;
        ProgressValue = 0;
        TranslatedText = "";
        StatusText = _loc["translation.translating"];

        try
        {
            var req = new TranslationRequest(
                Text: OriginalText,
                DirectModel: SelectedTarget.DirectModel,
                BridgePair: SelectedTarget.BridgePair,
                NllbSourceCode: SelectedTarget.IsNllb ? SelectedNllbSource?.NllbCode : null,
                NllbTargetCode: SelectedTarget.IsNllb ? SelectedNllbTarget?.NllbCode : null);

            var progress = new Progress<TranslationProgress>(p =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (p.TotalSegments > 0)
                    {
                        IsIndeterminate = false;
                        ProgressValue = Math.Clamp(p.CompletedSegments * 100.0 / p.TotalSegments, 0, 100);
                    }
                    if (!string.IsNullOrEmpty(p.PartialText))
                        TranslatedText = p.PartialText;
                });
            });

            string result = await _translationService.TranslateAsync(req, progress, ct);
            TranslatedText = result;
            ProgressValue = 100;
            IsIndeterminate = false;
            StatusText = _loc["translation.done"];
        }
        catch (OperationCanceledException)
        {
            StatusText = _loc["translation.cancelled"];
        }
        catch (Exception ex)
        {
            StatusText = _loc.Translate("translation.error", ("msg", ex.Message));
        }
        finally
        {
            IsTranslating = false;
        }
    }
}
