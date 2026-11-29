namespace BarengIn.Infrastructure.Services;

/// <summary>Distance and Web Mercator (slippy map) math used by the map view and the "nearby" lists.</summary>
public static class GeoMath
{
    public const int TileSize = 256;
    private const double EarthRadiusKm = 6371.0;

    /// <summary>Straight-line (great-circle) distance between two points, in kilometres.</summary>
    public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        double dLat = ToRad(lat2 - lat1);
        double dLon = ToRad(lon2 - lon1);
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                 + Math.Cos(ToRad(lat1)) * Math.Cos(ToRad(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return EarthRadiusKm * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    /// <summary>"350 m away" under 1 km, "1.4 km away" otherwise.</summary>
    public static string DistanceText(double km) =>
        km < 1
            ? $"{Math.Max(50, Math.Round(km * 1000 / 50) * 50):0} m"
            : km.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " km";

    /// <summary>Rough minutes for a car to cover the distance in campus traffic (about 20 km/h, at least 1 minute).</summary>
    public static int EtaMinutes(double km) => Math.Max(1, (int)Math.Round(km / 20.0 * 60));

    /// <summary>World pixel X of a longitude at a zoom level (256 px tiles).</summary>
    public static double LonToPixelX(double lon, int zoom) =>
        (lon + 180.0) / 360.0 * TileSize * Math.Pow(2, zoom);

    /// <summary>World pixel Y of a latitude at a zoom level (256 px tiles).</summary>
    public static double LatToPixelY(double lat, int zoom)
    {
        double clamped = Math.Clamp(lat, -85.05112878, 85.05112878);
        double sin = Math.Sin(ToRad(clamped));
        return (0.5 - Math.Log((1 + sin) / (1 - sin)) / (4 * Math.PI)) * TileSize * Math.Pow(2, zoom);
    }

    public static double PixelXToLon(double x, int zoom) =>
        x / (TileSize * Math.Pow(2, zoom)) * 360.0 - 180.0;

    public static double PixelYToLat(double y, int zoom)
    {
        double n = Math.PI - 2.0 * Math.PI * y / (TileSize * Math.Pow(2, zoom));
        return 180.0 / Math.PI * Math.Atan(Math.Sinh(n));
    }

    /// <summary>
    /// The highest zoom (between min and max) at which every point fits inside a viewport of the
    /// given size with some padding. Used to frame the rider, the destination and nearby drivers.
    /// </summary>
    public static int FitZoom(IEnumerable<(double Lat, double Lon)> points, double width, double height, int minZoom = 12, int maxZoom = 17, double padding = 48)
    {
        var list = points.ToList();
        if (list.Count <= 1 || width <= 0 || height <= 0)
        {
            return Math.Min(maxZoom, 16);
        }

        for (int z = maxZoom; z > minZoom; z--)
        {
            double minX = list.Min(p => LonToPixelX(p.Lon, z));
            double maxX = list.Max(p => LonToPixelX(p.Lon, z));
            double minY = list.Min(p => LatToPixelY(p.Lat, z));
            double maxY = list.Max(p => LatToPixelY(p.Lat, z));
            if (maxX - minX <= width - 2 * padding && maxY - minY <= height - 2 * padding)
            {
                return z;
            }
        }

        return minZoom;
    }

    private static double ToRad(double deg) => deg * Math.PI / 180.0;
}
