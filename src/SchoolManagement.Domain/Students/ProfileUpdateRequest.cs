using SchoolManagement.Domain.Common;

namespace SchoolManagement.Domain.Students;

public enum ProfileTarget
{
    Student = 0,
    Guardian = 1
}

public enum ProfileRequestStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
    Cancelled = 3
}

/// <summary>
/// PRT-07: a guardian asks for contact/address details to change; the office approves (applied to the record) or
/// refuses. Old and new values are kept as the history.
/// </summary>
[Audited]
public class ProfileUpdateRequest : CampusEntity
{
    public Guid StudentId { get; set; }
    public ProfileTarget Target { get; set; }

    /// <summary>The guardian whose details change (Target = Guardian).</summary>
    public Guid? GuardianId { get; set; }

    /// <summary>JSON object of field → requested value.</summary>
    public required string ChangesJson { get; set; }

    /// <summary>JSON object of field → value at the time of the request.</summary>
    public required string OldValuesJson { get; set; }
    public string? Reason { get; set; }
    public ProfileRequestStatus Status { get; set; }
    public Guid? RequestedByUserId { get; set; }
    public Guid? DecidedByUserId { get; set; }
    public DateTime? DecidedAtUtc { get; set; }
    public string? DecisionNote { get; set; }
}
