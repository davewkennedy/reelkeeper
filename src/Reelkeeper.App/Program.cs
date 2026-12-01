using Avalonia;
using Reelkeeper.App.Startup;
using Reelkeeper.Hosting;
using Reelkeeper.App.Viewer;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Installer (Joseph): must be the very first call, before Avalonia starts. Handles install/uninstall hook
        // arguments only; no UpdateManager, no network (NF-N-001).
        Velopack.VelopackApp.Build().Run();

#if DEBUG
        // Development only: run on generated data instead of a real catalog (never compiled into a release build).
        if (args.Contains("--fake") || args.Any(a => a.StartsWith("--dev-") && a != "--dev-files" && a != "--dev-view" && a != "--dev-editor-real"))
            App.ConfigureServices = s => s.AddDevFakes().AddViewer();
        else
#endif
            App.ConfigureServices = s => s.AddReelkeeper().AddViewer();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
