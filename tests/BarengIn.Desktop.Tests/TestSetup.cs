using System.Runtime.CompilerServices;

namespace BarengIn.Desktop.Tests;

internal static class TestSetup
{
    /// <summary>
    /// Keep tests independent of the developer's machine: a Google Maps key in .env.local
    /// must not send route and place tests to Google instead of their fakes.
    /// </summary>
    [ModuleInitializer]
    internal static void DisableGoogleMaps() =>
        BarengIn.Infrastructure.Services.RouteApiService.GoogleMapsEnabled = false;
}
