using SchoolManagement.Api.Modules.Academics;
using SchoolManagement.Api.Modules.Attendance;
using SchoolManagement.Api.Modules.Learning;
using SchoolManagement.Api.Modules.Students.Services;
using SchoolManagement.Domain.Students;
using SchoolManagement.Domain.Transport;

namespace SchoolManagement.Api.Modules.Transport;

public record AssignRequest(Guid StudentId, Guid RouteId, Guid StopId, DateOnly FromDate, decimal? MonthlyFee, string? Note);

public record ChangeRequest(Guid RouteId, Guid StopId, DateOnly FromDate, decimal? MonthlyFee, string? Note);

public record EndRequest(DateOnly ToDate, string? Note);

public record AssignmentView(Guid Id, Guid StudentId, string AdmissionNo, string StudentName, string? ClassName, Guid CampusId, Guid RouteId, string RouteName,
    Guid StopId, string StopName, TimeOnly PickupTime, TimeOnly DropTime, DateOnly FromDate, DateOnly? ToDate, decimal MonthlyFee, string? Note, bool Active);

public record ProrationLine(string Route, string Stop, DateOnly From, DateOnly? To, int Days, decimal MonthlyFee, decimal Amount);

public record ChangeResult(AssignmentView Assignment, int Year, int Month, IReadOnlyList<ProrationLine> MonthCharges, decimal MonthTotal);

public record ChargeRow(Guid StudentId, string AdmissionNo, string StudentName, string? ClassName, string Route, string Stop, DateOnly From, DateOnly? To, int Days,
    decimal MonthlyFee, decimal Amount);

public record ChargesReport(int Year, int Month, IReadOnlyList<ChargeRow> Rows, decimal Total);

/// <summary>
/// TRN-02/03: which student rides which route and stop, with seat checks against the vehicle's capacity, mid-year
/// changes that keep the history, and the month's transport charges prorated by days used (billed by FEE once installed).
/// </summary>
public sealed class TransportAssignmentService(AppDbContext db, AcademicLookups lookups, SchoolDays schoolDays, ICurrentUser currentUser)
{
    public async Task<List<AssignmentView>> ListAsync(Guid? routeId, Guid? studentId, bool activeOnly, CancellationToken ct)
    {
        var today = lookups.TodayDhaka;
        var q = db.TransportAssignments.AsNoTracking();
        if (routeId is not null) q = q.Where(a => a.RouteId == routeId);
        if (studentId is not null) q = q.Where(a => a.StudentId == studentId);
        if (activeOnly) q = q.Where(a => a.ToDate == null || a.ToDate >= today);
        return await ViewsAsync(await q.OrderBy(a => a.RouteId).ThenBy(a => a.FromDate).Take(2000).ToListAsync(ct), ct);
    }

    public async Task<AssignmentView> AssignAsync(AssignRequest r, CancellationToken ct)
    {
        var student = await db.Students.AsNoTracking().FirstOrDefaultAsync(s => s.Id == r.StudentId, ct) ?? throw new NotFoundException("Student", r.StudentId);
        currentUser.EnsurePermission(Permissions.Transport.Manage, student.CampusId);
        if (student.Status != StudentStatus.Active) throw new DomainException("Only current students can use school transport.", "student_inactive");
        if (await db.TransportAssignments.AnyAsync(a => a.StudentId == r.StudentId && (a.ToDate == null || a.ToDate >= r.FromDate), ct))
            throw new DomainException("The student already uses school transport; use 'Change' to move them to another route or stop.", "already_assigned", isConflict: true);
        var a = await NewAssignmentAsync(student, r.RouteId, r.StopId, r.FromDate, r.MonthlyFee, r.Note, null, ct);
        await db.SaveChangesAsync(ct);
        return (await ViewsAsync([a], ct))[0];
    }

    /// <summary>Mid-year change: the current row ends the day before, a new one starts; the month's charges show both parts.</summary>
    public async Task<ChangeResult> ChangeAsync(Guid id, ChangeRequest r, CancellationToken ct)
    {
        var current = await db.TransportAssignments.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new NotFoundException("Transport assignment", id);
        currentUser.EnsurePermission(Permissions.Transport.Manage, current.CampusId);
        if (current.ToDate is { } end && end < r.FromDate) throw new DomainException("This service has already ended; assign the student again instead.", "ended", isConflict: true);
        if (r.RouteId == current.RouteId && r.StopId == current.StopId && r.MonthlyFee is null) throw new DomainException("Nothing changes.", "no_change");
        var student = await db.Students.AsNoTracking().FirstAsync(s => s.Id == current.StudentId, ct);

        TransportAssignment next;
        if (r.FromDate <= current.FromDate)
        {
            // Changed before the service began: correct the row instead of keeping a zero-day history line.
            db.TransportAssignments.Remove(current);
            next = await NewAssignmentAsync(student, r.RouteId, r.StopId, current.FromDate, r.MonthlyFee, r.Note ?? current.Note, current.Id, ct);
        }
        else
        {
            current.ToDate = r.FromDate.AddDays(-1);
            next = await NewAssignmentAsync(student, r.RouteId, r.StopId, r.FromDate, r.MonthlyFee, r.Note, current.Id, ct);
        }
        await db.SaveChangesAsync(ct);

        var month = await MonthLinesAsync(current.StudentId, r.FromDate.Year, r.FromDate.Month, ct);
        return new ChangeResult((await ViewsAsync([next], ct))[0], r.FromDate.Year, r.FromDate.Month, month, month.Sum(l => l.Amount));
    }

    public async Task<AssignmentView> EndAsync(Guid id, EndRequest r, CancellationToken ct)
    {
        var a = await db.TransportAssignments.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Transport assignment", id);
        currentUser.EnsurePermission(Permissions.Transport.Manage, a.CampusId);
        if (r.ToDate < a.FromDate) throw new DomainException("The last day cannot be before the service started.", "bad_range");
        a.ToDate = r.ToDate;
        if (LearningText.Clean(r.Note) is { } note) a.Note = note;
        await db.SaveChangesAsync(ct);
        return (await ViewsAsync([a], ct))[0];
    }

    /// <summary>TRN-03: everyone who used transport in the month, with days used and the prorated amount.</summary>
    public async Task<ChargesReport> ChargesAsync(int year, int month, Guid? routeId, CancellationToken ct)
    {
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var q = db.TransportAssignments.AsNoTracking().Where(a => a.FromDate <= last && (a.ToDate == null || a.ToDate >= first));
        if (routeId is not null) q = q.Where(a => a.RouteId == routeId);
        var views = await ViewsAsync(await q.ToListAsync(ct), ct);
        var rows = views.Select(v =>
        {
            var (days, amount) = TransportGeo.Prorate(v.MonthlyFee, v.FromDate, v.ToDate, year, month);
            return new ChargeRow(v.StudentId, v.AdmissionNo, v.StudentName, v.ClassName, v.RouteName, v.StopName, v.FromDate, v.ToDate, days, v.MonthlyFee, amount);
        }).Where(x => x.Days > 0).OrderBy(x => x.Route).ThenBy(x => x.StudentName).ToList();
        return new ChargesReport(year, month, rows, rows.Sum(x => x.Amount));
    }

    // ------------------------------------------------------------------ internals

    private async Task<TransportAssignment> NewAssignmentAsync(Student student, Guid routeId, Guid stopId, DateOnly from, decimal? fee, string? note, Guid? replacing,
        CancellationToken ct)
    {
        var route = await db.TransportRoutes.AsNoTracking().Include(x => x.Stops).FirstOrDefaultAsync(x => x.Id == routeId, ct) ?? throw new NotFoundException("Route", routeId);
        if (!route.IsActive) throw new DomainException("This route is not running.", "route_inactive");
        if (route.CampusId != student.CampusId) throw new DomainException("The route belongs to another campus.", "wrong_campus");
        var stop = route.Stops.FirstOrDefault(s => s.Id == stopId) ?? throw new DomainException("The stop is not on this route.", "bad_stop");

        // Seats: everyone riding the same vehicle (on any of its routes) on the start day.
        if (route.VehicleId is { } vehicleId)
        {
            var vehicle = await db.Vehicles.AsNoTracking().FirstAsync(v => v.Id == vehicleId, ct);
            var vehicleRoutes = await db.TransportRoutes.AsNoTracking().Where(x => x.VehicleId == vehicleId).Select(x => x.Id).ToListAsync(ct);
            var riding = await db.TransportAssignments.CountAsync(a => vehicleRoutes.Contains(a.RouteId) && a.Id != replacing && a.StudentId != student.Id
                                                                       && a.FromDate <= from && (a.ToDate == null || a.ToDate >= from), ct);
            if (riding >= vehicle.Capacity)
                throw new DomainException($"{vehicle.Name} is full ({riding}/{vehicle.Capacity} seats).", "vehicle_full", isConflict: true);
        }

        var yearId = await schoolDays.YearForAsync(from, ct);
        var a = new TransportAssignment
        {
            CampusId = student.CampusId, AcademicYearId = yearId, StudentId = student.Id, RouteId = route.Id, StopId = stop.Id, FromDate = from,
            MonthlyFee = fee ?? stop.MonthlyFee ?? route.MonthlyFee, Note = LearningText.Clean(note)
        };
        db.TransportAssignments.Add(a);
        return a;
    }

    private async Task<List<ProrationLine>> MonthLinesAsync(Guid studentId, int year, int month, CancellationToken ct)
    {
        var views = await ListAsync(null, studentId, false, ct);
        return views.Select(v => (v, p: TransportGeo.Prorate(v.MonthlyFee, v.FromDate, v.ToDate, year, month)))
            .Where(x => x.p.Days > 0).OrderBy(x => x.v.FromDate)
            .Select(x => new ProrationLine(x.v.RouteName, x.v.StopName, x.v.FromDate, x.v.ToDate, x.p.Days, x.v.MonthlyFee, x.p.Amount)).ToList();
    }

    private async Task<List<AssignmentView>> ViewsAsync(IReadOnlyList<TransportAssignment> rows, CancellationToken ct)
    {
        var today = lookups.TodayDhaka;
        var studentIds = rows.Select(r => r.StudentId).Distinct().ToList();
        var students = await db.Students.IgnoreQueryFilters().AsNoTracking().Where(s => studentIds.Contains(s.Id))
            .Select(s => new { s.Id, s.AdmissionNo, Name = s.FirstName + (s.LastName == null ? "" : " " + s.LastName) }).ToDictionaryAsync(s => s.Id, ct);
        var routeIds = rows.Select(r => r.RouteId).Distinct().ToList();
        var routes = await db.TransportRoutes.IgnoreQueryFilters().AsNoTracking().Include(r => r.Stops).Where(r => routeIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
        var result = new List<AssignmentView>();
        foreach (var a in rows)
        {
            var s = students.GetValueOrDefault(a.StudentId);
            var route = routes.GetValueOrDefault(a.RouteId);
            var stop = route?.Stops.FirstOrDefault(x => x.Id == a.StopId);
            var sectionId = await schoolDays.SectionOfAsync(a.StudentId, today, ct);
            var label = sectionId is { } sid ? (await lookups.SectionsAsync([sid], ct)).GetValueOrDefault(sid)?.Label : null;
            result.Add(new AssignmentView(a.Id, a.StudentId, s?.AdmissionNo ?? "?", s?.Name ?? "?", label, a.CampusId, a.RouteId, route?.Name ?? "?", a.StopId,
                stop?.Name ?? "?", stop?.PickupTime ?? default, stop?.DropTime ?? default, a.FromDate, a.ToDate, a.MonthlyFee, a.Note,
                a.FromDate <= today && (a.ToDate is null || a.ToDate >= today)));
        }
        return result;
    }
}

/// <summary>SIS-06: a student still booked on school transport is not cleared until the service is ended.</summary>
public sealed class TransportClearance(AppDbContext db, AcademicLookups lookups) : IClearanceCheck
{
    public string Area => "Transport (TRN)";

    public async Task<ClearanceResult> CheckAsync(Student student, CancellationToken ct)
    {
        var today = lookups.TodayDhaka;
        var open = await db.TransportAssignments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.StudentId == student.Id && (a.ToDate == null || a.ToDate >= today))
            .Join(db.TransportRoutes.IgnoreQueryFilters(), a => a.RouteId, r => r.Id, (a, r) => r.Name).FirstOrDefaultAsync(ct);
        return open is null
            ? new ClearanceResult(Area, true, "No transport service.")
            : new ClearanceResult(Area, false, $"Still on route '{open}'; end the service in Transport → Student transport.");
    }
}
