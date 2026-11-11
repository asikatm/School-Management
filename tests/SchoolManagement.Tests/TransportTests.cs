using SchoolManagement.Api.Modules.Transport;
using SchoolManagement.Domain.Transport;

namespace SchoolManagement.Tests;

public class TransportTests
{
    [Fact]
    public void A_full_month_is_charged_the_whole_fee()
    {
        var (days, amount) = TransportGeo.Prorate(1500, new DateOnly(2026, 1, 1), null, 2026, 11);
        Assert.Equal(30, days);
        Assert.Equal(1500m, amount);
    }

    [Fact]
    public void Starting_mid_month_is_charged_by_calendar_days()
    {
        var (days, amount) = TransportGeo.Prorate(1500, new DateOnly(2026, 11, 16), null, 2026, 11);
        Assert.Equal(15, days);
        Assert.Equal(750m, amount);
    }

    [Fact]
    public void A_route_change_splits_the_month_without_gaps()
    {
        // Old route to 10 Nov, new route from 11 Nov: 10 + 20 days = the whole month.
        var oldPart = TransportGeo.Prorate(1200, new DateOnly(2026, 9, 1), new DateOnly(2026, 11, 10), 2026, 11);
        var newPart = TransportGeo.Prorate(1800, new DateOnly(2026, 11, 11), null, 2026, 11);
        Assert.Equal(30, oldPart.Days + newPart.Days);
        Assert.Equal(400m, oldPart.Amount);
        Assert.Equal(1200m, newPart.Amount);
    }

    [Fact]
    public void A_service_outside_the_month_costs_nothing()
    {
        Assert.Equal((0, 0m), TransportGeo.Prorate(1500, new DateOnly(2026, 12, 1), null, 2026, 11));
        Assert.Equal((0, 0m), TransportGeo.Prorate(1500, new DateOnly(2026, 1, 1), new DateOnly(2026, 10, 31), 2026, 11));
    }

    [Fact]
    public void February_in_a_leap_year_has_29_days()
    {
        var (days, amount) = TransportGeo.Prorate(2900, new DateOnly(2028, 2, 15), null, 2028, 2);
        Assert.Equal(15, days);
        Assert.Equal(1500m, amount);
    }

    [Fact]
    public void Distance_to_a_segment_uses_the_nearest_point_on_it()
    {
        // Segment along a line of latitude in Dhaka; a point ~111 m north of its middle.
        var d = TransportGeo.DistanceToSegment(23.801, 90.405, 23.800, 90.400, 23.800, 90.410);
        Assert.InRange(d, 105, 117);
        // Beyond the end the distance is to the end point.
        var end = TransportGeo.DistanceToSegment(23.800, 90.420, 23.800, 90.400, 23.800, 90.410);
        Assert.InRange(end, TransportGeo.Distance(23.800, 90.420, 23.800, 90.410) - 5, TransportGeo.Distance(23.800, 90.420, 23.800, 90.410) + 5);
    }

    [Fact]
    public void Off_route_needs_two_located_stops()
    {
        Assert.Null(TransportGeo.DistanceToRoute(23.8, 90.4, [(23.8, 90.4)]));
        var on = TransportGeo.DistanceToRoute(23.8005, 90.405, [(23.800, 90.400), (23.801, 90.410), (23.81, 90.41)]);
        Assert.NotNull(on);
        Assert.True(on < 100);
    }

    [Theory]
    [InlineData(5000, 30.0, 10)] // 5 km at 30 km/h
    [InlineData(5000, 0.0, 20)]  // standing still: assume 15 km/h
    [InlineData(5000, null, 20)]
    [InlineData(100, 40.0, 1)]
    public void Eta_never_assumes_less_than_city_speed(double metres, double? speed, int expected) =>
        Assert.Equal(expected, TransportGeo.EtaMinutes(metres, speed));

    [Fact]
    public void Morning_runs_forward_and_afternoon_runs_reverse()
    {
        Assert.Equal(TripLeg.Morning, TransportGeo.LegAt(new TimeOnly(6, 45)));
        Assert.Equal(TripLeg.Afternoon, TransportGeo.LegAt(new TimeOnly(13, 10)));
        int[] seq = [2, 1, 3];
        Assert.Equal([1, 2, 3], TransportGeo.InLegOrder(seq, s => s, TripLeg.Morning));
        Assert.Equal([3, 2, 1], TransportGeo.InLegOrder(seq, s => s, TripLeg.Afternoon));
    }

    [Fact]
    public void Distance_along_adds_the_legs_between_stops()
    {
        List<(double?, double?)> stops = [(23.800, 90.400), (23.810, 90.400), (23.820, 90.400)];
        var toFirst = TransportGeo.DistanceAlong(23.790, 90.400, stops, 0)!.Value;
        var toThird = TransportGeo.DistanceAlong(23.790, 90.400, stops, 2)!.Value;
        Assert.InRange(toFirst, 1100, 1125);
        Assert.InRange(toThird, 3300, 3375);
        Assert.Null(TransportGeo.DistanceAlong(23.79, 90.4, [(23.8, 90.4), (null, null)], 1));
        Assert.Null(TransportGeo.DistanceAlong(23.79, 90.4, stops, 5));
    }

    [Theory]
    [InlineData("SMS-ID:3f2a:ADM-2026-0042", ScanMethod.Qr, "ADM-2026-0042")]
    [InlineData("  0012345678 ", ScanMethod.Rfid, "0012345678")]
    [InlineData("sms-id:x:A1", ScanMethod.Qr, "A1")]
    public void Scanner_input_is_read_as_qr_or_card(string code, ScanMethod method, string value)
    {
        var parsed = TransportGeo.ParseScan(code);
        Assert.Equal(method, parsed.Method);
        Assert.Equal(value, parsed.Value);
    }
}
