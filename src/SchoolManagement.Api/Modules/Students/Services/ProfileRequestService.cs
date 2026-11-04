using System.Text.Json;
using System.Text.RegularExpressions;
using SchoolManagement.Api.Modules.Academics;
using SchoolManagement.Api.Modules.Learning;
using SchoolManagement.Domain.Notifications;
using SchoolManagement.Domain.Students;
using SchoolManagement.Infrastructure.Notifications;

namespace SchoolManagement.Api.Modules.Students.Services;

public record ProfileField(string Key, string Label, string? Value);

public record GuardianProfile(Guid GuardianId, string Name, string Relationship, bool IsPrimary, bool IsMe, IReadOnlyList<ProfileField> Fields);

public record ProfileChangeView(string Field, string Label, string? Old, string? New);

public record ProfileRequestView(Guid Id, Guid StudentId, string StudentName, string AdmissionNo, Guid CampusId, ProfileTarget Target, Guid? GuardianId,
    string? GuardianName, IReadOnlyList<ProfileChangeView> Changes, string? Reason, ProfileRequestStatus Status, string? RequestedBy, DateTime RequestedAtUtc,
    string? DecidedBy, DateTime? DecidedAtUtc, string? DecisionNote);

public record PortalProfile(Guid StudentId, string Name, string AdmissionNo, IReadOnlyList<ProfileField> StudentFields, IReadOnlyList<GuardianProfile> Guardians,
    bool CanRequest, IReadOnlyList<ProfileRequestView> Requests);

public record ProfileChangeRequest(ProfileTarget Target, Guid? GuardianId, Dictionary<string, string?> Changes, string? Reason);

public record ProfileDecision(bool Approve, string? Note);

/// <summary>
/// PRT-07: guardians request changes to contact and address details from the portal; the office approves (the change
/// is applied and audited) or refuses with a reason. Requests keep the old and new values as the history.
/// </summary>
public sealed partial class ProfileRequestService(
    AppDbContext db,
    PortalAccess portal,
    AcademicLookups lookups,
    INotificationService notifications,
    ICurrentUser currentUser,
    TimeProvider clock)
{
    private static readonly (string Key, string Label)[] StudentFields =
        [("PresentAddress", "Present address"), ("PermanentAddress", "Permanent address"), ("Phone", "Student phone"), ("Email", "Student e-mail"),
         ("BloodGroup", "Blood group"), ("SpecialNeeds", "Medical / special needs")];

    private static readonly (string Key, string Label)[] GuardianFields =
        [("Phone", "Mobile"), ("AltPhone", "Alternative phone"), ("Email", "E-mail"), ("Address", "Address"), ("Occupation", "Occupation"), ("Organisation", "Organisation")];

    // ------------------------------------------------------------------ portal

    public async Task<PortalProfile> ProfileAsync(Guid studentId, CancellationToken ct)
    {
        await portal.EnsureAsync(studentId, ct);
        var s = await db.Students.IgnoreQueryFilters().AsNoTracking().FirstAsync(x => x.Id == studentId, ct);
        var links = await db.StudentGuardians.IgnoreQueryFilters().AsNoTracking().Include(g => g.Guardian)
            .Where(g => g.StudentId == studentId && !g.Guardian!.IsDeleted).OrderByDescending(g => g.IsPrimaryContact).ToListAsync(ct);
        var requests = await db.ProfileUpdateRequests.IgnoreQueryFilters().AsNoTracking().Where(r => !r.IsDeleted && r.StudentId == studentId)
            .OrderByDescending(r => r.CreatedAtUtc).Take(50).ToListAsync(ct);
        return new PortalProfile(s.Id, s.FullName, s.AdmissionNo, StudentFields.Select(f => new ProfileField(f.Key, f.Label, Read(s, f.Key))).ToList(),
            links.Select(g => new GuardianProfile(g.GuardianId, g.Guardian!.Name, g.Relationship, g.IsPrimaryContact, g.Guardian.UserId == currentUser.UserId,
                GuardianFields.Select(f => new ProfileField(f.Key, f.Label, Read(g.Guardian, f.Key))).ToList())).ToList(),
            await IsGuardianOfAsync(studentId, ct), await ViewsAsync(requests, ct));
    }

    public async Task<ProfileRequestView> RequestAsync(Guid studentId, ProfileChangeRequest r, CancellationToken ct)
    {
        await portal.EnsureAsync(studentId, ct);
        if (!await IsGuardianOfAsync(studentId, ct)) throw new ForbiddenException("Changes are requested by a guardian.");
        var s = await db.Students.IgnoreQueryFilters().AsNoTracking().FirstAsync(x => x.Id == studentId, ct);

        object record;
        (string Key, string Label)[] allowed;
        if (r.Target == ProfileTarget.Guardian)
        {
            var link = await db.StudentGuardians.IgnoreQueryFilters().AsNoTracking().Include(g => g.Guardian)
                .FirstOrDefaultAsync(g => g.StudentId == studentId && g.GuardianId == r.GuardianId && !g.Guardian!.IsDeleted, ct)
                ?? throw new DomainException("Choose a guardian of this student.", "bad_guardian");
            record = link.Guardian!;
            allowed = GuardianFields;
        }
        else
        {
            record = s;
            allowed = StudentFields;
        }

        var changes = new Dictionary<string, string?>();
        var old = new Dictionary<string, string?>();
        foreach (var (key, value) in r.Changes)
        {
            if (allowed.All(f => f.Key != key)) throw new DomainException($"'{key}' cannot be changed from the portal.", "bad_field");
            var clean = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            Validate(key, clean);
            if (key is "Phone" or "AltPhone" && clean is not null) clean = NormalisePhone(clean);
            if (clean == Read(record, key)) continue;
            changes[key] = clean;
            old[key] = Read(record, key);
        }
        if (changes.Count == 0) throw new DomainException("Nothing has changed.", "no_changes");
        if (await db.ProfileUpdateRequests.IgnoreQueryFilters().AnyAsync(x => !x.IsDeleted && x.StudentId == studentId && x.Target == r.Target
                                                                         && x.GuardianId == (r.Target == ProfileTarget.Guardian ? r.GuardianId : null)
                                                                         && x.Status == ProfileRequestStatus.Pending, ct))
            throw new DomainException("A request for these details is already waiting for the office.", "request_pending", isConflict: true);

        var request = new ProfileUpdateRequest
        {
            CampusId = s.CampusId, StudentId = studentId, Target = r.Target, GuardianId = r.Target == ProfileTarget.Guardian ? r.GuardianId : null,
            ChangesJson = JsonSerializer.Serialize(changes), OldValuesJson = JsonSerializer.Serialize(old), Reason = LearningText.Clean(r.Reason),
            Status = ProfileRequestStatus.Pending, RequestedByUserId = currentUser.UserId
        };
        using (db.ElevateToSystem()) // the family's request on the child's campus
        {
            db.ProfileUpdateRequests.Add(request);
            await db.SaveChangesAsync(ct);
        }
        return (await ViewsAsync([request], ct))[0];
    }

    public async Task CancelAsync(Guid id, CancellationToken ct)
    {
        var r = await db.ProfileUpdateRequests.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct) ?? throw new NotFoundException("Request", id);
        if (r.RequestedByUserId != currentUser.UserId) throw new ForbiddenException("Only the person who asked can withdraw the request.");
        if (r.Status != ProfileRequestStatus.Pending) throw new DomainException("The office has already decided this request.", "decided", isConflict: true);
        r.Status = ProfileRequestStatus.Cancelled;
        using (db.ElevateToSystem()) await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ office

    public async Task<List<ProfileRequestView>> ListAsync(ProfileRequestStatus? status, Guid? studentId, CancellationToken ct)
    {
        var q = db.ProfileUpdateRequests.AsNoTracking();
        if (status is not null) q = q.Where(r => r.Status == status);
        if (studentId is not null) q = q.Where(r => r.StudentId == studentId);
        return await ViewsAsync(await q.OrderBy(r => r.Status).ThenByDescending(r => r.CreatedAtUtc).Take(300).ToListAsync(ct), ct);
    }

    /// <summary>Approve (apply the values) or refuse. The guardian is told in-app.</summary>
    public async Task<ProfileRequestView> DecideAsync(Guid id, ProfileDecision d, CancellationToken ct)
    {
        var r = await db.ProfileUpdateRequests.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Request", id);
        currentUser.EnsurePermission(Permissions.Students.Edit, r.CampusId);
        if (r.Status != ProfileRequestStatus.Pending) throw new DomainException("This request is already decided.", "decided", isConflict: true);
        if (!d.Approve && string.IsNullOrWhiteSpace(d.Note)) throw new DomainException("Give the guardian a reason for refusing.", "note_required");

        if (d.Approve)
        {
            var changes = JsonSerializer.Deserialize<Dictionary<string, string?>>(r.ChangesJson) ?? [];
            object record = r.Target == ProfileTarget.Guardian
                ? await db.Guardians.FirstOrDefaultAsync(g => g.Id == r.GuardianId, ct) ?? throw new NotFoundException("Guardian", r.GuardianId!)
                : await db.Students.FirstAsync(s => s.Id == r.StudentId, ct);
            foreach (var (key, value) in changes) Write(record, key, value);
        }
        r.Status = d.Approve ? ProfileRequestStatus.Approved : ProfileRequestStatus.Rejected;
        r.DecidedByUserId = currentUser.UserId;
        r.DecidedAtUtc = clock.GetUtcNow().UtcDateTime;
        r.DecisionNote = LearningText.Clean(d.Note);
        if (r.RequestedByUserId is { } requester)
            notifications.QueueRaw(NotificationChannel.InApp, requester.ToString(),
                d.Approve ? "Your request to update the contact details has been approved." : $"Your request to update the contact details was not approved: {r.DecisionNote}",
                "Profile update", campusId: r.CampusId, recipientUserId: requester);
        await db.SaveChangesAsync(ct);
        return (await ViewsAsync([r], ct))[0];
    }

    // ------------------------------------------------------------------ internals

    private async Task<bool> IsGuardianOfAsync(Guid studentId, CancellationToken ct) =>
        currentUser.UserId is { } me && currentUser.HasPermission(Permissions.Portal.Parent)
        && await db.StudentGuardians.IgnoreQueryFilters().AnyAsync(g => g.StudentId == studentId && g.Guardian!.UserId == me && !g.Guardian.IsDeleted, ct);

    private static string? Read(object record, string key) => record.GetType().GetProperty(key)?.GetValue(record) as string;

    private static void Write(object record, string key, string? value)
    {
        if (key == "Phone" && record is Guardian && value is null) throw new DomainException("A guardian must keep a mobile number.", "phone_required");
        record.GetType().GetProperty(key)!.SetValue(record, value);
    }

    private static void Validate(string key, string? value)
    {
        if (value is null) return;
        if (key is "Phone" or "AltPhone" && !BdPhone().IsMatch(value.Replace(" ", "").Replace("-", "")))
            throw new DomainException($"'{value}' is not a Bangladeshi mobile number (01XXXXXXXXX).", "bad_phone");
        if (key == "Email" && !value.Contains('@')) throw new DomainException($"'{value}' is not an e-mail address.", "bad_email");
        if (value.Length > 500) throw new DomainException("A value is too long (500 characters at most).", "too_long");
    }

    /// <summary>Stored the way the rest of the system stores mobiles: +8801XXXXXXXXX.</summary>
    private static string NormalisePhone(string phone)
    {
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        return "+880" + digits[^10..];
    }

    [GeneratedRegex(@"^(\+?88)?01[3-9]\d{8}$")]
    private static partial Regex BdPhone();

    private async Task<List<ProfileRequestView>> ViewsAsync(IReadOnlyList<ProfileUpdateRequest> rows, CancellationToken ct)
    {
        var studentIds = rows.Select(r => r.StudentId).Distinct().ToList();
        var students = await db.Students.IgnoreQueryFilters().AsNoTracking().Where(s => studentIds.Contains(s.Id))
            .Select(s => new { s.Id, s.AdmissionNo, Name = s.FirstName + (s.LastName == null ? "" : " " + s.LastName) }).ToDictionaryAsync(s => s.Id, ct);
        var guardianIds = rows.Select(r => r.GuardianId).OfType<Guid>().Distinct().ToList();
        var guardians = await db.Guardians.IgnoreQueryFilters().AsNoTracking().Where(g => guardianIds.Contains(g.Id)).ToDictionaryAsync(g => g.Id, g => g.Name, ct);
        var names = await lookups.UserNamesAsync(rows.SelectMany(r => new[] { r.RequestedByUserId, r.DecidedByUserId }), ct);
        return rows.Select(r =>
        {
            var changes = JsonSerializer.Deserialize<Dictionary<string, string?>>(r.ChangesJson) ?? [];
            var old = JsonSerializer.Deserialize<Dictionary<string, string?>>(r.OldValuesJson) ?? [];
            var labels = r.Target == ProfileTarget.Guardian ? GuardianFields : StudentFields;
            var s = students.GetValueOrDefault(r.StudentId);
            return new ProfileRequestView(r.Id, r.StudentId, s?.Name ?? "?", s?.AdmissionNo ?? "?", r.CampusId, r.Target, r.GuardianId,
                r.GuardianId is { } g ? guardians.GetValueOrDefault(g) : null,
                changes.Select(c => new ProfileChangeView(c.Key, labels.FirstOrDefault(l => l.Key == c.Key).Label ?? c.Key, old.GetValueOrDefault(c.Key), c.Value)).ToList(),
                r.Reason, r.Status, r.RequestedByUserId is { } by ? names.GetValueOrDefault(by) : null, r.CreatedAtUtc,
                r.DecidedByUserId is { } d ? names.GetValueOrDefault(d) : null, r.DecidedAtUtc, r.DecisionNote);
        }).ToList();
    }
}

/// <summary>PRT-07 office side: the queue of guardians' profile update requests.</summary>
[ApiController]
[Route("api/students/profile-requests")]
[Tags("Students")]
public sealed class ProfileRequestsController(ProfileRequestService requests) : ControllerBase
{
    [HttpGet]
    [HasPermission(Permissions.Students.View)]
    public Task<List<ProfileRequestView>> List([FromQuery] ProfileRequestStatus? status, [FromQuery] Guid? studentId, CancellationToken ct) =>
        requests.ListAsync(status, studentId, ct);

    [HttpPost("{id:guid}/decide")]
    [HasPermission(Permissions.Students.Edit)]
    public Task<ProfileRequestView> Decide(Guid id, ProfileDecision decision, CancellationToken ct) => requests.DecideAsync(id, decision, ct);
}

public sealed class ProfileChangeRequestValidator : AbstractValidator<ProfileChangeRequest>
{
    public ProfileChangeRequestValidator()
    {
        RuleFor(x => x.Changes).NotEmpty();
        RuleFor(x => x.Reason).MaximumLength(500);
    }
}

public sealed class ProfileDecisionValidator : AbstractValidator<ProfileDecision>
{
    public ProfileDecisionValidator() => RuleFor(x => x.Note).MaximumLength(500);
}
