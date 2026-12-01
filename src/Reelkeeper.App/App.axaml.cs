using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.App.Shell.Views;
using Reelkeeper.App.Startup;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.App;

public sealed class App : Application
{
    /// <summary>Set by Program (or a test) before the window opens: registers Core/Catalog/Media (and the Viewer's slots).</summary>
    public static Action<IServiceCollection>? ConfigureServices { get; set; }
    public static IServiceProvider Services { get; private set; } = null!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        var services = new ServiceCollection();
        ConfigureServices?.Invoke(services);
        services.AddShell();
        Services = services.BuildServiceProvider();

        var argv = Environment.GetCommandLineArgs();   // --open <catalog folder>: open it at start (used by tests and screenshots)
        var openAt = Array.IndexOf(argv, "--open");
        if (openAt >= 0 && openAt + 1 < argv.Length)
        {
            try { Services.GetRequiredService<Reelkeeper.Core.Services.ICatalogService>().Open(argv[openAt + 1]); } catch { }
        }

#if DEBUG
        var viewAt = Array.IndexOf(argv, "--dev-view");   // screenshots: open this item in the viewer a moment after start
        if (viewAt >= 0 && viewAt + 1 < argv.Length && long.TryParse(argv[viewAt + 1], out var viewId))
        {
            var t = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            t.Tick += (_, _) => { t.Stop(); Services.GetRequiredService<Services.ICenterModeService>().OpenViewer(new Reelkeeper.Core.Model.ItemId(viewId)); };
            t.Start();
        }
#endif

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
#if DEBUG
            desktop.MainWindow = Dev.DevWindows.For(Environment.GetCommandLineArgs(), Services)
                ?? new MainWindow { DataContext = Services.GetRequiredService<MainWindowViewModel>() };
#else
            desktop.MainWindow = new MainWindow { DataContext = Services.GetRequiredService<MainWindowViewModel>() };
#endif
        base.OnFrameworkInitializationCompleted();
    }
}
