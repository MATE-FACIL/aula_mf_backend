using System.Security.Cryptography;

namespace AulaVirtual.Modules.Exams.Domain.Prospects;

// Prospective students (SCRUM-47 to SCRUM-87): people who take the entry test without an account, registered by a
// parent. Kept apart from users and from the enrolled students' diagnostic (SCRUM-48), which keeps its own tables.

public static class ProspectStages
{
    public const string Primary = "primary";
    public const string Secondary = "secondary";
    public static readonly IReadOnlyList<string> All = [Primary, Secondary];

    public static string? Parse(string? code) => All.FirstOrDefault(stage => stage == code?.Trim().ToLowerInvariant());

    /// <summary>Primary goes from 1st to 6th grade, secondary from 1st to 5th.</summary>
    public static int MaxGrade(string stage) => stage == Primary ? 6 : 5;
}

public static class ProspectSchoolTypes
{
    public const string Private = "private";
    public const string National = "national";
    public static readonly IReadOnlyList<string> All = [Private, National];

    public static string? Parse(string? code) => All.FirstOrDefault(type => type == code?.Trim().ToLowerInvariant());
}

public static class ProspectLevels
{
    /// <summary>In path order.</summary>
    public static readonly IReadOnlyList<string> All = ["prebasic", "basic", "intermediate", "advanced"];

    public static string? Parse(string? code) => All.FirstOrDefault(level => level == code?.Trim().ToLowerInvariant());
}

public static class ProspectStatuses
{
    public const string Registered = "registered";
    public const string InTest = "in_test";
    public const string WithResult = "with_result";
    public const string ReportGenerated = "report_generated";
    public const string ReportSent = "report_sent";
    public const string Enrolled = "enrolled";
    public static readonly IReadOnlyList<string> All = [Registered, InTest, WithResult, ReportGenerated, ReportSent, Enrolled];
}

public static class ProspectMaterialKinds
{
    public const string None = "none";
    public const string Text = "text";
    public const string Chart = "chart";
    public const string Image = "image";
    public const string Video = "video";
    public static readonly IReadOnlyList<string> All = [None, Text, Chart, Image, Video];

    public static string? Parse(string? code) => All.FirstOrDefault(kind => kind == code?.Trim().ToLowerInvariant());
}

public static class ProspectRules
{
    public const int QuestionsPerLevel = 5;
    public const int OptionsPerQuestion = 4;
    public const int PointsPerQuestion = 5;
    public static readonly TimeSpan TestDuration = TimeSpan.FromHours(1);
    public static int TotalQuestions => ProspectLevels.All.Count * QuestionsPerLevel;
}

/// <summary>A level's line of the result: how many of its questions were right.</summary>
public sealed record ProspectLevelCount(string Level, int Correct, int Total);

public sealed record ProspectScore(int Points, string Level, IReadOnlyList<ProspectLevelCount> Levels);

public static class ProspectScoring
{
    /// <summary>0-25 prebásico, 26-50 básico, 51-75 intermedio, 76-100 avanzado.</summary>
    public static string LevelForScore(int points) =>
        points <= 25 ? "prebasic" : points <= 50 ? "basic" : points <= 75 ? "intermediate" : "advanced";

    /// <summary>Each correct answer is worth 5 points; unanswered questions count as wrong.</summary>
    public static ProspectScore Score(IReadOnlyList<(string Level, bool IsCorrect)> items)
    {
        var levels = ProspectLevels.All
            .Select(level =>
            {
                var own = items.Where(item => item.Level == level).ToArray();
                return new ProspectLevelCount(level, own.Count(item => item.IsCorrect), own.Length);
            })
            .Where(line => line.Total > 0)
            .ToArray();
        var points = items.Count(item => item.IsCorrect) * ProspectRules.PointsPerQuestion;
        return new ProspectScore(points, LevelForScore(points), levels);
    }
}

public static class ProspectAccessCodes
{
    public const int Length = 6;

    // Without the easily confused characters (0/O, 1/I).
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string Generate()
    {
        var chars = new char[Length];
        for (var index = 0; index < Length; index++)
            chars[index] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        return new string(chars);
    }

    public static string Normalize(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

    public static bool IsWellFormed(string? code) =>
        code is { Length: Length } && code.All(character => Alphabet.Contains(character));
}

/// <summary>Validation shared by the prospect entities. Messages are shown to the families and the team.</summary>
public static class ProspectInput
{
    public static string Required(string? value, string field, int maxLength)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)) throw new ArgumentException($"Falta {field}.");
        if (trimmed.Length > maxLength) throw new ArgumentException($"Revisa {field}: admite como máximo {maxLength} caracteres.");
        return trimmed;
    }

    public static string Email(string? value, string who = "del padre")
    {
        var trimmed = (value ?? string.Empty).Trim().ToLowerInvariant();
        var at = trimmed.IndexOf('@');
        var valid = trimmed.Length is > 3 and <= 200 && !trimmed.Any(char.IsWhiteSpace) && at > 0 && at == trimmed.LastIndexOf('@')
                    && trimmed[(at + 1)..] is { Length: > 2 } domain && domain.Contains('.') && !domain.StartsWith('.') && !domain.EndsWith('.');
        if (!valid) throw new ArgumentException($"Revisa el correo {who}: no parece una dirección válida.");
        return trimmed;
    }

    public static string Dni(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length != 8 || !trimmed.All(char.IsAsciiDigit))
            throw new ArgumentException("Revisa el DNI del padre: tiene 8 dígitos.");
        return trimmed;
    }

    /// <summary>Phone of the parent: 7 to 15 digits, optional leading «+»; spaces and dashes are removed.</summary>
    public static string Phone(string? value)
    {
        var digits = new string((value ?? string.Empty).Where(c => c is not (' ' or '-')).ToArray());
        var body = digits.StartsWith('+') ? digits[1..] : digits;
        if (body.Length is < 7 or > 15 || !body.All(char.IsAsciiDigit))
            throw new ArgumentException("Revisa el teléfono del padre: debe tener entre 7 y 15 números.");
        return digits;
    }

    public static string Link(string? value)
    {
        var trimmed = Required(value, "el enlace del material", 2000);
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new ArgumentException("Revisa el enlace del material: debe empezar por https://.");
        return trimmed;
    }
}

public sealed class Prospect
{
    private Prospect()
    {
    }

    public Guid Id { get; private set; }
    public string GuardianName { get; private set; } = string.Empty;
    public string GuardianEmail { get; private set; } = string.Empty;
    public string GuardianDni { get; private set; } = string.Empty;
    public string GuardianPhone { get; private set; } = string.Empty;
    public string StudentName { get; private set; } = string.Empty;
    public string Stage { get; private set; } = string.Empty;
    public int Grade { get; private set; }
    public string SchoolType { get; private set; } = string.Empty;
    public string SchoolName { get; private set; } = string.Empty;
    public string Status { get; private set; } = ProspectStatuses.Registered;
    public string AccessCode { get; private set; } = string.Empty;
    public DateTimeOffset AccessCodeExpiresAt { get; private set; }
    /// <summary>The student's own email, given at 13 years or older. Optional; no account is created with it.</summary>
    public string? StudentEmail { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? UpdatedAt { get; private set; }

    /// <summary>Registers the prospect. The access code is valid for one month. Does not start the test.</summary>
    public static Prospect Register(Guid id, string? guardianName, string? guardianEmail, string? guardianDni, string? guardianPhone, string? studentName,
        string? stage, int grade, string? schoolType, string? schoolName, string accessCode, DateTimeOffset now)
    {
        if (id == Guid.Empty) throw new ArgumentException("Falta un identificador.");
        var parsedStage = ProspectStages.Parse(stage) ?? throw new ArgumentException("Elige primaria o secundaria.");
        if (grade < 1 || grade > ProspectStages.MaxGrade(parsedStage))
            throw new ArgumentException(parsedStage == ProspectStages.Primary
                ? "El grado de primaria va de 1 a 6."
                : "El grado de secundaria va de 1 a 5.");
        var parsedSchoolType = ProspectSchoolTypes.Parse(schoolType) ?? throw new ArgumentException("Elige colegio particular o nacional.");
        if (!ProspectAccessCodes.IsWellFormed(accessCode)) throw new ArgumentException("El código de acceso no es válido.");

        return new Prospect
        {
            Id = id,
            GuardianName = ProspectInput.Required(guardianName, "el nombre del padre", 150),
            GuardianEmail = ProspectInput.Email(guardianEmail),
            GuardianDni = ProspectInput.Dni(guardianDni),
            GuardianPhone = ProspectInput.Phone(guardianPhone),
            StudentName = ProspectInput.Required(studentName, "el nombre del alumno", 150),
            Stage = parsedStage,
            Grade = grade,
            SchoolType = parsedSchoolType,
            SchoolName = ProspectInput.Required(schoolName, "el nombre del colegio", 200),
            Status = ProspectStatuses.Registered,
            AccessCode = accessCode,
            AccessCodeExpiresAt = now.AddMonths(1),
            CreatedAt = now
        };
    }

    public void SetStudentEmail(string? email, DateTimeOffset now)
    {
        StudentEmail = ProspectInput.Email(email, "del alumno");
        UpdatedAt = now;
    }

    public void MoveTo(string status, DateTimeOffset now)
    {
        if (!ProspectStatuses.All.Contains(status)) throw new ArgumentException("Estado desconocido.");
        Status = status;
        UpdatedAt = now;
    }
}

public sealed record ProspectQuestionContent(
    string? Stage,
    int Grade,
    string? SchoolType,
    string? Level,
    string? Statement,
    IReadOnlyList<string>? Options,
    int CorrectOption,
    string? MaterialKind,
    string? MaterialText,
    string? MaterialUrl);

/// <summary>A question of the prospects' test (SCRUM-85). Kept apart from the enrolled students' bank.</summary>
public sealed class ProspectQuestion
{
    public const int MaxStatementLength = 1000;
    public const int MaxOptionLength = 300;
    public const int MaxMaterialTextLength = 2000;

    private ProspectQuestion()
    {
    }

    public Guid Id { get; private set; }
    public string Stage { get; private set; } = string.Empty;
    public int Grade { get; private set; }
    public string SchoolType { get; private set; } = string.Empty;
    public string Level { get; private set; } = string.Empty;
    public string Statement { get; private set; } = string.Empty;
    public string[] Options { get; private set; } = [];
    public int CorrectOption { get; private set; }
    public string MaterialKind { get; private set; } = ProspectMaterialKinds.None;
    public string? MaterialText { get; private set; }
    public string? MaterialUrl { get; private set; }
    public bool IsArchived { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? UpdatedAt { get; private set; }

    /// <summary>Throws ArgumentException when the content is not a valid question.</summary>
    public static void Validate(ProspectQuestionContent content) => new ProspectQuestion().Apply(content);

    public static ProspectQuestion Create(Guid id, ProspectQuestionContent content, DateTimeOffset now)
    {
        if (id == Guid.Empty) throw new ArgumentException("Falta un identificador.");
        var question = new ProspectQuestion { Id = id, CreatedAt = now };
        question.Apply(content);
        return question;
    }

    public void Replace(ProspectQuestionContent content, DateTimeOffset now)
    {
        Apply(content);
        UpdatedAt = now;
    }

    private void Apply(ProspectQuestionContent content)
    {
        var stage = ProspectStages.Parse(content.Stage) ?? throw new ArgumentException("La etapa es «primary» o «secondary».");
        if (content.Grade < 1 || content.Grade > ProspectStages.MaxGrade(stage))
            throw new ArgumentException("El grado no corresponde a la etapa.");
        var schoolType = ProspectSchoolTypes.Parse(content.SchoolType) ?? throw new ArgumentException("El tipo de colegio es «private» o «national».");
        var level = ProspectLevels.Parse(content.Level) ?? throw new ArgumentException("El nivel es «prebasic», «basic», «intermediate» o «advanced».");
        var statement = ProspectInput.Required(content.Statement, "el enunciado", MaxStatementLength);

        var rawOptions = content.Options ?? [];
        if (rawOptions.Count != ProspectRules.OptionsPerQuestion)
            throw new ArgumentException("Cada pregunta tiene 4 alternativas.");
        var options = rawOptions
            .Select((text, index) => ProspectInput.Required(text, $"la alternativa {(char)('A' + index)}", MaxOptionLength))
            .ToArray();
        if (content.CorrectOption < 0 || content.CorrectOption >= ProspectRules.OptionsPerQuestion)
            throw new ArgumentException("La respuesta correcta es una de las 4 alternativas (A a D).");

        var kind = string.IsNullOrWhiteSpace(content.MaterialKind)
            ? ProspectMaterialKinds.None
            : ProspectMaterialKinds.Parse(content.MaterialKind) ?? throw new ArgumentException("El material es «none», «text», «chart», «image» o «video».");
        string? text = null;
        string? url = null;
        switch (kind)
        {
            case ProspectMaterialKinds.None:
                break;
            case ProspectMaterialKinds.Text:
                text = ProspectInput.Required(content.MaterialText, "el texto del material", MaxMaterialTextLength);
                break;
            default:
                url = ProspectInput.Link(content.MaterialUrl);
                break;
        }

        Stage = stage;
        Grade = content.Grade;
        SchoolType = schoolType;
        Level = level;
        Statement = statement;
        Options = options;
        CorrectOption = content.CorrectOption;
        MaterialKind = kind;
        MaterialText = text;
        MaterialUrl = url;
        IsArchived = false;
    }
}

public sealed class ProspectAttempt
{
    public const string InProgress = "in_progress";
    public const string Submitted = "submitted";

    private ProspectAttempt()
    {
    }

    public Guid Id { get; private set; }
    public Guid ProspectId { get; private set; }
    public string Status { get; private set; } = InProgress;
    /// <summary>The questions of this attempt, in the order they are asked.</summary>
    public Guid[] QuestionIds { get; private set; } = [];
    /// <summary>The level of each question, in the same order as <see cref="QuestionIds"/>.</summary>
    public string[] QuestionLevels { get; private set; } = [];
    public DateTimeOffset StartedAt { get; private set; }
    public DateTimeOffset EndsAt { get; private set; }
    public DateTimeOffset? SubmittedAt { get; private set; }
    public int? Score { get; private set; }
    public string? Level { get; private set; }

    public bool IsOpen => Status == InProgress;

    public bool IsExpired(DateTimeOffset now) => now >= EndsAt;

    public static ProspectAttempt Start(Guid id, Guid prospectId, IReadOnlyList<(Guid QuestionId, string Level)> questions, DateTimeOffset now)
    {
        if (id == Guid.Empty || prospectId == Guid.Empty) throw new ArgumentException("Faltan identificadores.");
        if (questions.Count != ProspectRules.TotalQuestions)
            throw new ArgumentException($"El examen tiene {ProspectRules.TotalQuestions} preguntas.");
        if (questions.Select(question => question.QuestionId).Distinct().Count() != questions.Count)
            throw new ArgumentException("Las preguntas no pueden repetirse.");
        return new ProspectAttempt
        {
            Id = id,
            ProspectId = prospectId,
            Status = InProgress,
            QuestionIds = questions.Select(question => question.QuestionId).ToArray(),
            QuestionLevels = questions.Select(question => question.Level).ToArray(),
            StartedAt = now,
            EndsAt = now + ProspectRules.TestDuration
        };
    }

    public void Submit(ProspectScore score, DateTimeOffset now)
    {
        if (!IsOpen) throw new InvalidOperationException("El examen ya fue enviado.");
        Status = Submitted;
        SubmittedAt = now;
        Score = score.Points;
        Level = score.Level;
    }
}

public sealed class ProspectAnswer
{
    private ProspectAnswer()
    {
    }

    public Guid Id { get; private set; }
    public Guid AttemptId { get; private set; }
    public Guid QuestionId { get; private set; }
    public string Level { get; private set; } = string.Empty;
    public int SelectedOption { get; private set; }
    public bool IsCorrect { get; private set; }
    public DateTimeOffset AnsweredAt { get; private set; }
    public DateTimeOffset? UpdatedAt { get; private set; }

    public static ProspectAnswer Record(Guid id, ProspectAttempt attempt, Guid questionId, int selectedOption, bool isCorrect, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (id == Guid.Empty) throw new ArgumentException("Falta un identificador.");
        if (!attempt.IsOpen) throw new InvalidOperationException("El examen ya fue enviado.");
        var index = Array.IndexOf(attempt.QuestionIds, questionId);
        if (index < 0) throw new ArgumentException("La pregunta no pertenece a este examen.");
        ValidateOption(selectedOption);
        return new ProspectAnswer
        {
            Id = id,
            AttemptId = attempt.Id,
            QuestionId = questionId,
            Level = attempt.QuestionLevels[index],
            SelectedOption = selectedOption,
            IsCorrect = isCorrect,
            AnsweredAt = now
        };
    }

    public void Change(int selectedOption, bool isCorrect, DateTimeOffset now)
    {
        ValidateOption(selectedOption);
        SelectedOption = selectedOption;
        IsCorrect = isCorrect;
        UpdatedAt = now;
    }

    private static void ValidateOption(int option)
    {
        if (option < 0 || option >= ProspectRules.OptionsPerQuestion) throw new ArgumentException("Elige una de las cuatro opciones.");
    }
}

/// <summary>The PDF of a prospect's result (SCRUM-87). One per prospect; regenerating replaces it.</summary>
public sealed class ProspectReport
{
    private ProspectReport()
    {
    }

    public Guid Id { get; private set; }
    public Guid ProspectId { get; private set; }
    public Guid AttemptId { get; private set; }
    public byte[] Content { get; private set; } = [];
    public DateTimeOffset GeneratedAt { get; private set; }
    public Guid GeneratedByUserId { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }
    public Guid? SentByUserId { get; private set; }
    public string? SentTo { get; private set; }
    /// <summary>When the result was published in the parent's portal (a step separate from the email).</summary>
    public DateTimeOffset? ReleasedAt { get; private set; }
    public Guid? ReleasedByUserId { get; private set; }

    public void Release(Guid userId, DateTimeOffset now)
    {
        if (userId == Guid.Empty) throw new ArgumentException("Falta el usuario.");
        ReleasedAt = now;
        ReleasedByUserId = userId;
    }

    public static ProspectReport Create(Guid id, Guid prospectId, Guid attemptId, byte[] content, Guid userId, DateTimeOffset now)
    {
        if (id == Guid.Empty || prospectId == Guid.Empty || attemptId == Guid.Empty) throw new ArgumentException("Faltan identificadores.");
        return new ProspectReport
        {
            Id = id,
            ProspectId = prospectId,
            AttemptId = attemptId,
            Content = content,
            GeneratedAt = now,
            GeneratedByUserId = userId
        };
    }

    public void Regenerate(Guid attemptId, byte[] content, Guid userId, DateTimeOffset now)
    {
        AttemptId = attemptId;
        Content = content;
        GeneratedAt = now;
        GeneratedByUserId = userId;
    }

    /// <summary>The last sending: who sent it (Guid.Empty = automatic) and to which address.</summary>
    public void MarkSent(Guid userId, string toEmail, DateTimeOffset now)
    {
        SentAt = now;
        SentByUserId = userId;
        SentTo = toEmail;
    }
}

/// <summary>A validated bank file waiting to be published (SCRUM-85: preview before publishing).</summary>
public sealed class ProspectQuestionImport
{
    public const string Preview = "preview";
    public const string Published = "published";

    private ProspectQuestionImport()
    {
    }

    public Guid Id { get; private set; }
    public Guid CreatedByUserId { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public string Status { get; private set; } = Preview;
    /// <summary>The validated questions as JSON.</summary>
    public string Payload { get; private set; } = string.Empty;
    public int RowCount { get; private set; }

    public static ProspectQuestionImport Create(Guid id, Guid userId, string payload, int rowCount, DateTimeOffset now)
    {
        if (id == Guid.Empty) throw new ArgumentException("Falta un identificador.");
        return new ProspectQuestionImport
        {
            Id = id,
            CreatedByUserId = userId,
            CreatedAt = now,
            Status = Preview,
            Payload = payload,
            RowCount = rowCount
        };
    }

    public void Publish()
    {
        if (Status != Preview) throw new InvalidOperationException("Esta importación ya se publicó.");
        Status = Published;
    }
}
