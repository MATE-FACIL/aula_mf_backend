using AulaVirtual.Modules.Exams.Domain.Prospects;

namespace AulaVirtual.Modules.Exams.Application.Prospects;

public enum ProspectResultStatus
{
    Ok,
    NotFound,
    Conflict,
    Invalid,
    Unavailable,
    Unauthorized
}

public sealed record ProspectOutcome<T>(ProspectResultStatus Status, T? Value, string? Detail)
{
    public static ProspectOutcome<T> Unauthorized(string detail) => new(ProspectResultStatus.Unauthorized, default, detail);

    public static ProspectOutcome<T> Ok(T value) => new(ProspectResultStatus.Ok, value, null);
    public static ProspectOutcome<T> NotFound(string detail) => new(ProspectResultStatus.NotFound, default, detail);
    public static ProspectOutcome<T> Conflict(string detail) => new(ProspectResultStatus.Conflict, default, detail);
    public static ProspectOutcome<T> Invalid(string detail) => new(ProspectResultStatus.Invalid, default, detail);
    public static ProspectOutcome<T> Unavailable(string detail) => new(ProspectResultStatus.Unavailable, default, detail);
}

// ----- Parent: registration (SCRUM-48 prospects) -----

public sealed record GuardianInput(string? Name, string? Email, string? Dni, string? Phone);

public sealed record StudentInput(string? Name, string? Stage, int? Grade, string? SchoolType, string? SchoolName);

public sealed record RegistrationRequest(GuardianInput? Guardian, StudentInput? Student);

public sealed record RegistrationResult(Guid ProspectId, string AccessCode);

// ----- Student: exam session -----

/// <summary>Either the parent's email or the 6-character access code.</summary>
public sealed record SessionRequest(string? Email, string? AccessCode);

public sealed record SessionStudent(string Name, string Stage, string StageLabel, int Grade);

public sealed record SessionSchool(string Type, string TypeLabel, string Name);

/// <summary><c>ExamToken</c> also goes in the httpOnly cookie <c>pd_examen</c>; send it as Bearer when cookies do not reach the API.</summary>
public sealed record SessionResult(
    Guid AttemptId,
    SessionStudent Student,
    SessionSchool School,
    DateTimeOffset StartedAt,
    DateTimeOffset EndsAt,
    string ExamToken);

public sealed record SavedStudentEmail(bool Saved);

public sealed record MaterialView(string Kind, string? Text, string? Url);

/// <summary>What the student sees of a question: never the correct answer.</summary>
public sealed record AttemptQuestionView(
    Guid Id,
    int Number,
    string Level,
    string LevelLabel,
    string Statement,
    IReadOnlyList<string> Options,
    MaterialView Material,
    int? SelectedOption);

public sealed record AttemptView(
    Guid AttemptId,
    string Status,
    DateTimeOffset StartedAt,
    DateTimeOffset EndsAt,
    int Answered,
    int Total,
    IReadOnlyList<AttemptQuestionView> Questions);

public sealed record SavedAnswer(Guid QuestionId, int SelectedOption, int Answered, int Total);

public sealed record SubmitResult(bool Submitted);

// ----- Team: question bank (SCRUM-85) -----

/// <summary>The full question, correct answer included: only for the team.</summary>
public sealed record BankQuestionView(
    Guid Id,
    string Stage,
    int Grade,
    string SchoolType,
    string Level,
    string Statement,
    IReadOnlyList<string> Options,
    int CorrectOption,
    MaterialView Material);

public sealed record ImportRowError(int Row, string Message);

/// <summary>The group chosen before uploading: one file holds the questions of one group only (school type, stage, grade).</summary>
public sealed record ImportGroup(string Stage, int Grade, string SchoolType);

/// <summary>The preview of a bank file. <c>ImportId</c> is null when some row has errors: nothing is stored then.</summary>
public sealed record ImportPreview(
    Guid? ImportId,
    int Rows,
    IReadOnlyList<ImportRowError> Errors,
    IReadOnlyList<ProspectQuestionContent> Questions);

public sealed record PublishResult(int Published);

// ----- Team: prospects (SCRUM-86) and reports (SCRUM-87) -----

public sealed record ProspectFilter(string? Stage, string? Status, string? Search, int Page, int PageSize);

public sealed record UnreportedExam(Guid ProspectId, DateTimeOffset EndsAt);

/// <summary>Tells the background closing that an exam has started, so it knows when its time runs out.</summary>
public interface IExamClosingSignal
{
    void Notify();
}

public sealed record ProspectReportMeta(
    Guid ProspectId,
    DateTimeOffset GeneratedAt,
    DateTimeOffset? SentAt,
    string? SentTo,
    DateTimeOffset? ReleasedAt);

/// <summary>The stored PDF with the name it is downloaded under.</summary>
public sealed record ReportFile(byte[] Content, string FileName);

public sealed record ProspectListItem(
    Guid Id,
    string StudentName,
    string GuardianName,
    string GuardianEmail,
    string GuardianPhone,
    string Stage,
    string StageLabel,
    int Grade,
    string SchoolType,
    string SchoolName,
    string Status,
    DateTimeOffset CreatedAt,
    int? Score,
    string? Level,
    bool HasReport);

public sealed record ProspectPage(IReadOnlyList<ProspectListItem> Items, int Page, int PageSize, int Total);

public sealed record LevelResult(string Code, string Label, int Correct, int Total);

public sealed record AnswerReview(
    int Number,
    string Level,
    string LevelLabel,
    string Statement,
    IReadOnlyList<string> Options,
    int CorrectOption,
    int? Selected,
    bool IsCorrect);

public sealed record AttemptDetail(
    Guid AttemptId,
    string Status,
    DateTimeOffset StartedAt,
    DateTimeOffset EndsAt,
    DateTimeOffset? SubmittedAt,
    int? Score,
    string? Level,
    string? LevelLabel,
    IReadOnlyList<LevelResult> Levels,
    IReadOnlyList<AnswerReview> Answers);

/// <summary><c>PdfUrl</c> is the admin route that downloads the PDF («Abrir PDF» in the admin screen).</summary>
public sealed record ReportInfo(
    DateTimeOffset GeneratedAt,
    DateTimeOffset? SentAt,
    string? SentTo,
    DateTimeOffset? ReleasedAt,
    string PdfUrl);

public sealed record ProspectDetail(
    ProspectListItem Summary,
    string AccessCode,
    DateTimeOffset AccessCodeExpiresAt,
    AttemptDetail? Attempt,
    ReportInfo? Report);

// ----- Ports -----

public interface IProspectRepository
{
    void Add(Prospect prospect);
    void Add(ProspectQuestion question);
    void Add(ProspectAttempt attempt);
    void Add(ProspectAnswer answer);
    void Add(ProspectReport report);
    void Add(ProspectQuestionImport import);

    /// <summary>Tracked.</summary>
    Task<Prospect?> GetProspectAsync(Guid prospectId, CancellationToken cancellationToken);

    /// <summary>Tracked.</summary>
    Task<Prospect?> FindByAccessCodeAsync(string accessCode, CancellationToken cancellationToken);

    /// <summary>Tracked. The newest registration with that guardian email.</summary>
    Task<Prospect?> FindLatestByGuardianEmailAsync(string email, CancellationToken cancellationToken);

    Task<(IReadOnlyList<Prospect> Items, int Total)> SearchProspectsAsync(ProspectFilter filter, CancellationToken cancellationToken);

    Task<IReadOnlyList<ProspectAttempt>> GetAttemptsOfProspectsAsync(IReadOnlyCollection<Guid> prospectIds, CancellationToken cancellationToken);

    /// <summary>Tracked. A prospect has at most one attempt.</summary>
    Task<ProspectAttempt?> GetAttemptForProspectAsync(Guid prospectId, CancellationToken cancellationToken);

    /// <summary>Tracked.</summary>
    Task<ProspectAttempt?> GetAttemptAsync(Guid attemptId, CancellationToken cancellationToken);

    /// <summary>Tracked.</summary>
    Task<ProspectAnswer?> GetAnswerAsync(Guid attemptId, Guid questionId, CancellationToken cancellationToken);

    Task<IReadOnlyList<ProspectAnswer>> GetAnswersAsync(Guid attemptId, CancellationToken cancellationToken);

    Task<int> CountAnswersAsync(Guid attemptId, CancellationToken cancellationToken);

    /// <summary>Active questions that fit a prospect, in creation order.</summary>
    Task<IReadOnlyList<ProspectQuestion>> GetActiveBankAsync(string stage, int grade, string schoolType, CancellationToken cancellationToken);

    /// <summary>Some questions by id, archived included.</summary>
    Task<IReadOnlyList<ProspectQuestion>> GetQuestionsAsync(IReadOnlyCollection<Guid> questionIds, CancellationToken cancellationToken);

    Task<IReadOnlyList<ProspectQuestion>> GetBankAsync(string? stage, CancellationToken cancellationToken);

    /// <summary>Tracked.</summary>
    Task<ProspectQuestion?> GetBankQuestionAsync(Guid questionId, CancellationToken cancellationToken);

    /// <summary>Tracked.</summary>
    Task<ProspectQuestionImport?> GetImportAsync(Guid importId, CancellationToken cancellationToken);

    /// <summary>Tracked (includes the PDF bytes).</summary>
    Task<ProspectReport?> GetReportAsync(Guid prospectId, CancellationToken cancellationToken);

    /// <summary>Only the report's data, without the PDF bytes.</summary>
    Task<IReadOnlyList<ProspectReportMeta>> GetReportMetaAsync(IReadOnlyCollection<Guid> prospectIds, CancellationToken cancellationToken);

    /// <summary>
    /// Exams without a report whose time ends after <paramref name="since"/>, by end time. Those already over by
    /// <paramref name="endedBy"/> are included only when the student answered something.
    /// </summary>
    Task<IReadOnlyList<UnreportedExam>> GetUnreportedExamsAsync(DateTimeOffset since, DateTimeOffset endedBy, int take,
        CancellationToken cancellationToken);

    /// <summary>Prospects whose report the system generated since then and nobody has emailed yet, oldest first.</summary>
    Task<IReadOnlyList<Guid>> GetPendingReportMailAsync(DateTimeOffset since, int take, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>False when a unique key was taken or another request finished the exam first (the tracked changes are dropped).</summary>
    Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken);
}

/// <summary>One data row of the bank file. Cells are keyed by the normalized header.</summary>
public sealed record ImportedCells(int Number, IReadOnlyDictionary<string, string> Cells);

public sealed record ExcelImport(IReadOnlyList<string> Headers, IReadOnlyList<ImportedCells> Rows);

public interface IExcelImporter
{
    /// <summary>Reads the first sheet. Headers are normalized (lowercase, no accents, underscores).</summary>
    ExcelImport Read(Stream stream);
}

public sealed record ProspectReportLevel(string Code, string Label, int Correct, int Total);

public sealed record ProspectReportData(
    string GuardianName,
    string StudentName,
    string StageLabel,
    int Grade,
    string SchoolTypeLabel,
    string SchoolName,
    int Score,
    string LevelCode,
    string LevelLabel,
    IReadOnlyList<ProspectReportLevel> Levels,
    IReadOnlyList<AnswerReview> Review,
    DateTimeOffset GeneratedAt);

public interface IReportPdfGenerator
{
    byte[] Generate(ProspectReportData data);
}
