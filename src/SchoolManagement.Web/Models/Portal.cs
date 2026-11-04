using SchoolManagement.Domain.Attendance;
using SchoolManagement.Domain.Students;

namespace SchoolManagement.Web.Models;

// Mirrors SchoolManagement.Api/Modules/Communication (notice board) and the student dashboard in FamilyPortalController.

public record NoticeView(Guid Id, Guid? CampusId, string? CampusName, Guid? YearGroupId, string? ClassName, string Title, string? TitleBn, string Body,
    bool ForStudents, bool ForParents, bool ForStaff, bool IsPinned, bool IsUrgent, DateTime PublishedAtUtc, DateOnly? ExpiresOn, bool HasAttachment,
    string? AttachmentName, string? PostedBy, bool Active, bool CanEdit);

public record TermAttendance(string? TermName, DateOnly? From, DateOnly? To, int Present, int Absent, int Late, int Leave, decimal? Percent);

public record PortalTimetable(string? SectionLabel, string? ClassTeacher, IReadOnlyList<DayOfWeek> Days, IReadOnlyList<PeriodView> Periods, IReadOnlyList<SlotView> Slots);

// ---- PRT-04 result trends
public record TrendPoint(Guid ExamId, string ExamName, DateOnly EndDate, decimal Percent, decimal? Gpa, decimal? SectionAverage);
public record SubjectTrend(string Subject, IReadOnlyList<decimal?> Percents, IReadOnlyList<decimal?> SectionAverages);
public record ResultTrend(IReadOnlyList<TrendPoint> Exams, IReadOnlyList<SubjectTrend> Subjects);

// ---- PRT-07 profile update requests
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

// ---- PRT-06 teacher home
public record TeacherTodo(string Kind, string Title, string? Detail, string Link, int Count);
public record TeacherSection(Guid SectionId, Guid CampusId, string Label, bool IsClassTeacher, IReadOnlyList<string> Subjects, int Students, bool? RegisterTaken);
public record TeacherHome(string Name, DateOnly Date, string? ClosedReason, MyDay Day, IReadOnlyList<TeacherTodo> Todos, IReadOnlyList<TeacherSection> Sections);

public record PortalOverview(Guid StudentId, string Name, string? NameBn, string AdmissionNo, string? ClassName, int? RollNo, string CampusName, bool HasPhoto,
    string? BloodGroup, string? House, AttendanceMark? Today, TermAttendance Term, int HomeworkPending, IReadOnlyList<SlotView> TodayClasses,
    PortalExam? NextExam, StudentResultSummary? LatestResult, IReadOnlyList<NoticeView> LatestNotices);
