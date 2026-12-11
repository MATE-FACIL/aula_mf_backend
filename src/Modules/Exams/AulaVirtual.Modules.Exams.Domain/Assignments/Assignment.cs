namespace AulaVirtual.Modules.Exams.Domain.Assignments;

/// <summary>Limits and accepted files of the assignments (SCRUM-65): one place, so the API, the checks and the tests agree.</summary>
public static class AssignmentRules
{
    public const int MaxTitleLength = 150;
    public const int MaxInstructionsLength = 4000;
    public const int MaxTextLength = 5000;
    public const int MaxFeedbackLength = 2000;
    public const int MaxFileNameLength = 200;

    /// <summary>One file per delivery, up to 10 MB.</summary>
    public const long MaxFileBytes = 10L * 1024 * 1024;

    public const decimal MaxScore = 20m;

    /// <summary>PDF, image or ZIP. Browsers report a ZIP under either of the last two names.</summary>
    public static readonly IReadOnlySet<string> FileTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "application/pdf",
        "image/png",
        "image/jpeg",
        "image/webp",
        "application/zip",
        "application/x-zip-compressed"
    };

    public static bool IsAllowedType(string? contentType) =>
        !string.IsNullOrWhiteSpace(contentType) && FileTypes.Contains(contentType.Trim());

    /// <summary>The name a student sees: no folders, no control characters, never longer than the limit.</summary>
    public static string CleanFileName(string? name)
    {
        var text = (name ?? string.Empty).Replace('\\', '/');
        text = text[(text.LastIndexOf('/') + 1)..];
        text = new string(text.Where(character => !char.IsControl(character)).ToArray()).Trim();
        if (text.Length > MaxFileNameLength) text = text[..MaxFileNameLength];
        return text.Length == 0 ? "entrega" : text;
    }
}

/// <summary>What the submission can do at a given moment: the rule, decided from the server's clock.</summary>
public enum SubmissionGate
{
    /// <summary>First delivery, on time or late (a late one is flagged, never refused).</summary>
    First,

    /// <summary>A new version, before the deadline and before it is graded.</summary>
    Resubmit,

    /// <summary>The teacher already graded it: it is closed.</summary>
    Graded,

    /// <summary>The deadline passed and there is already a delivery: it cannot change.</summary>
    Closed
}

/// <summary>
/// A task for a group (SCRUM-65): the teacher publishes it with a deadline; a draft is invisible to students.
/// The deadline does not forbid a first delivery: a late one is accepted and flagged.
/// </summary>
public sealed class Assignment
{
    private Assignment()
    {
    }

    public Guid Id { get; private set; }
    public Guid OfferingId { get; private set; }
    public Guid CourseId { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Instructions { get; private set; } = string.Empty;
    public DateTimeOffset DueAt { get; private set; }
    public bool IsPublished { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? UpdatedAt { get; private set; }

    public static Assignment Create(Guid id, Guid offeringId, Guid courseId, Guid createdByUserId, string? title, string? instructions,
        DateTimeOffset dueAt, bool isPublished, DateTimeOffset now)
    {
        if (id == Guid.Empty || offeringId == Guid.Empty || courseId == Guid.Empty || createdByUserId == Guid.Empty)
            throw new ArgumentException("Identifiers are required.");
        var assignment = new Assignment
        {
            Id = id, OfferingId = offeringId, CourseId = courseId, CreatedByUserId = createdByUserId, CreatedAt = now
        };
        assignment.Apply(title, instructions, dueAt, isPublished);
        return assignment;
    }

    public void Update(string? title, string? instructions, DateTimeOffset dueAt, bool isPublished, DateTimeOffset now)
    {
        Apply(title, instructions, dueAt, isPublished);
        UpdatedAt = now;
    }

    public bool IsPastDue(DateTimeOffset now) => now > DueAt;

    /// <summary>What may be done with the student's submission (<paramref name="existing"/> is null before the first one).</summary>
    public SubmissionGate GateFor(AssignmentSubmission? existing, DateTimeOffset now)
    {
        if (existing is null) return SubmissionGate.First;
        if (existing.IsGraded) return SubmissionGate.Graded;
        return IsPastDue(now) ? SubmissionGate.Closed : SubmissionGate.Resubmit;
    }

    private void Apply(string? title, string? instructions, DateTimeOffset dueAt, bool isPublished)
    {
        var trimmed = title?.Trim();
        if (string.IsNullOrEmpty(trimmed)) throw new ArgumentException("El título es obligatorio.", nameof(title));
        if (trimmed.Length > AssignmentRules.MaxTitleLength)
            throw new ArgumentException($"El título admite como máximo {AssignmentRules.MaxTitleLength} caracteres.", nameof(title));
        var text = instructions?.Trim() ?? string.Empty;
        if (text.Length > AssignmentRules.MaxInstructionsLength)
            throw new ArgumentException($"Las instrucciones admiten como máximo {AssignmentRules.MaxInstructionsLength} caracteres.", nameof(instructions));
        if (dueAt == default) throw new ArgumentException("La fecha límite es obligatoria.", nameof(dueAt));
        Title = trimmed;
        Instructions = text;
        DueAt = dueAt;
        IsPublished = isPublished;
    }
}

/// <summary>What a student hands in: text, one file, or both (at least one). The file fields come from storage, never from the client.</summary>
public sealed record SubmissionContent(string? Text, Guid? FileId, string? FileName, string? FileContentType, long? FileSize);

/// <summary>
/// A student's delivery of an assignment: one per student (unique), always the LATEST version; every version stays in
/// <see cref="AssignmentSubmissionVersion"/>. Once the teacher grades it, it is closed.
/// </summary>
public sealed class AssignmentSubmission
{
    private AssignmentSubmission()
    {
    }

    public Guid Id { get; private set; }
    public Guid AssignmentId { get; private set; }
    public Guid StudentUserId { get; private set; }
    public int Version { get; private set; }
    public string? Text { get; private set; }
    public Guid? FileId { get; private set; }
    public string? FileName { get; private set; }
    public string? FileContentType { get; private set; }
    public long? FileSize { get; private set; }
    public DateTimeOffset FirstSubmittedAt { get; private set; }
    public DateTimeOffset SubmittedAt { get; private set; }

    /// <summary>The latest version arrived after the deadline.</summary>
    public bool IsLate { get; private set; }

    /// <summary>Out of 20, one decimal; null until the teacher grades it.</summary>
    public decimal? Score { get; private set; }

    public string? Feedback { get; private set; }
    public DateTimeOffset? GradedAt { get; private set; }
    public Guid? GradedByUserId { get; private set; }

    public bool IsGraded => GradedAt is not null;

    public static AssignmentSubmission Start(Guid id, Assignment assignment, Guid studentUserId, SubmissionContent content, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        if (id == Guid.Empty || studentUserId == Guid.Empty) throw new ArgumentException("Identifiers are required.");
        var submission = new AssignmentSubmission
        {
            Id = id, AssignmentId = assignment.Id, StudentUserId = studentUserId, FirstSubmittedAt = Truncate(now)
        };
        submission.Apply(assignment, content, now);
        return submission;
    }

    /// <summary>Replaces the delivery with a new version. Callers check <see cref="Assignment.GateFor"/> first; this is the last line.</summary>
    public void Resubmit(Assignment assignment, SubmissionContent content, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        if (assignment.GateFor(this, now) != SubmissionGate.Resubmit)
            throw new InvalidOperationException("Esta entrega ya no se puede cambiar.");
        Apply(assignment, content, now);
    }

    public void Grade(decimal? score, string? feedback, Guid gradedByUserId, DateTimeOffset now)
    {
        if (gradedByUserId == Guid.Empty) throw new ArgumentException("Identifiers are required.", nameof(gradedByUserId));
        if (score is null or < 0 or > AssignmentRules.MaxScore)
            throw new ArgumentException($"La nota va de 0 a {AssignmentRules.MaxScore:0}.", nameof(score));
        var comment = feedback?.Trim();
        if (comment is { Length: > AssignmentRules.MaxFeedbackLength })
            throw new ArgumentException($"El comentario admite como máximo {AssignmentRules.MaxFeedbackLength} caracteres.", nameof(feedback));
        Score = Math.Round(score.Value, 1, MidpointRounding.AwayFromZero);
        Feedback = string.IsNullOrEmpty(comment) ? null : comment;
        GradedAt = Truncate(now);
        GradedByUserId = gradedByUserId;
    }

    /// <summary>The current content as a history entry.</summary>
    public AssignmentSubmissionVersion ToVersion(Guid id) =>
        AssignmentSubmissionVersion.Record(id, this);

    private void Apply(Assignment assignment, SubmissionContent content, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(content);
        var text = content.Text?.Trim();
        if (string.IsNullOrEmpty(text)) text = null;
        if (text is { Length: > AssignmentRules.MaxTextLength })
            throw new ArgumentException($"El texto admite como máximo {AssignmentRules.MaxTextLength} caracteres.", nameof(content));
        var hasFile = content.FileId is not null;
        if (hasFile && (content.FileId == Guid.Empty || content.FileSize is null or <= 0 || string.IsNullOrWhiteSpace(content.FileContentType)))
            throw new ArgumentException("El archivo no es válido.", nameof(content));
        if (hasFile && content.FileSize > AssignmentRules.MaxFileBytes)
            throw new ArgumentException("El archivo supera el tamaño máximo.", nameof(content));
        if (hasFile && !AssignmentRules.IsAllowedType(content.FileContentType))
            throw new ArgumentException("El tipo de archivo no está permitido.", nameof(content));
        if (text is null && !hasFile) throw new ArgumentException("Escribe una respuesta o adjunta un archivo.", nameof(content));

        Version++;
        Text = text;
        FileId = content.FileId;
        FileName = hasFile ? AssignmentRules.CleanFileName(content.FileName) : null;
        FileContentType = hasFile ? content.FileContentType!.Trim() : null;
        FileSize = hasFile ? content.FileSize : null;
        SubmittedAt = Truncate(now);
        IsLate = now > assignment.DueAt;
    }

    // PostgreSQL keeps microseconds: truncating here makes what we return now identical to what a reload returns.
    private static DateTimeOffset Truncate(DateTimeOffset value) => new(value.UtcTicks - value.UtcTicks % 10, TimeSpan.Zero);
}

/// <summary>One version of a delivery, kept so a replaced answer or file is never lost.</summary>
public sealed class AssignmentSubmissionVersion
{
    private AssignmentSubmissionVersion()
    {
    }

    public Guid Id { get; private set; }
    public Guid SubmissionId { get; private set; }
    public int Version { get; private set; }
    public string? Text { get; private set; }
    public Guid? FileId { get; private set; }
    public string? FileName { get; private set; }
    public string? FileContentType { get; private set; }
    public long? FileSize { get; private set; }
    public DateTimeOffset SubmittedAt { get; private set; }
    public bool IsLate { get; private set; }

    internal static AssignmentSubmissionVersion Record(Guid id, AssignmentSubmission submission) => new()
    {
        Id = id,
        SubmissionId = submission.Id,
        Version = submission.Version,
        Text = submission.Text,
        FileId = submission.FileId,
        FileName = submission.FileName,
        FileContentType = submission.FileContentType,
        FileSize = submission.FileSize,
        SubmittedAt = submission.SubmittedAt,
        IsLate = submission.IsLate
    };
}
