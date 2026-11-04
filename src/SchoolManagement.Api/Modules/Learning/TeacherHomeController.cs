using SchoolManagement.Api.Modules.Academics;
using SchoolManagement.Api.Modules.Attendance;
using SchoolManagement.Api.Modules.Exams;
using SchoolManagement.Domain.Attendance;
using SchoolManagement.Domain.Learning;

namespace SchoolManagement.Api.Modules.Learning;

public record TeacherTodo(string Kind, string Title, string? Detail, string Link, int Count);

public record TeacherSection(Guid SectionId, Guid CampusId, string Label, bool IsClassTeacher, IReadOnlyList<string> Subjects, int Students, bool? RegisterTaken);

public record TeacherHome(string Name, DateOnly Date, string? ClosedReason, TimetableService.MyDay Day, IReadOnlyList<TeacherTodo> Todos,
    IReadOnlyList<TeacherSection> Sections);

/// <summary>
/// PRT-06: the teacher's phone-friendly home — today's periods and cover, the classes they teach, and what is waiting
/// for them: registers to take, hand-ins to mark, mark sheets to finish and leave applications to decide.
/// </summary>
[ApiController]
[Route("api/teacher")]
[Tags("Portal: Teacher")]
[Authorize]
public sealed class TeacherHomeController(
    AppDbContext db,
    AcademicLookups lookups,
    SchoolDays schoolDays,
    TimetableService timetable,
    MarkService marks,
    StudentLeaveService leaves,
    ICurrentUser currentUser) : ControllerBase
{
    [HttpGet("home")]
    public async Task<TeacherHome> Home(CancellationToken ct)
    {
        if (currentUser.UserId is not { } me || !(currentUser.HasPermission(Permissions.Learning.Teach) || currentUser.HasPermission(Permissions.Attendance.Take)
                                                 || currentUser.HasPermission(Permissions.Exams.Marks)))
            throw new ForbiddenException("This page is for teachers.");
        var today = lookups.TodayDhaka;
        var name = (await lookups.UserNamesAsync([me], ct)).GetValueOrDefault(me) ?? "";
        var day = await timetable.MyDayAsync(me, today, ct);

        // Sections I teach this year: as class teacher or through a subject allocation.
        var yearId = await db.AcademicYears.AsNoTracking().Where(y => y.StartDate <= today && y.EndDate >= today).OrderByDescending(y => y.IsCurrent)
            .Select(y => (Guid?)y.Id).FirstOrDefaultAsync(ct);
        var classTeacherOf = await db.Sections.IgnoreQueryFilters().AsNoTracking()
            .Where(s => !s.IsDeleted && s.AcademicYearId == yearId && s.ClassTeacherUserId == me).Select(s => s.Id).ToListAsync(ct);
        var allocations = await db.TeacherAllocations.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.AcademicYearId == yearId && a.TeacherUserId == me).Select(a => new { a.SectionId, a.SubjectId }).ToListAsync(ct);
        var sectionIds = classTeacherOf.Concat(allocations.Select(a => a.SectionId)).Distinct().ToList();
        var sections = await lookups.SectionsAsync(sectionIds, ct);
        var subjects = await lookups.SubjectsAsync(ct);
        var registers = (await db.AttendanceRegisters.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.Date == today && r.PeriodNo == null && sectionIds.Contains(r.SectionId)).Select(r => r.SectionId).ToListAsync(ct)).ToHashSet();
        var counts = await db.StudentEnrolments.IgnoreQueryFilters().AsNoTracking()
            .Where(e => !e.IsDeleted && e.SectionId != null && sectionIds.Contains(e.SectionId.Value) && e.StartDate <= today && (e.EndDate == null || e.EndDate >= today))
            .GroupBy(e => e.SectionId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        var mySections = new List<TeacherSection>();
        string? closed = null;
        foreach (var s in sections.Values.OrderBy(s => s.Label))
        {
            var closedHere = await schoolDays.ClosedReasonAsync(s.CampusId, today, ct);
            closed ??= closedHere;
            mySections.Add(new TeacherSection(s.Id, s.CampusId, s.Label, classTeacherOf.Contains(s.Id),
                allocations.Where(a => a.SectionId == s.Id).Select(a => subjects.GetValueOrDefault(a.SubjectId).Name ?? "?").OrderBy(x => x).ToList(),
                counts.GetValueOrDefault(s.Id), closedHere is null ? registers.Contains(s.Id) : null));
        }

        var todos = new List<TeacherTodo>();
        foreach (var s in mySections.Where(s => s.IsClassTeacher && s.RegisterTaken == false && s.Students > 0))
            todos.Add(new TeacherTodo("register", $"Take today's register: {s.Label}", $"{s.Students} students", $"attendance?section={s.SectionId}&campus={s.CampusId}", s.Students));

        var mine = await db.Assignments.AsNoTracking().Where(a => a.PostedByUserId == me && a.DueAtLocal >= today.AddDays(-30).ToDateTime(TimeOnly.MinValue))
            .Select(a => new { a.Id, a.Title, a.SectionId, a.DueAtLocal }).ToListAsync(ct);
        var ids = mine.Select(a => a.Id).ToList();
        var toMark = await db.AssignmentSubmissions.AsNoTracking().Where(s => ids.Contains(s.AssignmentId) && s.Status == SubmissionStatus.Submitted)
            .GroupBy(s => s.AssignmentId).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        foreach (var m in toMark)
        {
            var a = mine.First(x => x.Id == m.Key);
            todos.Add(new TeacherTodo("homework", $"Mark homework: {a.Title}", sections.GetValueOrDefault(a.SectionId)?.Label, $"learning/homework/{a.Id}", m.Count));
        }

        if (currentUser.HasPermission(Permissions.Exams.Marks) || currentUser.HasPermission(Permissions.Exams.Moderate))
            foreach (var m in (await marks.MineAsync(ct)).Where(m => m.Sheet.Status == Domain.Exams.MarkSheetStatus.Draft && sectionIds.Contains(m.Sheet.SectionId)))
                todos.Add(new TeacherTodo("marks", $"Enter marks: {m.Sheet.SubjectName} · {m.Sheet.SectionLabel}", m.ExamName,
                    $"exams/marks/{m.Sheet.PaperId}/{m.Sheet.SectionId}", m.Sheet.Candidates - m.Sheet.Complete));

        if (currentUser.HasPermission(Permissions.Attendance.Take))
        {
            var pending = (await leaves.ListAsync(LeaveStatus.Pending, null, null, null, ct)).Where(l => l.CanDecide).ToList();
            if (pending.Count > 0)
                todos.Add(new TeacherTodo("leave", "Decide leave applications", string.Join(", ", pending.Take(3).Select(l => l.StudentName)), "attendance/leave", pending.Count));
        }

        return new TeacherHome(name, today, closed, day, todos, mySections);
    }
}
