using SchoolManagement.Domain.Transport;

namespace SchoolManagement.Web.Models;

// Mirrors SchoolManagement.Api/Modules/Transport (TRN-01 … TRN-06).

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

public record BusRouteView(Guid Id, Guid CampusId, string Code, string Name, Guid? VehicleId, string? VehicleName, int? Capacity, decimal MonthlyFee, bool IsActive,
    string? Notes, int Students, IReadOnlyList<StopView> Stops);

public record FuelRequest(DateOnly Date, decimal Litres, decimal Cost, int? Odometer, string? Station, string? Note);
public record FuelView(Guid Id, DateOnly Date, decimal Litres, decimal Cost, int? Odometer, string? Station, string? Note, decimal? KmPerLitre);

public record MaintenanceRequest(DateOnly Date, MaintenanceType Type, string Description, decimal Cost, int? Odometer, int DowntimeDays, DateOnly? NextDueDate,
    int? NextDueOdometer, string? Garage);
public record MaintenanceView(Guid Id, DateOnly Date, MaintenanceType Type, string Description, decimal Cost, int? Odometer, int DowntimeDays, DateOnly? NextDueDate,
    int? NextDueOdometer, string? Garage);

public record VehicleSummary(Guid VehicleId, int Year, decimal FuelLitres, decimal FuelCost, int? KmDriven, decimal? KmPerLitre, decimal MaintenanceCost,
    int DowntimeDays, DateOnly? NextServiceDate, int? NextServiceOdometer, IReadOnlyList<FuelView> Fuel, IReadOnlyList<MaintenanceView> Maintenance);

public record AssignRequest(Guid StudentId, Guid RouteId, Guid StopId, DateOnly FromDate, decimal? MonthlyFee, string? Note);
public record ChangeRequest(Guid RouteId, Guid StopId, DateOnly FromDate, decimal? MonthlyFee, string? Note);
public record EndRequest(DateOnly ToDate, string? Note);

public record TransportAssignmentView(Guid Id, Guid StudentId, string AdmissionNo, string StudentName, string? ClassName, Guid CampusId, Guid RouteId, string RouteName,
    Guid StopId, string StopName, TimeOnly PickupTime, TimeOnly DropTime, DateOnly FromDate, DateOnly? ToDate, decimal MonthlyFee, string? Note, bool Active);

public record ProrationLine(string Route, string Stop, DateOnly From, DateOnly? To, int Days, decimal MonthlyFee, decimal Amount);
public record ChangeResult(TransportAssignmentView Assignment, int Year, int Month, IReadOnlyList<ProrationLine> MonthCharges, decimal MonthTotal);

public record ChargeRow(Guid StudentId, string AdmissionNo, string StudentName, string? ClassName, string Route, string Stop, DateOnly From, DateOnly? To, int Days,
    decimal MonthlyFee, decimal Amount);
public record ChargesReport(int Year, int Month, IReadOnlyList<ChargeRow> Rows, decimal Total);

// ---- TRN-04 live tracking
public record CrewVehicle(Guid Id, string Name, string RegistrationNo, Guid CampusId, string? RouteName);
public record PingRequest(double Latitude, double Longitude, double? SpeedKmh, double? Heading, double? AccuracyMetres);
public record PingResult(DateTime AtUtc, string? NextStop, int? EtaMinutes, IReadOnlyList<string> Alerts);
public record LiveStop(Guid StopId, int Sequence, string Name, double? Latitude, double? Longitude, TimeOnly PickupTime, TimeOnly DropTime, bool Passed);
public record AlertView(TransportAlertType Type, DateTime AtUtc, string Message);

public record LiveVehicle(Guid VehicleId, string Name, string RegistrationNo, Guid CampusId, Guid? RouteId, string? RouteName, string? DriverName, string? DriverPhone,
    string? HelperName, string? HelperPhone, double? Latitude, double? Longitude, double? SpeedKmh, double? Heading, DateTime? LastPingUtc, bool Online,
    PingSource? Source, TripLeg Leg, string? NextStop, int? EtaMinutes, IReadOnlyList<LiveStop> Stops, IReadOnlyList<double[]> Trail, int OnBoard,
    IReadOnlyList<AlertView> Alerts);

public record LiveBoard(DateTime AtUtc, IReadOnlyList<LiveVehicle> Vehicles);

// ---- TRN-05 boarding scans
public record ScanRequest(Guid VehicleId, string Code, ScanType Type, double? Latitude, double? Longitude);
public record ScanView(Guid Id, Guid StudentId, string StudentName, string AdmissionNo, ScanType Type, TripLeg Leg, DateTime AtUtc, string Vehicle, ScanMethod Method,
    bool WrongVehicle);
public record ScanResult(ScanView Scan, string Message, bool Duplicate);
public record ScanException(Guid StudentId, string StudentName, string AdmissionNo, string? Stop, string Problem, bool AbsentToday);
public record ScanDay(DateOnly Date, TripLeg Leg, Guid? VehicleId, IReadOnlyList<ScanView> Scans, IReadOnlyList<ScanException> Exceptions, int Expected, int Boarded);

public record StudentTransport(Guid StudentId, TransportAssignmentView? Assignment, string? VehicleName, string? RegistrationNo, string? DriverName, string? DriverPhone,
    string? HelperName, string? HelperPhone, LiveVehicle? Live, int? EtaToMyStopMinutes, IReadOnlyList<ScanView> TodayScans);

/// <summary>Builds the JSON that smMap.update (wwwroot/js/app.js) draws.</summary>
public static class MapData
{
    public static object Vehicle(LiveVehicle v, bool highlight = false) => new
    {
        id = v.VehicleId, name = v.Name, reg = v.RegistrationNo, lat = v.Latitude, lng = v.Longitude, online = v.Online,
        seen = v.LastPingUtc is null ? "never" : Shared.Format.Time(v.LastPingUtc), speed = v.SpeedKmh, heading = v.Heading,
        next = v.NextStop, eta = v.EtaMinutes, onBoard = v.OnBoard, highlight,
        route = v.Stops.OrderBy(s => s.Sequence).Where(s => s.Latitude is not null && s.Longitude is not null).Select(s => new[] { s.Latitude!.Value, s.Longitude!.Value }).ToList(),
        stops = v.Stops.Select(s => new
        {
            name = s.Name, lat = s.Latitude, lng = s.Longitude, passed = s.Passed,
            time = (v.Leg == TripLeg.Morning ? s.PickupTime : s.DropTime).ToString("hh:mm tt")
        }).ToList(),
        trail = v.Trail
    };
}
