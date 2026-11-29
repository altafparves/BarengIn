using Avalonia;
using Avalonia.Headless;
using BarengIn.Desktop;

[assembly: AvaloniaTestApplication(typeof(BarengIn.Desktop.Tests.TestAppBuilder))]

namespace BarengIn.Desktop.Tests;

public class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp()
    {
        // The test host has no network: draw the offline map instead of fetching tiles.
        BarengIn.Desktop.Controls.MapView.TilesEnabled = false;
        return Configure();
    }

    private static AppBuilder Configure() => AppBuilder.Configure<App>()
        .WithInterFont()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
