using SchoolManagement.Api.Modules.Attendance;
using SchoolManagement.Domain.Transport;

namespace SchoolManagement.Api.Modules.Transport;

/// <summary>Map arithmetic and fee proration for TRN, kept free of the database so it can be tested on its own.</summary>
public static class TransportGeo
{
    /// <summary>Speed assumed for an ETA when the bus is stopped or crawling in traffic (Dhaka average).</summary>
    public const double MinimumEtaSpeedKmh = 15;

    public static double Distance(double lat1, double lng1, double lat2, double lng2) => StaffAttendanceService.DistanceMetres(lat1, lng1, lat2, lng2);

    /// <summary>Metres from a point to the segment A–B (flat-earth projection, accurate at city scale).</summary>
    public static double DistanceToSegment(double lat, double lng, double aLat, double aLng, double bLat, double bLng)
    {
        const double metresPerDegree = 111_320;
        var k = Math.Cos(lat * Math.PI / 180);
        double px = lng * metresPerDegree * k, py = lat * metresPerDegree;
        double ax = aLng * metresPerDegree * k, ay = aLat * metresPerDegree, bx = bLng * metresPerDegree * k, by = bLat * metresPerDegree;
        double dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy;
        var t = len == 0 ? 0 : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / len, 0, 1);
        double cx = ax + t * dx - px, cy = ay + t * dy - py;
        return Math.Sqrt(cx * cx + cy * cy);
    }

    /// <summary>Metres from a point to a route drawn through its stops in order; null when fewer than two stops have a position.</summary>
    public static double? DistanceToRoute(double lat, double lng, IReadOnlyList<(double Lat, double Lng)> path)
    {
        if (path.Count < 2) return null;
        var best = double.MaxValue;
        for (var i = 0; i < path.Count - 1; i++)
            best = Math.Min(best, DistanceToSegment(lat, lng, path[i].Lat, path[i].Lng, path[i + 1].Lat, path[i + 1].Lng));
        return best;
    }

    /// <summary>Minutes to cover <paramref name="metres"/> at the current speed (never slower than <see cref="MinimumEtaSpeedKmh"/>).</summary>
    public static int EtaMinutes(double metres, double? speedKmh)
    {
        var speed = Math.Max(speedKmh ?? 0, MinimumEtaSpeedKmh);
        return (int)Math.Ceiling(metres / 1000 / speed * 60);
    }

    /// <summary>Morning runs pick up from stop 1 towards school; the afternoon run drops in reverse order.</summary>
    public static TripLeg LegAt(TimeOnly localTime) => localTime.Hour < 12 ? TripLeg.Morning : TripLeg.Afternoon;

    public static IReadOnlyList<T> InLegOrder<T>(IEnumerable<T> stops, Func<T, int> sequence, TripLeg leg) =>
        leg == TripLeg.Morning ? stops.OrderBy(sequence).ToList() : stops.OrderByDescending(sequence).ToList();

    /// <summary>
    /// Road-ish distance from the bus to a stop further along the run: straight to the next stop, then stop to stop.
    /// Null when a stop on the way has no position.
    /// </summary>
    public static double? DistanceAlong(double lat, double lng, IReadOnlyList<(double? Lat, double? Lng)> remaining, int targetIndex)
    {
        if (targetIndex < 0 || targetIndex >= remaining.Count || remaining.Take(targetIndex + 1).Any(s => s.Lat is null || s.Lng is null)) return null;
        var total = Distance(lat, lng, remaining[0].Lat!.Value, remaining[0].Lng!.Value);
        for (var i = 1; i <= targetIndex; i++)
            total += Distance(remaining[i - 1].Lat!.Value, remaining[i - 1].Lng!.Value, remaining[i].Lat!.Value, remaining[i].Lng!.Value);
        return total;
    }

    /// <summary>TRN-03: the share of a monthly fee for the days of the month the service was used (calendar days).</summary>
    public static (int Days, decimal Amount) Prorate(decimal monthlyFee, DateOnly from, DateOnly? to, int year, int month)
    {
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var start = from > first ? from : first;
        var end = to is { } t && t < last ? t : last;
        if (end < start) return (0, 0);
        var days = end.DayNumber - start.DayNumber + 1;
        var amount = days == last.Day ? monthlyFee : Math.Round(monthlyFee * days / last.Day, 2);
        return (days, amount);
    }

    /// <summary>Reads what a scanner sends: the ID-card QR ("SMS-ID:card:admission"), or else the raw RFID / admission number.</summary>
    public static (ScanMethod Method, string Value) ParseScan(string code)
    {
        var c = code.Trim();
        if (c.StartsWith("SMS-ID:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = c.Split(':');
            return (ScanMethod.Qr, parts[^1]);
        }
        return (ScanMethod.Rfid, c);
    }
}
