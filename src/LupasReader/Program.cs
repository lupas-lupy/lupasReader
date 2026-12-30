using System.Diagnostics;
using Avalonia;
using LupasReader.Services;

namespace LupasReader;

internal static class Program
{
    internal static SingleInstanceService? SingleInstance { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        using var singleInstance = SingleInstanceService.Acquire();
        if (!singleInstance.IsPrimaryInstance)
        {
            if (App.IsResetArg(args))
                Trace.TraceWarning("[Program] '--reset' ignorado: ya existe una instancia principal en ejecución.");

            PlatformService.AllowPrimaryInstanceForeground();
            string? fileArg = App.ResolveInitialFileArg(args);
            if (!singleInstance.SendToPrimary(fileArg) && !singleInstance.SendToPrimary(fileArg, timeoutMs: 2500))
                Trace.TraceWarning($"[Program] No se pudo enviar la solicitud a la instancia principal (arg='{fileArg ?? "(activar)"}').");
            return;
        }

        SingleInstance = singleInstance;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
