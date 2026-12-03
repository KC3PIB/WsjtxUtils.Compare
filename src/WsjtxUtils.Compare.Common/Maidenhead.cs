namespace WsjtxUtils.Compare.Common;

internal static class Maidenhead
{
    public static bool TryGetCenter(string locator, out (double Lat, double Lon) center)
    {
        locator = locator.Trim().ToUpperInvariant();
        center = default;
        if (locator.Length is not (4 or 6 or 8) || !PairInRange(0, 'A', 'R') ||
            !PairInRange(2, '0', '9') || (locator.Length >= 6 && !PairInRange(4, 'A', 'X')) ||
            (locator.Length == 8 && !PairInRange(6, '0', '9')))
            return false;

        double lon = (locator[0] - 'A') * 20 + (locator[2] - '0') * 2 - 180;
        double lat = (locator[1] - 'A') * 10 + locator[3] - '0' - 90;
        double lonWidth = 2;
        double latWidth = 1;
        if (locator.Length >= 6)
        {
            lonWidth /= 24;
            latWidth /= 24;
            lon += (locator[4] - 'A') * lonWidth;
            lat += (locator[5] - 'A') * latWidth;
        }
        if (locator.Length == 8)
        {
            lonWidth /= 10;
            latWidth /= 10;
            lon += (locator[6] - '0') * lonWidth;
            lat += (locator[7] - '0') * latWidth;
        }
        center = (lat + latWidth / 2, lon + lonWidth / 2);
        return true;

        bool PairInRange(int index, char min, char max) =>
            locator[index] >= min && locator[index] <= max && locator[index + 1] >= min && locator[index + 1] <= max;
    }

    public static (double Km, double? Bearing)? Path(string origin, string destination)
    {
        if (!TryGetCenter(origin, out var from) || !TryGetCenter(destination, out var to))
            return null;
        return Path(from, to);
    }

    public static (double Km, double? Bearing) Path((double Lat, double Lon) from, (double Lat, double Lon) to)
    {
        const double radians = Math.PI / 180;
        var fromLat = from.Lat * radians;
        var toLat = to.Lat * radians;
        var deltaLon = (to.Lon - from.Lon) * radians;
        var sinLat = Math.Sin((toLat - fromLat) / 2);
        var sinLon = Math.Sin(deltaLon / 2);
        var a = sinLat * sinLat + Math.Cos(fromLat) * Math.Cos(toLat) * sinLon * sinLon;
        var distance = 6371 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
        var x = Math.Cos(fromLat) * Math.Sin(toLat) - Math.Sin(fromLat) * Math.Cos(toLat) * Math.Cos(deltaLon);
        var y = Math.Sin(deltaLon) * Math.Cos(toLat);
        var bearing = (Math.Atan2(y, x) / radians + 360) % 360;
        return (distance, distance < 0.001 || Math.Abs(x) + Math.Abs(y) < 1e-12 ? null : bearing);
    }
}
