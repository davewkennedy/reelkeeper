using Avalonia;
using Avalonia.Headless;
using Reelkeeper.App.Tests;
using Reelkeeper.App.Viewer;
using Reelkeeper.Hosting;

// tool "ui": Avalonia.Headless flows on the real Reelkeeper.App views over the REAL services (AddReelkeeper, as in
// production) and a synthetic catalog (owner of this setup: Boomhauer). Tests tag themselves like this; the display
// name is what tools/test-all reads:
//   [AvaloniaFact(DisplayName = "[ui:BRW-F-001] Grid shows tiles with an accessible name and duration")]
[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]

namespace Reelkeeper.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        Reelkeeper.App.App.ConfigureServices = s => s.AddReelkeeper().AddViewer();
        return AppBuilder.Configure<Reelkeeper.App.App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }
}
