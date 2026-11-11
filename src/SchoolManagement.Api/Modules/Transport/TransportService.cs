using SchoolManagement.Api.Modules.Academics;
using SchoolManagement.Api.Modules.Learning;
using SchoolManagement.Domain.Transport;
using SchoolManagement.Infrastructure.Settings;

namespace SchoolManagement.Api.Modules.Transport;

public record DocumentStatus(string Name, DateOnly? Expiry, int? DaysLeft, string State);

public record VehicleRequest(Guid CampusId, string RegistrationNo, string Name, VehicleType Type, int Capacity, string? Model, DateOnly? FitnessExpiry,
    DateOnly? InsuranceExpiry, DateOnly? TaxTokenExpiry, DateOnly? RoutePermitExpiry, string? DriverName, string? DriverPhone, string? DriverLicenseNo,
    DateOnly? DriverLicenseExpiry, string? HelperName, string? HelperPhone, string? GpsDeviceId, bool IsActive, string? Notes);

public record VehicleView(Guid Id, Guid CampusId, string RegistrationNo, string Name, VehicleType Type, int Capacity, string? Model, DateOnly? FitnessExpiry,
    DateOnly? InsuranceExpiry, DateOnly? TaxTokenExpiry, DateOnly? RoutePermitExpiry, string? DriverName, string? DriverPhone, string? DriverLicenseNo,
    DateOnly? DriverLicenseExpiry, string? HelperName, string? HelperPhone, string? GpsDeviceId, bool IsActive, string? Notes, IReadOnlyList<string> Routes,
    int Students, IReadOnlyList<DocumentStatus> Documents);

public record StopRequest(Guid? Id, string Name, string? Landmark, TimeOnly PickupTime, TimeOnly DropTime, decimal? MonthlyFee, double? Latitude, double? Longitude);

public record RouteRequest(Guid CampusId, string Code, string Name, Guid? VehicleId, decimal MonthlyFee, bool IsActive, string? Notes, List<StopRequest> Stops);

public record StopView(Guid Id, int Sequence, string Name, string? Landmark, TimeOnly PickupTime, TimeOnly DropTime, decimal? MonthlyFee, decimal EffectiveFee,
    double? Latitude, double? Longitude, int Students);

public record RouteView(Guid Id, Guid CampusId, string Code, string Name, Guid? VehicleId, string? VehicleName, int? Capacity, decimal MonthlyFee, bool IsActive,
    string? Notes, int Students, IReadOnlyList<StopView> Stops);

public record FuelRequest(DateOnly Date, decimal Litres, decimal Cost, int? Odometer, string? Station, string? Note);

public record FuelView(Guid Id, DateOnly Date, decimal Litres, decimal Cost, int? Odometer, string? Station, string? Note, decimal? KmPerLitre);

public record MaintenanceRequest(DateOnly Date, MaintenanceType Type, string Description, decimal Cost, int? Odometer, int DowntimeDays, DateOnly? NextDueDate,
    int? NextDueOdometer, string? Garage);

public record MaintenanceView(Guid Id, DateOnly Date, MaintenanceType Type, string Description, decimal Cost, int? Odometer, int DowntimeDays, DateOnly? NextDueDate,
    int? NextDueOdometer, string? Garage);

public record VehicleSummary(Guid VehicleId, int Year, decimal FuelLitres, decimal FuelCost, int? KmDriven, decimal? KmPerLitre, decimal MaintenanceCost,
    int DowntimeDays, DateOnly? NextServiceDate, int? NextServiceOdometer, IReadOnlyList<FuelView> Fuel, IReadOnlyList<MaintenanceView> Maintenance);

/// <summary>TRN-01 vehicles (papers, crew, tracker), routes with stops and fees; TRN-06 fuel and maintenance logs.</summary>
public sealed class TransportService(AppDbContext db, AcademicLookups lookups, ISettingsService settings, ICurrentUser currentUser)
{
    // ------------------------------------------------------------------ vehicles

    public async Task<List<VehicleView>> VehiclesAsync(CancellationToken ct)
    {
        var rows = await db.Vehicles.AsNoTracking().OrderBy(v => v.Name).ToListAsync(ct);
        return await VehicleViewsAsync(rows, ct);
    }

    public async Task<VehicleView> SaveVehicleAsync(Guid? id, VehicleRequest r, CancellationToken ct)
    {
        currentUser.EnsurePermission(Permissions.Transport.Manage, r.CampusId);
        var reg = r.RegistrationNo.Trim().ToUpperInvariant();
        if (await db.Vehicles.IgnoreQueryFilters().AnyAsync(v => !v.IsDeleted && v.RegistrationNo == reg && v.Id != id, ct))
            throw new DomainException($"A vehicle with registration {reg} already exists.", "duplicate_vehicle", isConflict: true);
        var device = LearningText.Clean(r.GpsDeviceId);
        if (device is not null && await db.Vehicles.IgnoreQueryFilters().AnyAsync(v => !v.IsDeleted && v.GpsDeviceId == device && v.Id != id, ct))
            throw new DomainException("That GPS tracker is already fitted to another vehicle.", "duplicate_tracker", isConflict: true);

        Vehicle v;
        if (id is { } existing)
        {
            v = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == existing, ct) ?? throw new NotFoundException("Vehicle", existing);
            currentUser.EnsurePermission(Permissions.Transport.Manage, v.CampusId);
        }
        else
        {
            v = new Vehicle { RegistrationNo = reg, Name = r.Name.Trim() };
            db.Vehicles.Add(v);
        }
        v.CampusId = r.CampusId;
        v.RegistrationNo = reg;
        v.Name = r.Name.Trim();
        v.Type = r.Type;
        v.Capacity = r.Capacity;
        v.Model = LearningText.Clean(r.Model);
        v.FitnessExpiry = r.FitnessExpiry;
        v.InsuranceExpiry = r.InsuranceExpiry;
        v.TaxTokenExpiry = r.TaxTokenExpiry;
        v.RoutePermitExpiry = r.RoutePermitExpiry;
        v.DriverName = LearningText.Clean(r.DriverName);
        v.DriverPhone = LearningText.Clean(r.DriverPhone);
        v.DriverLicenseNo = LearningText.Clean(r.DriverLicenseNo);
        v.DriverLicenseExpiry = r.DriverLicenseExpiry;
        v.HelperName = LearningText.Clean(r.HelperName);
        v.HelperPhone = LearningText.Clean(r.HelperPhone);
        v.GpsDeviceId = device;
        v.IsActive = r.IsActive;
        v.Notes = LearningText.Clean(r.Notes);
        await db.SaveChangesAsync(ct);
        return (await VehicleViewsAsync([v], ct))[0];
    }

    public async Task DeleteVehicleAsync(Guid id, CancellationToken ct)
    {
        var v = await db.Vehicles.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Vehicle", id);
        currentUser.EnsurePermission(Permissions.Transport.Manage, v.CampusId);
        if (await db.TransportRoutes.AnyAsync(r => r.VehicleId == id, ct))
            throw new DomainException("The vehicle still runs a route; give the route another vehicle first.", "vehicle_in_use", isConflict: true);
        db.Vehicles.Remove(v);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Paper and driving-licence status: expired, due within the alert window, or fine.</summary>
    public static IReadOnlyList<DocumentStatus> Documents(Vehicle v, DateOnly today, int alertDays)
    {
        DocumentStatus D(string name, DateOnly? expiry)
        {
            if (expiry is not { } e) return new DocumentStatus(name, null, null, "missing");
            var left = e.DayNumber - today.DayNumber;
            return new DocumentStatus(name, e, left, left < 0 ? "expired" : left <= alertDays ? "due" : "ok");
        }
        return [D("Fitness", v.FitnessExpiry), D("Insurance", v.InsuranceExpiry), D("Tax token", v.TaxTokenExpiry), D("Route permit", v.RoutePermitExpiry),
                D("Driving licence", v.DriverLicenseExpiry)];
    }

    private async Task<List<VehicleView>> VehicleViewsAsync(IReadOnlyList<Vehicle> rows, CancellationToken ct)
    {
        var today = lookups.TodayDhaka;
        var ids = rows.Select(v => v.Id).ToList();
        var routes = await db.TransportRoutes.AsNoTracking().Where(r => r.VehicleId != null && ids.Contains(r.VehicleId.Value))
            .Select(r => new { r.Id, r.VehicleId, r.Name }).ToListAsync(ct);
        var routeIds = routes.Select(r => r.Id).ToList();
        var counts = await db.TransportAssignments.AsNoTracking()
            .Where(a => routeIds.Contains(a.RouteId) && a.FromDate <= today && (a.ToDate == null || a.ToDate >= today))
            .GroupBy(a => a.RouteId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var result = new List<VehicleView>();
        foreach (var v in rows)
        {
            var mine = routes.Where(r => r.VehicleId == v.Id).ToList();
            var alertDays = await settings.GetIntAsync(SettingKeys.TransportExpiryAlertDays, 30, v.CampusId, ct);
            result.Add(new VehicleView(v.Id, v.CampusId, v.RegistrationNo, v.Name, v.Type, v.Capacity, v.Model, v.FitnessExpiry, v.InsuranceExpiry, v.TaxTokenExpiry,
                v.RoutePermitExpiry, v.DriverName, v.DriverPhone, v.DriverLicenseNo, v.DriverLicenseExpiry, v.HelperName, v.HelperPhone, v.GpsDeviceId, v.IsActive, v.Notes,
                mine.Select(r => r.Name).ToList(), mine.Sum(r => counts.GetValueOrDefault(r.Id)), Documents(v, today, alertDays)));
        }
        return result;
    }

    // ------------------------------------------------------------------ routes & stops

    public async Task<List<RouteView>> RoutesAsync(CancellationToken ct)
    {
        var rows = await db.TransportRoutes.AsNoTracking().Include(r => r.Stops).OrderBy(r => r.Code).ToListAsync(ct);
        return await RouteViewsAsync(rows, ct);
    }

    public async Task<RouteView> SaveRouteAsync(Guid? id, RouteRequest r, CancellationToken ct)
    {
        currentUser.EnsurePermission(Permissions.Transport.Manage, r.CampusId);
        var code = r.Code.Trim().ToUpperInvariant();
        if (await db.TransportRoutes.AnyAsync(x => x.CampusId == r.CampusId && x.Code == code && x.Id != id, ct))
            throw new DomainException($"Route code {code} is already used on this campus.", "duplicate_route", isConflict: true);
        if (r.VehicleId is { } vid && !await db.Vehicles.AnyAsync(v => v.Id == vid && v.CampusId == r.CampusId, ct))
            throw new DomainException("Choose a vehicle of the same campus.", "bad_vehicle");
        if (r.Stops.Count == 0) throw new DomainException("A route needs at least one stop.", "no_stops");
        if (r.Stops.Any(s => s.Latitude is null != s.Longitude is null)) throw new DomainException("Give both latitude and longitude for a stop, or neither.", "bad_position");

        TransportRoute route;
        if (id is { } existing)
        {
            route = await db.TransportRoutes.Include(x => x.Stops).FirstOrDefaultAsync(x => x.Id == existing, ct) ?? throw new NotFoundException("Route", existing);
            currentUser.EnsurePermission(Permissions.Transport.Manage, route.CampusId);
        }
        else
        {
            route = new TransportRoute { Code = code, Name = r.Name.Trim() };
            db.TransportRoutes.Add(route);
        }
        route.CampusId = r.CampusId;
        route.Code = code;
        route.Name = r.Name.Trim();
        route.VehicleId = r.VehicleId;
        route.MonthlyFee = r.MonthlyFee;
        route.IsActive = r.IsActive;
        route.Notes = LearningText.Clean(r.Notes);

        var keep = r.Stops.Where(s => s.Id is not null).Select(s => s.Id!.Value).ToHashSet();
        foreach (var gone in route.Stops.Where(s => !keep.Contains(s.Id)).ToList())
        {
            if (await db.TransportAssignments.AnyAsync(a => a.StopId == gone.Id, ct))
                throw new DomainException($"Students use the stop '{gone.Name}'; move them to another stop before removing it.", "stop_in_use", isConflict: true);
            db.RouteStops.Remove(gone);
        }
        var seq = 1;
        foreach (var s in r.Stops)
        {
            var stop = s.Id is { } sid ? route.Stops.FirstOrDefault(x => x.Id == sid) ?? throw new DomainException("A stop does not belong to this route.", "bad_stop") : null;
            if (stop is null)
            {
                stop = new RouteStop { RouteId = route.Id, Name = s.Name.Trim() };
                db.RouteStops.Add(stop);
            }
            stop.Sequence = seq++;
            stop.Name = s.Name.Trim();
            stop.Landmark = LearningText.Clean(s.Landmark);
            stop.PickupTime = s.PickupTime;
            stop.DropTime = s.DropTime;
            stop.MonthlyFee = s.MonthlyFee;
            stop.Latitude = s.Latitude;
            stop.Longitude = s.Longitude;
        }
        await db.SaveChangesAsync(ct);
        var saved = await db.TransportRoutes.AsNoTracking().Include(x => x.Stops).FirstAsync(x => x.Id == route.Id, ct);
        return (await RouteViewsAsync([saved], ct))[0];
    }

    public async Task DeleteRouteAsync(Guid id, CancellationToken ct)
    {
        var route = await db.TransportRoutes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Route", id);
        currentUser.EnsurePermission(Permissions.Transport.Manage, route.CampusId);
        if (await db.TransportAssignments.AnyAsync(a => a.RouteId == id, ct))
            throw new DomainException("Students have used this route; mark it inactive instead of deleting it.", "route_in_use", isConflict: true);
        db.TransportRoutes.Remove(route);
        await db.SaveChangesAsync(ct);
    }

    public async Task<List<RouteView>> RouteViewsAsync(IReadOnlyList<TransportRoute> rows, CancellationToken ct)
    {
        var today = lookups.TodayDhaka;
        var vehicleIds = rows.Select(r => r.VehicleId).OfType<Guid>().ToList();
        var vehicles = await db.Vehicles.IgnoreQueryFilters().AsNoTracking().Where(v => vehicleIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);
        var routeIds = rows.Select(r => r.Id).ToList();
        var active = await db.TransportAssignments.AsNoTracking()
            .Where(a => routeIds.Contains(a.RouteId) && a.FromDate <= today && (a.ToDate == null || a.ToDate >= today))
            .Select(a => new { a.RouteId, a.StopId }).ToListAsync(ct);
        return rows.Select(r =>
        {
            var v = r.VehicleId is { } vid ? vehicles.GetValueOrDefault(vid) : null;
            return new RouteView(r.Id, r.CampusId, r.Code, r.Name, r.VehicleId, v is null ? null : $"{v.Name} ({v.RegistrationNo})", v?.Capacity, r.MonthlyFee, r.IsActive,
                r.Notes, active.Count(a => a.RouteId == r.Id),
                r.Stops.OrderBy(s => s.Sequence).Select(s => new StopView(s.Id, s.Sequence, s.Name, s.Landmark, s.PickupTime, s.DropTime, s.MonthlyFee,
                    s.MonthlyFee ?? r.MonthlyFee, s.Latitude, s.Longitude, active.Count(a => a.StopId == s.Id))).ToList());
        }).ToList();
    }

    // ------------------------------------------------------------------ fuel & maintenance (TRN-06)

    public async Task<FuelView> AddFuelAsync(Guid vehicleId, FuelRequest r, CancellationToken ct)
    {
        var v = await ManagedVehicleAsync(vehicleId, ct);
        var row = new FuelLog { CampusId = v.CampusId, VehicleId = v.Id, Date = r.Date, Litres = r.Litres, Cost = r.Cost, Odometer = r.Odometer,
            Station = LearningText.Clean(r.Station), Note = LearningText.Clean(r.Note) };
        db.FuelLogs.Add(row);
        await db.SaveChangesAsync(ct);
        return new FuelView(row.Id, row.Date, row.Litres, row.Cost, row.Odometer, row.Station, row.Note, null);
    }

    public async Task<MaintenanceView> AddMaintenanceAsync(Guid vehicleId, MaintenanceRequest r, CancellationToken ct)
    {
        var v = await ManagedVehicleAsync(vehicleId, ct);
        var row = new MaintenanceLog { CampusId = v.CampusId, VehicleId = v.Id, Date = r.Date, Type = r.Type, Description = r.Description.Trim(), Cost = r.Cost,
            Odometer = r.Odometer, DowntimeDays = r.DowntimeDays, NextDueDate = r.NextDueDate, NextDueOdometer = r.NextDueOdometer, Garage = LearningText.Clean(r.Garage) };
        db.MaintenanceLogs.Add(row);
        await db.SaveChangesAsync(ct);
        return Map(row);
    }

    public async Task DeleteLogAsync(Guid id, CancellationToken ct)
    {
        if (await db.FuelLogs.FirstOrDefaultAsync(x => x.Id == id, ct) is { } fuel)
        {
            currentUser.EnsurePermission(Permissions.Transport.Manage, fuel.CampusId);
            db.FuelLogs.Remove(fuel);
        }
        else if (await db.MaintenanceLogs.FirstOrDefaultAsync(x => x.Id == id, ct) is { } m)
        {
            currentUser.EnsurePermission(Permissions.Transport.Manage, m.CampusId);
            db.MaintenanceLogs.Remove(m);
        }
        else throw new NotFoundException("Log entry", id);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>A vehicle's year: fuel used and km per litre (from odometer readings), maintenance cost, days off the road, next service.</summary>
    public async Task<VehicleSummary> SummaryAsync(Guid vehicleId, int year, CancellationToken ct)
    {
        var v = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == vehicleId, ct) ?? throw new NotFoundException("Vehicle", vehicleId);
        var from = new DateOnly(year, 1, 1);
        var to = new DateOnly(year, 12, 31);
        var fuel = await db.FuelLogs.AsNoTracking().Where(f => f.VehicleId == vehicleId && f.Date >= from && f.Date <= to).OrderBy(f => f.Date).ThenBy(f => f.Odometer).ToListAsync(ct);
        var maintenance = await db.MaintenanceLogs.AsNoTracking().Where(m => m.VehicleId == vehicleId && m.Date >= from && m.Date <= to).OrderByDescending(m => m.Date).ToListAsync(ct);

        // km per litre between consecutive fills: distance since the previous reading / litres put in now.
        var fuelViews = new List<FuelView>();
        FuelLog? previous = null;
        foreach (var f in fuel)
        {
            decimal? kmpl = previous?.Odometer is { } a && f.Odometer is { } b && b > a && f.Litres > 0 ? Math.Round((b - a) / f.Litres, 2) : null;
            fuelViews.Add(new FuelView(f.Id, f.Date, f.Litres, f.Cost, f.Odometer, f.Station, f.Note, kmpl));
            if (f.Odometer is not null) previous = f;
        }
        var readings = fuel.Select(f => f.Odometer).Concat(maintenance.Select(m => m.Odometer)).OfType<int>().ToList();
        int? km = readings.Count >= 2 ? readings.Max() - readings.Min() : null;
        var litresAfterFirst = fuel.Where(f => f.Odometer is not null).Skip(1).Sum(f => f.Litres);
        var next = await db.MaintenanceLogs.AsNoTracking().Where(m => m.VehicleId == vehicleId && (m.NextDueDate != null || m.NextDueOdometer != null))
            .OrderByDescending(m => m.Date).FirstOrDefaultAsync(ct);
        return new VehicleSummary(v.Id, year, fuel.Sum(f => f.Litres), fuel.Sum(f => f.Cost), km, km is { } k && litresAfterFirst > 0 ? Math.Round(k / litresAfterFirst, 2) : null,
            maintenance.Sum(m => m.Cost), maintenance.Sum(m => m.DowntimeDays), next?.NextDueDate, next?.NextDueOdometer,
            fuelViews.OrderByDescending(f => f.Date).ToList(), maintenance.Select(Map).ToList());
    }

    private static MaintenanceView Map(MaintenanceLog m) =>
        new(m.Id, m.Date, m.Type, m.Description, m.Cost, m.Odometer, m.DowntimeDays, m.NextDueDate, m.NextDueOdometer, m.Garage);

    private async Task<Vehicle> ManagedVehicleAsync(Guid id, CancellationToken ct)
    {
        var v = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Vehicle", id);
        currentUser.EnsurePermission(Permissions.Transport.Manage, v.CampusId);
        return v;
    }
}
