using SchoolManagement.Api.Modules.Academics;
using SchoolManagement.Domain.Notifications;
using SchoolManagement.Domain.Transport;
using SchoolManagement.Infrastructure.Jobs;
using SchoolManagement.Infrastructure.Notifications;
using SchoolManagement.Infrastructure.Settings;

namespace SchoolManagement.Api.Modules.Transport;

/// <summary>TRN-01/06: vehicles, routes and stops, fuel and maintenance.</summary>
[ApiController]
[Route("api/transport")]
[Tags("Transport")]
public sealed class TransportController(TransportService transport) : ControllerBase
{
    [HttpGet("vehicles")]
    [HasPermission(Permissions.Transport.View)]
    public Task<List<VehicleView>> Vehicles(CancellationToken ct) => transport.VehiclesAsync(ct);

    [HttpPost("vehicles")]
    [HasPermission(Permissions.Transport.Manage)]
    public Task<VehicleView> CreateVehicle(VehicleRequest request, CancellationToken ct) => transport.SaveVehicleAsync(null, request, ct);

    [HttpPut("vehicles/{id:guid}")]
    [HasPermission(Permissions.Transport.Manage)]
    public Task<VehicleView> UpdateVehicle(Guid id, VehicleRequest request, CancellationToken ct) => transport.SaveVehicleAsync(id, request, ct);

    [HttpDelete("vehicles/{id:guid}")]
    [HasPermission(Permissions.Transport.Manage)]
    public async Task<IActionResult> DeleteVehicle(Guid id, CancellationToken ct)
    {
        await transport.DeleteVehicleAsync(id, ct);
        return NoContent();
    }

    [HttpGet("vehicles/{id:guid}/summary")]
    [HasPermission(Permissions.Transport.View)]
    public Task<VehicleSummary> Summary(Guid id, [FromQuery] int? year, CancellationToken ct) => transport.SummaryAsync(id, year ?? DateTime.UtcNow.Year, ct);

    [HttpPost("vehicles/{id:guid}/fuel")]
    [HasPermission(Permissions.Transport.Manage)]
    public Task<FuelView> AddFuel(Guid id, FuelRequest request, CancellationToken ct) => transport.AddFuelAsync(id, request, ct);

    [HttpPost("vehicles/{id:guid}/maintenance")]
    [HasPermission(Permissions.Transport.Manage)]
    public Task<MaintenanceView> AddMaintenance(Guid id, MaintenanceRequest request, CancellationToken ct) => transport.AddMaintenanceAsync(id, request, ct);

    [HttpDelete("logs/{id:guid}")]
    [HasPermission(Permissions.Transport.Manage)]
    public async Task<IActionResult> DeleteLog(Guid id, CancellationToken ct)
    {
        await transport.DeleteLogAsync(id, ct);
        return NoContent();
    }

    [HttpGet("routes")]
    [HasPermission(Permissions.Transport.View)]
    public Task<List<RouteView>> Routes(CancellationToken ct) => transport.RoutesAsync(ct);

    [HttpPost("routes")]
    [HasPermission(Permissions.Transport.Manage)]
    public Task<RouteView> CreateRoute(RouteRequest request, CancellationToken ct) => transport.SaveRouteAsync(null, request, ct);

    [HttpPut("routes/{id:guid}")]
    [HasPermission(Permissions.Transport.Manage)]
    public Task<RouteView> UpdateRoute(Guid id, RouteRequest request, CancellationToken ct) => transport.SaveRouteAsync(id, request, ct);

    [HttpDelete("routes/{id:guid}")]
    [HasPermission(Permissions.Transport.Manage)]
    public async Task<IActionResult> DeleteRoute(Guid id, CancellationToken ct)
    {
        await transport.DeleteRouteAsync(id, ct);
        return NoContent();
    }
}

/// <summary>TRN-02/03: students on routes, mid-year changes and the month's transport charges.</summary>
[ApiController]
[Route("api/transport/assignments")]
[Tags("Transport")]
public sealed class TransportAssignmentsController(TransportAssignmentService assignments) : ControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.Transport.View)]
    public Task<List<AssignmentView>> List([FromQuery] Guid? routeId, [FromQuery] Guid? studentId, [FromQuery] bool activeOnly = true, CancellationToken ct = default) =>
        assignments.ListAsync(routeId, studentId, activeOnly, ct);

    [HttpPost]
    [HasPermission(Permissions.Transport.Manage)]
    public Task<AssignmentView> Assign(AssignRequest request, CancellationToken ct) => assignments.AssignAsync(request, ct);

    [HttpPost("{id:guid}/change")]
    [HasPermission(Permissions.Transport.Manage)]
    public Task<ChangeResult> Change(Guid id, ChangeRequest request, CancellationToken ct) => assignments.ChangeAsync(id, request, ct);

    [HttpPost("{id:guid}/end")]
    [HasPermission(Permissions.Transport.Manage)]
    public Task<AssignmentView> End(Guid id, EndRequest request, CancellationToken ct) => assignments.EndAsync(id, request, ct);

    [HttpGet("charges")]
    [HasPermission(Permissions.Transport.View)]
    public Task<ChargesReport> Charges([FromQuery] int year, [FromQuery] int month, [FromQuery] Guid? routeId, CancellationToken ct) =>
        assignments.ChargesAsync(year, month, routeId, ct);
}

/// <summary>TRN-04/05: live map, driver-mode positions, tracker feed, boarding scans.</summary>
[ApiController]
[Route("api/transport")]
[Tags("Transport: Live")]
public sealed class TransportLiveController(TrackingService tracking, ScanService scans, AcademicLookups lookups) : ControllerBase
{
    /// <summary>Where every bus is now: position, speed, next stop and ETA, today's trail, riders on board, alerts.</summary>
    [HttpGet("live")]
    [HasPermission(Permissions.Transport.View)]
    public Task<LiveBoard> Live([FromQuery] Guid? campusId, CancellationToken ct) => tracking.BoardAsync(campusId, ct);

    /// <summary>Driver mode / scanner: vehicles the crew may operate.</summary>
    [HttpGet("crew/vehicles")]
    [HasPermission(Permissions.Transport.Operate)]
    public Task<List<CrewVehicle>> CrewVehicles(CancellationToken ct) => tracking.CrewVehiclesAsync(ct);

    /// <summary>Driver mode: the crew's own bus (stops passed, next stop, on board).</summary>
    [HttpGet("crew/vehicles/{id:guid}/live")]
    [HasPermission(Permissions.Transport.Operate)]
    public Task<LiveVehicle> CrewLive(Guid id, CancellationToken ct) => tracking.CrewLiveAsync(id, ct);

    /// <summary>Driver mode: the crew's phone sends the bus's position every few seconds.</summary>
    [HttpPost("vehicles/{id:guid}/ping")]
    [HasPermission(Permissions.Transport.Operate)]
    public Task<PingResult> Ping(Guid id, PingRequest request, CancellationToken ct) => tracking.PhonePingAsync(id, request, ct);

    /// <summary>GPS tracker feed: send the installation's device key in the X-Device-Key header (Settings → Transport:GpsDeviceKey).</summary>
    [HttpPost("gps")]
    [AllowAnonymous]
    public Task<PingResult> Tracker(TrackerPing request, CancellationToken ct) =>
        tracking.TrackerPingAsync(Request.Headers["X-Device-Key"].FirstOrDefault(), request, ct);

    [HttpPost("scans")]
    [HasPermission(Permissions.Transport.Operate)]
    public Task<ScanResult> Scan(ScanRequest request, CancellationToken ct) => scans.ScanAsync(request, ct);

    [HttpGet("scans")]
    [HasPermission(Permissions.Transport.View)]
    public Task<ScanDay> Scans([FromQuery] DateOnly? date, [FromQuery] TripLeg? leg, [FromQuery] Guid? vehicleId, CancellationToken ct) =>
        scans.DayAsync(date ?? lookups.TodayDhaka, leg ?? TransportGeo.LegAt(TimeOnly.FromDateTime(DateTime.UtcNow.AddHours(6))), vehicleId, ct);
}

/// <summary>TRN-01: warns transport managers before a vehicle's papers or the driver's licence expire (once per paper and date).</summary>
public sealed class TransportDocumentJob : IScheduledJob
{
    public string Name => "transport-documents";
    public TimeSpan Interval => TimeSpan.FromHours(12);

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var settings = services.GetRequiredService<ISettingsService>();
        var tracking = services.GetRequiredService<TrackingService>();
        var notifications = services.GetRequiredService<INotificationService>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now.AddHours(6));
        foreach (var v in await db.Vehicles.AsNoTracking().Where(v => v.IsActive).ToListAsync(ct))
        {
            var days = await settings.GetIntAsync(SettingKeys.TransportExpiryAlertDays, 30, v.CampusId, ct);
            foreach (var d in TransportService.Documents(v, today, days).Where(d => d.State is "due" or "expired"))
            {
                var key = $"doc:{v.Id:N}:{d.Name}:{d.Expiry:yyyyMMdd}:{d.State}";
                if (await db.TransportAlerts.AnyAsync(a => a.Key == key, ct)) continue;
                var message = d.State == "expired"
                    ? $"{v.Name} ({v.RegistrationNo}): {d.Name} expired on {d.Expiry:dd MMM yyyy}."
                    : $"{v.Name} ({v.RegistrationNo}): {d.Name} expires on {d.Expiry:dd MMM yyyy} ({d.DaysLeft} days).";
                db.TransportAlerts.Add(new TransportAlert { CampusId = v.CampusId, VehicleId = v.Id, Type = TransportAlertType.DocumentExpiry, Date = today, AtUtc = now, Message = message, Key = key });
                foreach (var user in await tracking.ManagersAsync(v.CampusId, ct))
                    notifications.QueueRaw(NotificationChannel.InApp, user.ToString(), message, "Vehicle papers", MessagePriority.High, v.CampusId, user);
            }
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Keeps the GPS history to 60 days.</summary>
public sealed class GpsCleanupJob : IScheduledJob
{
    public string Name => "gps-cleanup";
    public TimeSpan Interval => TimeSpan.FromHours(24);

    public async Task RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var cutoff = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime.AddDays(-60);
        await db.GpsPings.Where(p => p.AtUtc < cutoff).ExecuteDeleteAsync(ct);
    }
}

public sealed class VehicleRequestValidator : AbstractValidator<VehicleRequest>
{
    public VehicleRequestValidator()
    {
        RuleFor(x => x.RegistrationNo).NotEmpty().MaximumLength(32);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Capacity).InclusiveBetween(1, 120);
        RuleFor(x => x.GpsDeviceId).MaximumLength(64);
    }
}

public sealed class RouteRequestValidator : AbstractValidator<RouteRequest>
{
    public RouteRequestValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(32);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.MonthlyFee).GreaterThanOrEqualTo(0);
        RuleForEach(x => x.Stops).ChildRules(s =>
        {
            s.RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
            s.RuleFor(x => x.MonthlyFee).GreaterThanOrEqualTo(0).When(x => x.MonthlyFee is not null);
            s.RuleFor(x => x.Latitude).InclusiveBetween(-90, 90).When(x => x.Latitude is not null);
            s.RuleFor(x => x.Longitude).InclusiveBetween(-180, 180).When(x => x.Longitude is not null);
        });
    }
}

public sealed class FuelRequestValidator : AbstractValidator<FuelRequest>
{
    public FuelRequestValidator()
    {
        RuleFor(x => x.Litres).GreaterThan(0).LessThan(1000);
        RuleFor(x => x.Cost).GreaterThanOrEqualTo(0);
    }
}

public sealed class MaintenanceRequestValidator : AbstractValidator<MaintenanceRequest>
{
    public MaintenanceRequestValidator()
    {
        RuleFor(x => x.Description).NotEmpty().MaximumLength(500);
        RuleFor(x => x.Cost).GreaterThanOrEqualTo(0);
        RuleFor(x => x.DowntimeDays).InclusiveBetween(0, 365);
    }
}
