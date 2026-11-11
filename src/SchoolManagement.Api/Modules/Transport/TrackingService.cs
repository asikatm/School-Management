using SchoolManagement.Api.Modules.Academics;
using SchoolManagement.Api.Modules.Attendance;
using SchoolManagement.Api.Modules.Learning;
using SchoolManagement.Domain.Notifications;
using SchoolManagement.Domain.Transport;
using SchoolManagement.Infrastructure.Localization;
using SchoolManagement.Infrastructure.Notifications;
using SchoolManagement.Infrastructure.Settings;

namespace SchoolManagement.Api.Modules.Transport;

public record PingRequest(double Latitude, double Longitude, double? SpeedKmh, double? Heading, double? AccuracyMetres);

public record TrackerPing(string DeviceId, double Latitude, double Longitude, double? SpeedKmh, double? Heading, DateTime? AtUtc);

public record LiveStop(Guid StopId, int Sequence, string Name, double? Latitude, double? Longitude, TimeOnly PickupTime, TimeOnly DropTime, bool Passed);

public record AlertView(TransportAlertType Type, DateTime AtUtc, string Message);

public record LiveVehicle(Guid VehicleId, string Name, string RegistrationNo, Guid CampusId, Guid? RouteId, string? RouteName, string? DriverName, string? DriverPhone,
    string? HelperName, string? HelperPhone, double? Latitude, double? Longitude, double? SpeedKmh, double? Heading, DateTime? LastPingUtc, bool Online,
    PingSource? Source, TripLeg Leg, string? NextStop, int? EtaMinutes, IReadOnlyList<LiveStop> Stops, IReadOnlyList<double[]> Trail, int OnBoard,
    IReadOnlyList<AlertView> Alerts);

public record LiveBoard(DateTime AtUtc, IReadOnlyList<LiveVehicle> Vehicles);

public record CrewVehicle(Guid Id, string Name, string RegistrationNo, Guid CampusId, string? RouteName);

public record PingResult(DateTime AtUtc, string? NextStop, int? EtaMinutes, IReadOnlyList<string> Alerts);

public record ScanView(Guid Id, Guid StudentId, string StudentName, string AdmissionNo, ScanType Type, TripLeg Leg, DateTime AtUtc, string Vehicle, ScanMethod Method,
    bool WrongVehicle);

public record StudentTransport(Guid StudentId, AssignmentView? Assignment, string? VehicleName, string? RegistrationNo, string? DriverName, string? DriverPhone,
    string? HelperName, string? HelperPhone, LiveVehicle? Live, int? EtaToMyStopMinutes, IReadOnlyList<ScanView> TodayScans);

/// <summary>
/// TRN-04: positions from GPS trackers or a crew phone in driver mode; the live board (where each bus is, its next stop
/// and ETA, today's trail); alerts for nearing a stop (guardians of the next stop are told), speeding and leaving the route.
/// </summary>
public sealed class TrackingService(
    AppDbContext db,
    AcademicLookups lookups,
    ISettingsService settings,
    INotificationService notifications,
    GuardianNotifier guardians,
    PortalAccess portal,
    TransportAssignmentService assignments,
    ICurrentUser currentUser,
    TimeProvider clock)
{
    /// <summary>A bus is "live" while it has reported within this long.</summary>
    public static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(3);

    // ------------------------------------------------------------------ positions in

    /// <summary>Driver mode: the crew's phone sends the bus's position.</summary>
    public async Task<PingResult> PhonePingAsync(Guid vehicleId, PingRequest r, CancellationToken ct)
    {
        var v = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == vehicleId, ct) ?? throw new NotFoundException("Vehicle", vehicleId);
        currentUser.EnsurePermission(Permissions.Transport.Operate, v.CampusId);
        return await RecordAsync(v, r.Latitude, r.Longitude, r.SpeedKmh, r.Heading, r.AccuracyMetres, clock.GetUtcNow().UtcDateTime, PingSource.DriverPhone, ct);
    }

    /// <summary>A GPS tracker (authenticated by the shared device key) reports by its device id.</summary>
    public async Task<PingResult> TrackerPingAsync(string? deviceKey, TrackerPing r, CancellationToken ct)
    {
        using var _ = db.ElevateToSystem();
        var key = await settings.GetAsync(SettingKeys.TransportGpsKey, null, ct);
        if (string.IsNullOrEmpty(key) || deviceKey is null
            || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(key), System.Text.Encoding.UTF8.GetBytes(deviceKey)))
            throw new ForbiddenException("Unknown device key.");
        var v = await db.Vehicles.FirstOrDefaultAsync(x => x.GpsDeviceId == r.DeviceId && x.IsActive, ct)
                ?? throw new NotFoundException("Vehicle with tracker", r.DeviceId);
        var now = clock.GetUtcNow().UtcDateTime;
        var at = r.AtUtc is { } t && t <= now.AddMinutes(1) && t >= now.AddHours(-1) ? t : now;
        return await RecordAsync(v, r.Latitude, r.Longitude, r.SpeedKmh, r.Heading, null, at, PingSource.Tracker, ct);
    }

    private async Task<PingResult> RecordAsync(Vehicle v, double lat, double lng, double? speed, double? heading, double? accuracy, DateTime at, PingSource source,
        CancellationToken ct)
    {
        if (lat is < -90 or > 90 || lng is < -180 or > 180) throw new DomainException("That is not a position on Earth.", "bad_position");
        var previous = await db.GpsPings.AsNoTracking().Where(p => p.VehicleId == v.Id).OrderByDescending(p => p.AtUtc).FirstOrDefaultAsync(ct);
        // Phones often report no speed; work it out from the previous point.
        if (speed is null && previous is not null && at > previous.AtUtc && at - previous.AtUtc < TimeSpan.FromMinutes(5))
            speed = Math.Round(TransportGeo.Distance(previous.Latitude, previous.Longitude, lat, lng) / (at - previous.AtUtc).TotalHours / 1000, 1);
        db.GpsPings.Add(new GpsPing { VehicleId = v.Id, AtUtc = at, Latitude = lat, Longitude = lng, SpeedKmh = speed, Heading = heading, AccuracyMetres = accuracy, Source = source });

        var alerts = new List<string>();
        var route = await db.TransportRoutes.AsNoTracking().Include(r => r.Stops).Where(r => r.VehicleId == v.Id && r.IsActive).FirstOrDefaultAsync(ct);
        var today = DateOnly.FromDateTime(BanglaFormat.ToDhaka(at));
        var leg = TransportGeo.LegAt(TimeOnly.FromDateTime(BanglaFormat.ToDhaka(at)));

        var limit = await settings.GetIntAsync(SettingKeys.TransportSpeedLimitKmh, 60, v.CampusId, ct);
        if (speed > limit && !await RecentAlertAsync(v.Id, TransportAlertType.Speeding, at.AddMinutes(-10), ct))
            alerts.Add(await RaiseAsync(v, route, null, TransportAlertType.Speeding, today, at, $"{v.Name} at {speed:0} km/h (limit {limit}).", null, ct));

        string? next = null;
        int? eta = null;
        if (route is not null)
        {
            var located = route.Stops.Where(s => s.Latitude is not null).OrderBy(s => s.Sequence).Select(s => (s.Latitude!.Value, s.Longitude!.Value)).ToList();
            var offBy = TransportGeo.DistanceToRoute(lat, lng, located);
            var offLimit = await settings.GetIntAsync(SettingKeys.TransportOffRouteMetres, 700, v.CampusId, ct);
            if (offBy > offLimit && !await RecentAlertAsync(v.Id, TransportAlertType.OffRoute, at.AddMinutes(-15), ct))
                alerts.Add(await RaiseAsync(v, route, null, TransportAlertType.OffRoute, today, at, $"{v.Name} is {offBy / 1000:0.0} km away from route {route.Name}.", null, ct));

            // Reaching a stop marks it passed for this run and tells the guardians at the next stop.
            var radius = await settings.GetIntAsync(SettingKeys.TransportStopRadiusMetres, 300, v.CampusId, ct);
            var passed = await PassedStopsAsync(v.Id, today, leg, ct);
            var ordered = TransportGeo.InLegOrder(route.Stops, s => s.Sequence, leg);
            foreach (var stop in ordered.Where(s => s.Latitude is not null && !passed.Contains(s.Id)))
            {
                if (TransportGeo.Distance(lat, lng, stop.Latitude!.Value, stop.Longitude!.Value) > radius) continue;
                passed.Add(stop.Id);
                alerts.Add(await RaiseAsync(v, route, stop.Id, TransportAlertType.NearStop, today, at, $"{v.Name} reached {stop.Name}.", $"{stop.Id:N}:{leg}", ct));
                var following = ordered.SkipWhile(s => s.Id != stop.Id).Skip(1).FirstOrDefault();
                if (following?.Latitude is not null)
                    await TellStopAsync(v, route, following, TransportGeo.EtaMinutes(TransportGeo.Distance(lat, lng, following.Latitude!.Value, following.Longitude!.Value), speed), today, ct);
            }
            var upcoming = ordered.Where(s => !passed.Contains(s.Id)).ToList();
            if (upcoming.FirstOrDefault() is { } n)
            {
                next = n.Name;
                if (n.Latitude is not null) eta = TransportGeo.EtaMinutes(TransportGeo.Distance(lat, lng, n.Latitude.Value, n.Longitude!.Value), speed);
            }
        }
        using (db.ElevateToSystem()) await db.SaveChangesAsync(ct);
        return new PingResult(at, next, eta, alerts);
    }

    private async Task TellStopAsync(Vehicle v, TransportRoute route, RouteStop stop, int minutes, DateOnly today, CancellationToken ct)
    {
        var riders = await db.TransportAssignments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.StopId == stop.Id && a.FromDate <= today && (a.ToDate == null || a.ToDate >= today)).Select(a => a.StudentId).ToListAsync(ct);
        foreach (var student in riders)
            await guardians.NotifyAsync(student, route.CampusId, TemplateCodes.BusNearStop,
                new Dictionary<string, string?> { ["Vehicle"] = v.Name, ["Stop"] = stop.Name, ["Minutes"] = minutes.ToString() },
                nameof(Vehicle), v.Id.ToString(), ct, sms: false, includeStudent: true);
    }

    private async Task<string> RaiseAsync(Vehicle v, TransportRoute? route, Guid? stopId, TransportAlertType type, DateOnly date, DateTime at, string message, string? key,
        CancellationToken ct)
    {
        db.TransportAlerts.Add(new TransportAlert
        {
            CampusId = v.CampusId, VehicleId = v.Id, RouteId = route?.Id, StopId = stopId, Type = type, Date = date, AtUtc = at, Message = message, Key = key
        });
        if (type is TransportAlertType.Speeding or TransportAlertType.OffRoute)
            foreach (var user in await ManagersAsync(v.CampusId, ct))
                notifications.QueueRaw(NotificationChannel.InApp, user.ToString(), message, "Transport alert", MessagePriority.High, v.CampusId, user);
        return message;
    }

    /// <summary>Users who manage transport on the campus (alerts go to them).</summary>
    public async Task<List<Guid>> ManagersAsync(Guid campusId, CancellationToken ct)
    {
        var roles = await db.RolePermissions.AsNoTracking().Where(p => p.Permission == Permissions.Transport.Manage).Select(p => p.RoleId).ToListAsync(ct);
        return await db.UserRoleAssignments.AsNoTracking()
            .Where(a => roles.Contains(a.RoleId) && (a.CampusId == null || a.CampusId == campusId) && a.User!.IsActive && !a.User.IsDeleted)
            .Select(a => a.UserId).Distinct().ToListAsync(ct);
    }

    private Task<bool> RecentAlertAsync(Guid vehicleId, TransportAlertType type, DateTime since, CancellationToken ct) =>
        db.TransportAlerts.IgnoreQueryFilters().AnyAsync(a => a.VehicleId == vehicleId && a.Type == type && a.AtUtc >= since, ct);

    private async Task<HashSet<Guid>> PassedStopsAsync(Guid vehicleId, DateOnly date, TripLeg leg, CancellationToken ct)
    {
        var suffix = ":" + leg;
        return (await db.TransportAlerts.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.VehicleId == vehicleId && a.Date == date && a.Type == TransportAlertType.NearStop && a.StopId != null && a.Key!.EndsWith(suffix))
            .Select(a => a.StopId!.Value).ToListAsync(ct)).ToHashSet();
    }

    // ------------------------------------------------------------------ live board

    public async Task<LiveBoard> BoardAsync(Guid? campusId, CancellationToken ct)
    {
        var q = db.Vehicles.AsNoTracking().Where(v => v.IsActive);
        if (campusId is not null) q = q.Where(v => v.CampusId == campusId);
        var vehicles = await q.OrderBy(v => v.Name).ToListAsync(ct);
        var result = new List<LiveVehicle>();
        foreach (var v in vehicles) result.Add(await LiveAsync(v, ct));
        return new LiveBoard(clock.GetUtcNow().UtcDateTime, result);
    }

    /// <summary>Driver mode / scanner: the vehicles the crew can pick on campuses where they hold transport.operate.</summary>
    public async Task<List<CrewVehicle>> CrewVehiclesAsync(CancellationToken ct)
    {
        var vehicles = await db.Vehicles.AsNoTracking().Where(v => v.IsActive).OrderBy(v => v.Name).ToListAsync(ct);
        var ids = vehicles.Select(v => v.Id).ToList();
        var routes = await db.TransportRoutes.AsNoTracking().Where(r => r.IsActive && r.VehicleId != null && ids.Contains(r.VehicleId.Value))
            .Select(r => new { r.VehicleId, r.Name }).ToListAsync(ct);
        return vehicles.Where(v => currentUser.HasPermission(Permissions.Transport.Operate, v.CampusId))
            .Select(v => new CrewVehicle(v.Id, v.Name, v.RegistrationNo, v.CampusId, routes.FirstOrDefault(r => r.VehicleId == v.Id)?.Name)).ToList();
    }

    public async Task<LiveVehicle> CrewLiveAsync(Guid vehicleId, CancellationToken ct)
    {
        var v = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == vehicleId, ct) ?? throw new NotFoundException("Vehicle", vehicleId);
        currentUser.EnsurePermission(Permissions.Transport.Operate, v.CampusId);
        return await LiveAsync(v, ct);
    }

    public async Task<LiveVehicle> LiveAsync(Vehicle v, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var local = BanglaFormat.ToDhaka(now);
        var today = DateOnly.FromDateTime(local);
        var leg = TransportGeo.LegAt(TimeOnly.FromDateTime(local));
        var route = await db.TransportRoutes.IgnoreQueryFilters().AsNoTracking().Include(r => r.Stops)
            .Where(r => !r.IsDeleted && r.VehicleId == v.Id && r.IsActive).FirstOrDefaultAsync(ct);
        var dayStart = today.ToDateTime(TimeOnly.MinValue).AddHours(-6); // Dhaka midnight in UTC
        var trail = await db.GpsPings.AsNoTracking().Where(p => p.VehicleId == v.Id && p.AtUtc >= dayStart && p.AtUtc >= now.AddMinutes(-90))
            .OrderByDescending(p => p.AtUtc).Take(240).ToListAsync(ct);
        var last = trail.FirstOrDefault() ?? await db.GpsPings.AsNoTracking().Where(p => p.VehicleId == v.Id).OrderByDescending(p => p.AtUtc).FirstOrDefaultAsync(ct);
        var passed = await PassedStopsAsync(v.Id, today, leg, ct);
        var stops = route is null ? [] : TransportGeo.InLegOrder(route.Stops, s => s.Sequence, leg)
            .Select(s => new LiveStop(s.Id, s.Sequence, s.Name, s.Latitude, s.Longitude, s.PickupTime, s.DropTime, passed.Contains(s.Id))).ToList();
        var online = last is not null && now - last.AtUtc <= OnlineWindow;
        var next = stops.FirstOrDefault(s => !s.Passed);
        int? eta = online && next?.Latitude is not null
            ? TransportGeo.EtaMinutes(TransportGeo.Distance(last!.Latitude, last.Longitude, next.Latitude.Value, next.Longitude!.Value), last.SpeedKmh)
            : null;
        var boards = await db.BoardingScans.IgnoreQueryFilters().AsNoTracking().Where(s => s.VehicleId == v.Id && s.Date == today && s.Leg == leg)
            .Select(s => new { s.StudentId, s.Type, s.AtUtc }).ToListAsync(ct);
        var onBoard = boards.GroupBy(b => b.StudentId).Count(g => g.OrderByDescending(x => x.AtUtc).First().Type == ScanType.Board);
        var alerts = await db.TransportAlerts.IgnoreQueryFilters().AsNoTracking().Where(a => a.VehicleId == v.Id && a.Date == today)
            .OrderByDescending(a => a.AtUtc).Take(10).Select(a => new AlertView(a.Type, a.AtUtc, a.Message)).ToListAsync(ct);
        return new LiveVehicle(v.Id, v.Name, v.RegistrationNo, v.CampusId, route?.Id, route?.Name, v.DriverName, v.DriverPhone, v.HelperName, v.HelperPhone,
            last?.Latitude, last?.Longitude, last?.SpeedKmh, last?.Heading, last?.AtUtc, online, last?.Source, leg, next?.Name, eta, stops,
            trail.OrderBy(p => p.AtUtc).Select(p => new[] { p.Latitude, p.Longitude }).ToList(), onBoard, alerts);
    }

    // ------------------------------------------------------------------ portal

    /// <summary>A family's view: the child's route and stop, the crew, where the bus is now and how far from their stop, today's scans.</summary>
    public async Task<StudentTransport> ForStudentAsync(Guid studentId, CancellationToken ct)
    {
        await portal.EnsureAsync(studentId, ct);
        using var _ = db.ElevateToSystem(); // transport data on the child's campus, read for the family
        var today = lookups.TodayDhaka;
        var assignment = (await assignments.ListAsync(null, studentId, true, ct)).Where(a => a.FromDate <= today).OrderByDescending(a => a.FromDate).FirstOrDefault();
        var scans = await ScansForAsync(db.BoardingScans.AsNoTracking().Where(s => s.StudentId == studentId && s.Date == today), ct);
        if (assignment is null) return new StudentTransport(studentId, null, null, null, null, null, null, null, null, null, scans);
        var route = await db.TransportRoutes.AsNoTracking().Include(r => r.Stops).FirstAsync(r => r.Id == assignment.RouteId, ct);
        var v = route.VehicleId is { } vid ? await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == vid, ct) : null;
        if (v is null) return new StudentTransport(studentId, assignment, null, null, null, null, null, null, null, null, scans);

        var live = await LiveAsync(v, ct);
        int? eta = null;
        if (live.Online && live.Latitude is { } lat)
        {
            var remaining = live.Stops.Where(s => !s.Passed).ToList();
            var index = remaining.FindIndex(s => s.StopId == assignment.StopId);
            if (TransportGeo.DistanceAlong(lat, live.Longitude!.Value, remaining.Select(s => (s.Latitude, s.Longitude)).ToList(), index) is { } metres)
                eta = TransportGeo.EtaMinutes(metres, live.SpeedKmh);
        }
        return new StudentTransport(studentId, assignment, v.Name, v.RegistrationNo, v.DriverName, v.DriverPhone, v.HelperName, v.HelperPhone, live, eta, scans);
    }

    public async Task<List<ScanView>> ScansForAsync(IQueryable<BoardingScan> q, CancellationToken ct)
    {
        var rows = await q.OrderByDescending(s => s.AtUtc).Take(500).ToListAsync(ct);
        var ids = rows.Select(r => r.StudentId).Distinct().ToList();
        var students = await db.Students.IgnoreQueryFilters().AsNoTracking().Where(s => ids.Contains(s.Id))
            .Select(s => new { s.Id, s.AdmissionNo, Name = s.FirstName + (s.LastName == null ? "" : " " + s.LastName) }).ToDictionaryAsync(s => s.Id, ct);
        var vehicleIds = rows.Select(r => r.VehicleId).Distinct().ToList();
        var vehicles = await db.Vehicles.IgnoreQueryFilters().AsNoTracking().Where(v => vehicleIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Name, ct);
        return rows.Select(r => new ScanView(r.Id, r.StudentId, students.GetValueOrDefault(r.StudentId)?.Name ?? "?", students.GetValueOrDefault(r.StudentId)?.AdmissionNo ?? "?",
            r.Type, r.Leg, r.AtUtc, vehicles.GetValueOrDefault(r.VehicleId, "?"), r.Method, r.WrongVehicle)).ToList();
    }
}
