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

    /// <summary>
    /// Descarga el modelo de traducción cargado. Puede bloquear al llamante hasta ~3 s
    /// si hay una traducción en curso; no debe invocarse directamente desde el hilo de UI
    /// (preferir <see cref="UnloadCurrentModelAsync"/>).
    /// </summary>
    void UnloadCurrentModel();

    /// <summary>
    /// Descarga el modelo de traducción cargado de forma asíncrona sin bloquear el hilo llamante.
    /// Si hay una traducción en curso, espera brevemente y si no obtiene el candado pospone la descarga.
    /// </summary>
    Task UnloadCurrentModelAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.Run(UnloadCurrentModel, ct);
    }
}
