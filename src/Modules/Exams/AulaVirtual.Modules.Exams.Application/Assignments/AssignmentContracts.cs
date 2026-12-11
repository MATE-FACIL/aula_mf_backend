using AulaVirtual.Modules.Exams.Domain.Assignments;

namespace AulaVirtual.Modules.Exams.Application.Assignments;

// ─── What the teacher sends ────────────────────────────────────────────

public sealed record AssignmentInput(string? Title, string? Instructions, DateTimeOffset? DueAt, bool IsPublished);

/// <summary>The teacher's grade for a delivery: out of 20, with an optional comment.</summary>
public sealed record GradeInput(decimal? Score, string? Feedback);

// ─── What the student sends ────────────────────────────────────────────

/// <summary>Asks for a short-lived grant to upload one file straight to storage.</summary>
public sealed record UploadInput(string? ContentType, long? Size);

/// <summary>A delivery: text, a file already uploaded with a grant (its id and name), or both.</summary>
public sealed record SubmitInput(string? Text, Guid? FileId, string? FileName);

// ─── Views ─────────────────────────────────────────────────────────────

public sealed record AssignmentView(
    Guid Id,
    Guid OfferingId,
    Guid CourseId,
    string Title,
    string Instructions,
    DateTimeOffset DueAt,
    bool IsPublished,
    int Submitted,
    int Graded,
    int Enrolled);

/// <summary>
/// A delivered file. <paramref name="FileId"/> lets the student send it back to keep it when only the text changes (it is not a
/// credential: reading it needs a signed link, and the key it lives under includes the student). <paramref name="Url"/> is a
/// signed download link that expires (null when storage is unavailable).
/// </summary>
public sealed record SubmissionFileView(Guid FileId, string Name, string ContentType, long Size, string? Url);

public sealed record SubmissionVersionView(int Version, string? Text, SubmissionFileView? File, DateTimeOffset SubmittedAt, bool IsLate);

/// <summary>The delivery as the student and the teacher see it; <paramref name="Score"/> is out of 20.</summary>
public sealed record SubmissionView(
    int Version,
    string? Text,
    SubmissionFileView? File,
    DateTimeOffset FirstSubmittedAt,
    DateTimeOffset SubmittedAt,
    bool IsLate,
    decimal? Score,
    string? Feedback,
    DateTimeOffset? GradedAt);

/// <summary><paramref name="Status"/>: not_submitted, submitted or graded.</summary>
public sealed record TeacherSubmissionRow(
    Guid StudentUserId,
    string FullName,
    string Status,
    DateTimeOffset? SubmittedAt,
    bool IsLate,
    decimal? Score,
    string? FileName);

public sealed record TeacherSubmissionsView(AssignmentView Assignment, decimal? AverageScore, IReadOnlyList<TeacherSubmissionRow> Students);

public sealed record TeacherSubmissionDetailView(Guid StudentUserId, string FullName, SubmissionView Submission, IReadOnlyList<SubmissionVersionView> Versions);

/// <summary>
/// <paramref name="Status"/>: pending (not delivered, on time), overdue (not delivered, deadline passed: a late delivery is
/// still accepted), submitted or graded. <paramref name="Score"/> is out of 20.
/// </summary>
public sealed record StudentAssignmentView(
    Guid Id,
    string Title,
    string CourseTitle,
    string OfferingName,
    DateTimeOffset DueAt,
    string Status,
    bool IsLate,
    decimal? Score);

public sealed record StudentAssignmentDetailView(
    Guid Id,
    string Title,
    string Instructions,
    string CourseTitle,
    string OfferingName,
    DateTimeOffset DueAt,
    string Status,
    bool CanSubmit,
    string? Notice,
    SubmissionView? Submission);

public sealed record UploadGrantView(
    Guid FileId,
    string Url,
    string Method,
    IReadOnlyDictionary<string, string> Headers,
    DateTimeOffset ExpiresAt,
    long MaxBytes);

// ─── Results and persistence ───────────────────────────────────────────

public enum AssignmentResultStatus
{
    Ok,
    NotFound,
    Invalid,
    Conflict,
    Unavailable
}

public sealed record AssignmentOutcome<T>(AssignmentResultStatus Status, T? Value, string? Detail)
{
    public static AssignmentOutcome<T> Ok(T value) => new(AssignmentResultStatus.Ok, value, null);
    public static AssignmentOutcome<T> NotFound(string detail) => new(AssignmentResultStatus.NotFound, default, detail);
    public static AssignmentOutcome<T> Invalid(string detail) => new(AssignmentResultStatus.Invalid, default, detail);
    public static AssignmentOutcome<T> Conflict(string detail) => new(AssignmentResultStatus.Conflict, default, detail);
    public static AssignmentOutcome<T> Unavailable(string detail) => new(AssignmentResultStatus.Unavailable, default, detail);
}

public sealed record AssignmentCounts(int Submitted, int Graded);

public interface IAssignmentRepository
{
    /// <summary>Tracked.</summary>
    Task<Assignment?> GetAsync(Guid assignmentId, CancellationToken cancellationToken);

    Task<IReadOnlyList<Assignment>> ListByOfferingAsync(Guid offeringId, CancellationToken cancellationToken);

    /// <summary>Published assignments of the groups, deadline first.</summary>
    Task<IReadOnlyList<Assignment>> ListPublishedAsync(IReadOnlyCollection<Guid> offeringIds, CancellationToken cancellationToken);

    /// <summary>Deliveries and graded deliveries per assignment, in one grouped query.</summary>
    Task<IReadOnlyDictionary<Guid, AssignmentCounts>> CountAsync(IReadOnlyCollection<Guid> assignmentIds, CancellationToken cancellationToken);

    /// <summary>Read-only, every delivery of the assignment.</summary>
    Task<IReadOnlyList<AssignmentSubmission>> GetSubmissionsAsync(Guid assignmentId, CancellationToken cancellationToken);

    /// <summary>Read-only: the student's deliveries for these assignments, in one query.</summary>
    Task<IReadOnlyList<AssignmentSubmission>> GetSubmissionsOfStudentAsync(Guid studentUserId, IReadOnlyCollection<Guid> assignmentIds,
        CancellationToken cancellationToken);

    /// <summary>Tracked.</summary>
    Task<AssignmentSubmission?> GetSubmissionAsync(Guid assignmentId, Guid studentUserId, CancellationToken cancellationToken);

    Task<IReadOnlyList<AssignmentSubmissionVersion>> GetVersionsAsync(Guid submissionId, CancellationToken cancellationToken);

    Task<bool> AnySubmissionAsync(Guid assignmentId, CancellationToken cancellationToken);

    void Add(Assignment assignment);

    void Add(AssignmentSubmission submission);

    void Add(AssignmentSubmissionVersion version);

    void Remove(Assignment assignment);

    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>Saves; false (and nothing saved) when a unique rule rejected it: the same delivery sent twice at once.</summary>
    Task<bool> TrySaveAsync(CancellationToken cancellationToken);
}
