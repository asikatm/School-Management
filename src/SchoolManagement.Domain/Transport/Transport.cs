using SchoolManagement.Domain.Common;

namespace SchoolManagement.Domain.Transport;

public enum VehicleType
{
    Bus = 0,
    Minibus = 1,
    Microbus = 2,
    Car = 3
}

/// <summary>TRN-01: a school vehicle with its papers (fitness, insurance, tax token, route permit), crew and GPS tracker.</summary>
[Audited]
public class Vehicle : CampusEntity
{
    public required string RegistrationNo { get; set; }

    /// <summary>Short name painted on the bus, e.g. "Bus 3".</summary>
    public required string Name { get; set; }
    public VehicleType Type { get; set; }
    public int Capacity { get; set; } = 40;
    public string? Model { get; set; }
    public DateOnly? FitnessExpiry { get; set; }
    public DateOnly? InsuranceExpiry { get; set; }
    public DateOnly? TaxTokenExpiry { get; set; }
    public DateOnly? RoutePermitExpiry { get; set; }
    public string? DriverName { get; set; }
    public string? DriverPhone { get; set; }
    public string? DriverLicenseNo { get; set; }
    public DateOnly? DriverLicenseExpiry { get; set; }
    public string? HelperName { get; set; }
    public string? HelperPhone { get; set; }

    /// <summary>The GPS tracker's id (IMEI) when one is fitted; phones in driver mode need none.</summary>
    public string? GpsDeviceId { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Notes { get; set; }
}

/// <summary>TRN-01: a bus route (morning pick-up runs stop 1 → school, afternoon drop runs school → stop 1).</summary>
[Audited]
public class TransportRoute : CampusEntity
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public Guid? VehicleId { get; set; }

    /// <summary>TRN-03: the monthly fee for the route; a stop may set its own (zone pricing).</summary>
    public decimal MonthlyFee { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Notes { get; set; }
    public ICollection<RouteStop> Stops { get; set; } = [];
}

/// <summary>TRN-01: a stop with its pick-up and drop times and map position.</summary>
public class RouteStop : Entity
{
    public Guid RouteId { get; set; }
    public int Sequence { get; set; }
    public required string Name { get; set; }
    public string? Landmark { get; set; }
    public TimeOnly PickupTime { get; set; }
    public TimeOnly DropTime { get; set; }
    public decimal? MonthlyFee { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
}

/// <summary>TRN-02: a student's use of a route and stop for a period; a mid-year change closes one row and opens another.</summary>
[Audited]
public class TransportAssignment : CampusRecord, IAcademicYearScoped
{
    public Guid AcademicYearId { get; set; }
    public Guid StudentId { get; set; }
    public Guid RouteId { get; set; }
    public Guid StopId { get; set; }
    public DateOnly FromDate { get; set; }
    public DateOnly? ToDate { get; set; }

    /// <summary>The monthly fee agreed when the service started (TRN-03).</summary>
    public decimal MonthlyFee { get; set; }
    public string? Note { get; set; }
}

public enum PingSource
{
    Tracker = 0,
    DriverPhone = 1
}

/// <summary>TRN-04: one reported position of a vehicle.</summary>
public class GpsPing : Entity
{
    public Guid VehicleId { get; set; }
    public DateTime AtUtc { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? SpeedKmh { get; set; }
    public double? Heading { get; set; }
    public double? AccuracyMetres { get; set; }
    public PingSource Source { get; set; }
}

public enum TransportAlertType
{
    NearStop = 0,
    Speeding = 1,
    OffRoute = 2,
    DocumentExpiry = 3
}

/// <summary>TRN-04 / TRN-01: an alert raised for a vehicle (also used to send each alert once).</summary>
public class TransportAlert : CampusRecord
{
    public Guid? VehicleId { get; set; }
    public Guid? RouteId { get; set; }
    public Guid? StopId { get; set; }
    public TransportAlertType Type { get; set; }
    public DateOnly Date { get; set; }
    public DateTime AtUtc { get; set; }
    public required string Message { get; set; }

    /// <summary>De-duplication key, e.g. the stop and trip leg, or the document and its expiry date.</summary>
    public string? Key { get; set; }
}

public enum ScanType
{
    Board = 0,
    Alight = 1
}

public enum TripLeg
{
    Morning = 0,
    Afternoon = 1
}

public enum ScanMethod
{
    Rfid = 0,
    Qr = 1,
    Manual = 2
}

/// <summary>TRN-05: a student boarding or leaving a vehicle.</summary>
[Audited]
public class BoardingScan : CampusRecord
{
    public Guid StudentId { get; set; }
    public Guid VehicleId { get; set; }
    public Guid? RouteId { get; set; }
    public ScanType Type { get; set; }
    public TripLeg Leg { get; set; }
    public DateOnly Date { get; set; }
    public DateTime AtUtc { get; set; }
    public ScanMethod Method { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    /// <summary>The student is not assigned to this vehicle's route.</summary>
    public bool WrongVehicle { get; set; }
    public Guid? ScannedByUserId { get; set; }
}

/// <summary>TRN-06: a fuel purchase.</summary>
[Audited]
public class FuelLog : CampusRecord
{
    public Guid VehicleId { get; set; }
    public DateOnly Date { get; set; }
    public decimal Litres { get; set; }
    public decimal Cost { get; set; }
    public int? Odometer { get; set; }
    public string? Station { get; set; }
    public string? Note { get; set; }
}

public enum MaintenanceType
{
    Service = 0,
    Repair = 1,
    Tyres = 2,
    Inspection = 3,
    Other = 4
}

/// <summary>TRN-06: a service or repair, its cost, downtime and when the next service is due.</summary>
[Audited]
public class MaintenanceLog : CampusRecord
{
    public Guid VehicleId { get; set; }
    public DateOnly Date { get; set; }
    public MaintenanceType Type { get; set; }
    public required string Description { get; set; }
    public decimal Cost { get; set; }
    public int? Odometer { get; set; }
    public int DowntimeDays { get; set; }
    public DateOnly? NextDueDate { get; set; }
    public int? NextDueOdometer { get; set; }
    public string? Garage { get; set; }
}
