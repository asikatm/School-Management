using SchoolManagement.Api.Modules.Academics;
using SchoolManagement.Api.Modules.Attendance;
using SchoolManagement.Domain.Attendance;
using SchoolManagement.Domain.Notifications;
using SchoolManagement.Domain.Transport;
using SchoolManagement.Infrastructure.Localization;
using SchoolManagement.Infrastructure.Settings;

namespace SchoolManagement.Api.Modules.Transport;

public record ScanRequest(Guid VehicleId, string Code, ScanType Type, double? Latitude, double? Longitude);

public record ScanResult(ScanView Scan, string Message, bool Duplicate);

public record ScanException(Guid StudentId, string StudentName, string AdmissionNo, string? Stop, string Problem, bool AbsentToday);

public record ScanDay(DateOnly Date, TripLeg Leg, Guid? VehicleId, IReadOnlyList<ScanView> Scans, IReadOnlyList<ScanException> Exceptions, int Expected, int Boarded);

/// <summary>
/// TRN-05: RFID / ID-card QR scans when a child boards or leaves the bus, an instant note to the guardians, and the
/// exceptions for a run: not boarded, still on board, on the wrong bus.
/// </summary>
public sealed class ScanService(
    AppDbContext db,
    TrackingService tracking,
    GuardianNotifier guardians,
    ISettingsService settings,
    ICurrentUser currentUser,
    TimeProvider clock)
{
    public async Task<ScanResult> ScanAsync(ScanRequest r, CancellationToken ct)
    {
        var vehicle = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == r.VehicleId, ct) ?? throw new NotFoundException("Vehicle", r.VehicleId);
        currentUser.EnsurePermission(Permissions.Transport.Operate, vehicle.CampusId);
        var (method, value) = TransportGeo.ParseScan(r.Code);
        if (value.Length == 0) throw new DomainException("Nothing was scanned.", "empty_scan");
        var student = await db.Students.AsNoTracking()
            .Where(s => (method == ScanMethod.Qr && s.AdmissionNo == value) || (method == ScanMethod.Rfid && (s.RfidNo == value || s.AdmissionNo == value)))
            .FirstOrDefaultAsync(ct) ?? throw new DomainException($"No student has the card '{value}'.", "unknown_card");
        if (method == ScanMethod.Rfid && student.RfidNo != value) method = ScanMethod.Manual;

        var now = clock.GetUtcNow().UtcDateTime;
        var local = BanglaFormat.ToDhaka(now);
        var today = DateOnly.FromDateTime(local);
        var leg = TransportGeo.LegAt(TimeOnly.FromDateTime(local));
        var name = student.FullName;

        // A card held twice against the reader counts once.
        var recent = await db.BoardingScans.AsNoTracking().Where(s => s.StudentId == student.Id && s.Type == r.Type && s.AtUtc >= now.AddMinutes(-2))
            .OrderByDescending(s => s.AtUtc).FirstOrDefaultAsync(ct);
        if (recent is not null)
            return new ScanResult((await tracking.ScansForAsync(db.BoardingScans.Where(s => s.Id == recent.Id), ct))[0], $"{name} was already scanned.", true);

        var assignment = await db.TransportAssignments.AsNoTracking()
            .Where(a => a.StudentId == student.Id && a.FromDate <= today && (a.ToDate == null || a.ToDate >= today)).FirstOrDefaultAsync(ct);
        var routeVehicle = assignment is null ? null
            : await db.TransportRoutes.AsNoTracking().Where(x => x.Id == assignment.RouteId).Select(x => x.VehicleId).FirstOrDefaultAsync(ct);
        var scan = new BoardingScan
        {
            CampusId = vehicle.CampusId, StudentId = student.Id, VehicleId = vehicle.Id, RouteId = assignment?.RouteId, Type = r.Type, Leg = leg, Date = today, AtUtc = now,
            Method = method, Latitude = r.Latitude, Longitude = r.Longitude, WrongVehicle = routeVehicle != vehicle.Id, ScannedByUserId = currentUser.UserId
        };
        db.BoardingScans.Add(scan);

        var boarded = r.Type == ScanType.Board;
        await guardians.NotifyAsync(student.Id, student.CampusId, TemplateCodes.BusScan, new Dictionary<string, string?>
        {
            ["ChildName"] = name, ["Vehicle"] = vehicle.Name, ["Time"] = local.ToString("hh:mm tt"),
            ["Action"] = boarded ? "got on" : "got off", ["ActionBn"] = boarded ? "বাসে উঠেছে" : "বাস থেকে নেমেছে"
        }, nameof(BoardingScan), scan.Id.ToString(), ct, MessagePriority.Normal,
            sms: await settings.GetBoolAsync(SettingKeys.TransportScanSms, false, vehicle.CampusId, ct));
        await db.SaveChangesAsync(ct);

        var view = (await tracking.ScansForAsync(db.BoardingScans.Where(s => s.Id == scan.Id), ct))[0];
        var message = $"{name} {(boarded ? "boarded" : "left")} {vehicle.Name}" + (scan.WrongVehicle ? " — NOT this student's bus!" : ".");
        return new ScanResult(view, message, false);
    }

    /// <summary>The run's scans and exceptions for a vehicle (or every vehicle): who should be on it and what went wrong.</summary>
    public async Task<ScanDay> DayAsync(DateOnly date, TripLeg leg, Guid? vehicleId, CancellationToken ct)
    {
        var q = db.BoardingScans.AsNoTracking().Where(s => s.Date == date && s.Leg == leg);
        if (vehicleId is not null) q = q.Where(s => s.VehicleId == vehicleId);
        var scans = await tracking.ScansForAsync(q, ct);

        var routes = db.TransportRoutes.AsNoTracking().Where(r => r.VehicleId != null);
        if (vehicleId is not null) routes = routes.Where(r => r.VehicleId == vehicleId);
        var routeIds = await routes.Select(r => r.Id).ToListAsync(ct);
        var expected = await db.TransportAssignments.AsNoTracking()
            .Where(a => routeIds.Contains(a.RouteId) && a.FromDate <= date && (a.ToDate == null || a.ToDate >= date))
            .Select(a => new { a.StudentId, a.StopId }).ToListAsync(ct);
        var ids = expected.Select(e => e.StudentId).ToList();
        var students = await db.Students.AsNoTracking().Where(s => ids.Contains(s.Id))
            .Select(s => new { s.Id, s.AdmissionNo, Name = s.FirstName + (s.LastName == null ? "" : " " + s.LastName) }).ToDictionaryAsync(s => s.Id, ct);
        var stops = await db.RouteStops.AsNoTracking().Where(s => routeIds.Contains(s.RouteId)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var away = (await db.StudentAttendances.AsNoTracking()
            .Where(a => ids.Contains(a.StudentId) && a.Date == date && (a.Mark == AttendanceMark.Absent || a.Mark == AttendanceMark.Leave))
            .Select(a => a.StudentId).ToListAsync(ct)).ToHashSet();

        var exceptions = new List<ScanException>();
        foreach (var e in expected)
        {
            var s = students.GetValueOrDefault(e.StudentId);
            if (s is null) continue;
            var mine = scans.Where(x => x.StudentId == e.StudentId).OrderBy(x => x.AtUtc).ToList();
            if (mine.All(x => x.Type != ScanType.Board))
                exceptions.Add(new ScanException(e.StudentId, s.Name, s.AdmissionNo, stops.GetValueOrDefault(e.StopId), "Not boarded", away.Contains(e.StudentId)));
            else if (mine.Last() is { Type: ScanType.Board, WrongVehicle: false }) // a wrong-bus boarding is reported below
                exceptions.Add(new ScanException(e.StudentId, s.Name, s.AdmissionNo, stops.GetValueOrDefault(e.StopId), "Boarded, not scanned off", false));
        }
        foreach (var w in scans.Where(x => x.WrongVehicle).DistinctBy(x => x.StudentId))
            exceptions.Add(new ScanException(w.StudentId, w.StudentName, w.AdmissionNo, null, $"On the wrong vehicle ({w.Vehicle})", false));

        return new ScanDay(date, leg, vehicleId, scans, exceptions.OrderBy(x => x.Problem).ThenBy(x => x.StudentName).ToList(), expected.Count,
            expected.Count(e => scans.Any(x => x.StudentId == e.StudentId && x.Type == ScanType.Board)));
    }
}
