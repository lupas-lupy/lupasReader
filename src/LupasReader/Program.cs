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
            PlatformService.AllowPrimaryInstanceForeground();
            string? fileArg = App.ResolveInitialFileArg(args);
            singleInstance.SendToPrimary(fileArg);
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
