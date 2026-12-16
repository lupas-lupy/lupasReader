using System;
using System.Threading;
using System.Threading.Tasks;

namespace LupasReader.Services.Translation;

public sealed record TranslationProgress(
    int CompletedSegments,
    int TotalSegments,
    string PartialText);

public sealed record TranslationRequest(
    string Text,
    DiscoveredTranslationModel? DirectModel = null,
    DiscoveredBridgePair? BridgePair = null,
    string? NllbSourceCode = null,
    string? NllbTargetCode = null);

public interface ITranslationService : IDisposable
{
    Task<string> TranslateAsync(
        TranslationRequest request,
        IProgress<TranslationProgress>? progress = null,
        CancellationToken ct = default);

    void UnloadCurrentModel();
}
