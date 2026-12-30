using System.Diagnostics;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using LupasReader.Views;
using Microsoft.Extensions.DependencyInjection;

namespace LupasReader;

public partial class App : Application
{
    public IServiceProvider? Services { get; private set; }
    private UnhandledExceptionEventHandler? _unhandledExceptionHandler;
    private EventHandler<UnobservedTaskExceptionEventArgs>? _unobservedTaskExceptionHandler;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var args = (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Args;
        bool isReset = IsResetArg(args);
        if (isReset)
            AppDatabase.DeleteDatabaseFiles();

        var sc = new ServiceCollection();
        ConfigureServices(sc);
        Services = sc.BuildServiceProvider();

        var settings = Services.GetRequiredService<AppSettings>();
        var logService = Services.GetRequiredService<LogService>();
        // SHL-14 / SHL-31: guardar referencias a los handlers estáticos y volcar traza de crash.
        _unhandledExceptionHandler = (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            logService.Error("AppDomain", $"Unhandled exception (IsTerminating={e.IsTerminating})", ex);
            logService.Flush(500);
            string logDir = Path.GetDirectoryName(logService.GetCurrentLogPath()) ?? "";
            TryWriteCrashReport(logDir, ex, e.IsTerminating);
        };
        _unobservedTaskExceptionHandler = (_, e) =>
            logService.Error("TaskScheduler", "Unobserved task exception", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += _unhandledExceptionHandler;
        TaskScheduler.UnobservedTaskException += _unobservedTaskExceptionHandler;
        ApplyTheme(settings.Theme);

        var thumbCacheRepo = Services.GetRequiredService<ThumbnailCacheRepository>();
        // HIG-01: la purga de huérfanos ya no traga el error en un catch {}.
        _ = Task.Run(() => PurgeThumbnailCache(thumbCacheRepo, logService));

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string? initialFile = isReset ? null : ResolveInitialFileArg(desktop.Args, logService);
            var vm = Services.GetRequiredService<MainWindowViewModel>();
            vm.ThemeApplyRequested += ApplyTheme;

            var win = new MainWindow(vm, settings);
            desktop.MainWindow = win;
            desktop.ShutdownRequested += (_, _) =>
            {
                vm.ThemeApplyRequested -= ApplyTheme;
                if (_unhandledExceptionHandler is not null)
                {
                    AppDomain.CurrentDomain.UnhandledException -= _unhandledExceptionHandler;
                    _unhandledExceptionHandler = null;
                }
                if (_unobservedTaskExceptionHandler is not null)
                {
                    TaskScheduler.UnobservedTaskException -= _unobservedTaskExceptionHandler;
                    _unobservedTaskExceptionHandler = null;
                }
                var sp = Services;
                Services = null;
                DisposeShutdownResources(sp, vm, Program.SingleInstance, logService);
            };

            Task initSessionTask = ObserveInitializeSessionAsync(vm, initialFile, logService);

            Program.SingleInstance?.StartListening(
                incomingPath =>
                {
                    Dispatcher.UIThread.Post(async () =>
                    {
                        try
                        {
                            // SHL-14: esperar a que termine la inicialización de sesión antes de
                            // abrir un archivo recibido por IPC para evitar carreras con Tabs.
                            await initSessionTask;
                            PlatformService.BringWindowToFront(win);

                            if (!string.IsNullOrWhiteSpace(incomingPath) &&
                                ((File.Exists(incomingPath) && ComicSourceHelpers.IsSupportedComicFile(incomingPath)) ||
                                 Directory.Exists(incomingPath)))
                            {
                                await vm.OpenComicAsync(incomingPath, openInNewTabIfReading: true);
                                PlatformService.BringWindowToFront(win);
                            }
                        }
                        catch (Exception ex)
                        {
                            logService.Error("SingleInstance", "Error handling incoming IPC path", ex);
                        }
                    });
                },
                ex => logService.Warn("SingleInstance", "IPC listener error", ex));
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>CONC-04: la inicialización de sesión no puede quedar como task
    /// no observada; sus excepciones se loguean en el arranque.</summary>
    private static async Task ObserveInitializeSessionAsync(MainWindowViewModel vm, string? initialFile, LogService log)
    {
        try
        {
            await vm.InitializeSessionAsync(initialFile);
        }
        catch (Exception ex)
        {
            log.Error("Startup", "Error inicializando la sesión de pestañas", ex);
        }
    }

    /// <summary>
    /// HIG-02: ejecuta un paso de shutdown (o de limpieza) sin propagar
    /// excepciones; cada fallo queda registrado en el log. Si no hay
    /// LogService, el rastro va a Trace (best-effort en shutdown).
    /// </summary>
    internal static void RunGuarded(string what, Action step, LogService? log, string source = "Shutdown")
    {
        try { step(); }
        catch (Exception ex)
        {
            if (log is not null)
                log.Error(source, $"Fallo en {what}", ex);
            else
                Trace.WriteLine($"[{source}] Fallo en {what}: {ex}");
        }
    }

    /// <summary>HIG-01: purga de thumbnails huérfanos en background; el fallo
    /// se registra en vez de tragarse en un catch {}.</summary>
    internal static void PurgeThumbnailCache(ThumbnailCacheRepository repo, LogService? log)
        => RunGuarded("PurgeOrphansNotInLibrary", () => repo.PurgeOrphansNotInLibrary(), log, source: "Startup");

    internal static void DisposeShutdownResources(
        IServiceProvider? services,
        MainWindowViewModel? vm,
        SingleInstanceService? singleInstance = null,
        LogService? log = null)
    {
        // HIG-02: cada paso queda registrado si falla (antes: catch {} × 4,
        // pérdida silenciosa de posición/orden si SaveAllOnShutdown fallaba).
        RunGuarded("SaveAllOnShutdown", () => vm?.SaveAllOnShutdown(), log);
        RunGuarded("Dispose MainWindowViewModel", () => vm?.Dispose(), log);
        RunGuarded("Dispose SingleInstanceService", () => singleInstance?.Dispose(), log);
        RunGuarded("Dispose ServiceProvider", () => (services as IDisposable)?.Dispose(), log);
    }

    public void ApplyTheme(string theme)
    {
        RequestedThemeVariant = string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase)
            ? ThemeVariant.Light
            : ThemeVariant.Dark;
    }

    internal static bool IsResetArg(string[]? args)
        => args is not null && args.Any(a => string.Equals(a, "--reset", StringComparison.OrdinalIgnoreCase));

    internal static string? ResolveInitialFileArg(string[]? args, LogService? log = null)
    {
        if (args is null || args.Length == 0 || IsResetArg(args)) return null;
        foreach (var raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.StartsWith("--", StringComparison.Ordinal))
                continue;
            try
            {
                var full = Path.GetFullPath(raw);
                if ((File.Exists(full) && ComicSourceHelpers.IsSupportedComicFile(full)) || Directory.Exists(full))
                    return full;
            }
            catch (Exception ex)
            {
                if (log is not null)
                    log.Warn("Startup", $"Invalid initial CLI path argument '{raw}'", ex);
                else
                    System.Diagnostics.Trace.TraceWarning($"[Startup] Invalid initial CLI path argument '{raw}': {ex}");
            }
        }
        return null;
    }

    public static void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<AppDatabase>();
        services.AddSingleton<SettingsRepository>();
        services.AddSingleton<LibraryRepository>();
        services.AddSingleton<ThumbnailCacheRepository>();
        services.AddSingleton<SessionRepository>();
        services.AddSingleton<EbookAnnotationRepository>();
        services.AddSingleton<EffectPresetRepository>();
        services.AddSingleton<ExplorerRepository>();
        services.AddSingleton<ShortcutRepository>();
        services.AddSingleton(sp => sp.GetRequiredService<SettingsRepository>().Load());

        services.AddSingleton<LogService>();
        services.AddSingleton(sp => LupasReader.Services.Epub.TtsServiceFactory.Create(sp.GetRequiredService<LogService>()));
        services.AddSingleton(sp => new LupasReader.Services.Ocr.HybridOcrService(logService: sp.GetRequiredService<LogService>()));
        services.AddSingleton<LupasReader.Services.Ocr.IOcrService>(sp => sp.GetRequiredService<LupasReader.Services.Ocr.HybridOcrService>());
        services.AddSingleton<LupasReader.Services.Translation.ITranslationService, LupasReader.Services.Translation.OnnxTranslationService>();
        services.AddSingleton<LupasReader.Services.Epub.DictionaryService>();
        services.AddSingleton<LocalizationService>();
        services.AddSingleton<ShortcutService>();
        services.AddSingleton<ImageProcessingService>();
        services.AddSingleton<ExplorerCoverService>();
        services.AddSingleton<CbzExportService>();
        services.AddSingleton<EpubExportService>();
        services.AddSingleton<PdfExportService>();

        services.AddSingleton<LibraryViewModel>();
        services.AddSingleton<ExplorerViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<HelpDialogViewModel>();
        services.AddSingleton<ExportDialogViewModel>();
        services.AddSingleton<BatchExportViewModel>();
        services.AddSingleton<MainWindowViewModel>();
    }

    internal static string? TryWriteCrashReport(string logDirectory, Exception? ex, bool isTerminating)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(logDirectory))
                return null;
            Directory.CreateDirectory(logDirectory);
            string path = Path.Combine(logDirectory, $"crash-{DateTime.UtcNow:yyyyMMdd-HHmmss}.log");
            string content =
                $"TimestampUtc: {DateTime.UtcNow:O}{Environment.NewLine}" +
                $"IsTerminating: {isTerminating}{Environment.NewLine}" +
                $"Exception: {ex?.GetType().FullName ?? "(null)"}{Environment.NewLine}" +
                $"Message: {ex?.Message ?? "(none)"}{Environment.NewLine}" +
                $"StackTrace:{Environment.NewLine}{ex}{Environment.NewLine}";
            File.WriteAllText(path, content);
            return path;
        }
        catch
        {
            return null;
        }
    }
}
