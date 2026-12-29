using System.Globalization;
using System.Text;
using System.Text.Json;
using AulaVirtual.Modules.Exams.Application.Diagnostics;
using AulaVirtual.Modules.Exams.Domain.Prospects;

namespace AulaVirtual.Modules.Exams.Application.Prospects;

public static class ProspectText
{
    /// <summary>Lowercase, no accents, trimmed: for comparing words typed in Spanish.</summary>
    public static string Fold(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var decomposed = value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        return new string(decomposed.Where(character => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark).ToArray());
    }

    public static string NormalizeEmail(string? value) => (value ?? string.Empty).Trim().ToLowerInvariant();
}

/// <summary>
/// Finishes an attempt: scores it and moves the prospect to «con resultado». False when another request finished it first:
/// nothing is saved then, so it cannot step back a prospect whose report was already sent.
/// </summary>
internal static class ProspectGrading
{
    public static async Task<bool> FinalizeAsync(IProspectRepository repository, ProspectAttempt attempt, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var answers = (await repository.GetAnswersAsync(attempt.Id, cancellationToken)).ToDictionary(answer => answer.QuestionId);
        var items = attempt.QuestionIds
            .Select((id, index) => (Level: attempt.QuestionLevels[index], IsCorrect: answers.TryGetValue(id, out var own) && own.IsCorrect))
            .ToArray();
        // Closed late (nobody came back): it ended when its time ran out, not when the server noticed.
        attempt.Submit(ProspectScoring.Score(items), attempt.IsExpired(now) ? attempt.EndsAt : now);
        var prospect = await repository.GetProspectAsync(attempt.ProspectId, cancellationToken);
        prospect?.MoveTo(ProspectStatuses.WithResult, now);
        return await repository.TrySaveChangesAsync(cancellationToken);
    }
}

// The student's exam, without an account (SCRUM-47/49): the parent registers, then the student enters with the
// parent's email or the access code. The session only lasts the exam; there is no login after submitting.
public sealed class ProspectRegistrationUseCases(
    IProspectRepository repository,
    TimeProvider timeProvider,
    ProspectExamTokens tokens,
    ProspectAdminUseCases reports,
    IReportMailSignal mailSignal,
    IExamClosingSignal closingSignal)
{
    private const int MaxCodeAttempts = 5;
    private const string NotAvailable = "Este examen no está disponible.";
    private const string SessionRequired = "Tu sesión de examen no es válida o venció. Vuelve a entrar con el correo o el código.";

    /// <summary>Stores the prospect with status «Registrado» and an access code valid one month. Does not start the test.</summary>
    public async Task<ProspectOutcome<RegistrationResult>> RegisterAsync(RegistrationRequest request, CancellationToken cancellationToken)
    {
        var guardian = request.Guardian;
        var student = request.Student;
        if (guardian is null || student is null)
            return ProspectOutcome<RegistrationResult>.Invalid("Faltan los datos del padre o del alumno.");

        var now = timeProvider.GetUtcNow();
        for (var attempt = 1; attempt <= MaxCodeAttempts; attempt++)
        {
            Prospect prospect;
            try
            {
                prospect = Prospect.Register(Guid.NewGuid(), guardian.Name, guardian.Email, guardian.Dni, guardian.Phone, student.Name, student.Stage,
                    student.Grade ?? 0, student.SchoolType, student.SchoolName, ProspectAccessCodes.Generate(), now);
            }
            catch (ArgumentException exception)
            {
                return ProspectOutcome<RegistrationResult>.Invalid(exception.Message);
            }

            repository.Add(prospect);
            if (await repository.TrySaveChangesAsync(cancellationToken))
                return ProspectOutcome<RegistrationResult>.Ok(new RegistrationResult(prospect.Id, prospect.AccessCode));
        }

        return ProspectOutcome<RegistrationResult>.Conflict("No pudimos generar el código de acceso. Inténtalo otra vez.");
    }

    /// <summary>Opens the exam for the prospect, or returns the one under way. Only one attempt per prospect.</summary>
    public async Task<ProspectOutcome<SessionResult>> SessionAsync(SessionRequest request, CancellationToken cancellationToken)
    {
        if (!tokens.IsConfigured)
            return ProspectOutcome<SessionResult>.Unavailable("El examen no está listo en el servidor: falta configurar Exam__TokenSecret.");
        var now = timeProvider.GetUtcNow();
        var code = ProspectAccessCodes.Normalize(request.AccessCode);
        var email = ProspectText.NormalizeEmail(request.Email);

        Prospect? prospect;
        if (code.Length > 0)
        {
            prospect = await repository.FindByAccessCodeAsync(code, cancellationToken);
            if (prospect is null || prospect.AccessCodeExpiresAt <= now)
                return ProspectOutcome<SessionResult>.NotFound("El código no es válido o ya venció. Pide uno nuevo.");
        }
        else if (email.Length > 0)
        {
            prospect = await repository.FindLatestByGuardianEmailAsync(email, cancellationToken);
            if (prospect is null) return ProspectOutcome<SessionResult>.NotFound("No encontramos un registro con ese correo.");
        }
        else
        {
            return ProspectOutcome<SessionResult>.Invalid("Escribe el correo del padre o el código de acceso.");
        }

        var existing = await repository.GetAttemptForProspectAsync(prospect.Id, cancellationToken);
        if (existing is not null) return await ResumeAsync(existing, prospect, now, cancellationToken);

        var bank = await repository.GetActiveBankAsync(prospect.Stage, prospect.Grade, prospect.SchoolType, cancellationToken);
        var picked = new List<(Guid QuestionId, string Level)>();
        foreach (var level in ProspectLevels.All)
        {
            var pool = bank.Where(question => question.Level == level).Select(question => question.Id).ToArray();
            if (pool.Length < ProspectRules.QuestionsPerLevel)
                return ProspectOutcome<SessionResult>.Conflict(
                    $"Todavía no hay suficientes preguntas de nivel {DiagnosticLabels.Level(level)} para este alumno. Avisa al equipo.");
            Random.Shared.Shuffle(pool);
            picked.AddRange(pool.Take(ProspectRules.QuestionsPerLevel).Select(id => (id, level)));
        }

        var attempt = ProspectAttempt.Start(Guid.NewGuid(), prospect.Id, picked, now);
        prospect.MoveTo(ProspectStatuses.InTest, now);
        repository.Add(attempt);
        if (await repository.TrySaveChangesAsync(cancellationToken))
        {
            // If the student leaves without sending it, the server closes it when the time runs out.
            closingSignal.Notify();
            return ProspectOutcome<SessionResult>.Ok(ToSession(attempt, prospect));
        }

        // Two tabs started at the same time: the other one won, continue with it.
        var winner = await repository.GetAttemptForProspectAsync(prospect.Id, cancellationToken);
        var fresh = await repository.GetProspectAsync(prospect.Id, cancellationToken);
        if (winner is null || fresh is null) return ProspectOutcome<SessionResult>.Conflict("No pudimos iniciar el examen. Inténtalo otra vez.");
        return await ResumeAsync(winner, fresh, now, cancellationToken);
    }

    public async Task<ProspectOutcome<AttemptView>> GetAttemptAsync(Guid attemptId, string? token, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (!tokens.IsValid(token, attemptId, now)) return ProspectOutcome<AttemptView>.Unauthorized(SessionRequired);
        var attempt = await repository.GetAttemptAsync(attemptId, cancellationToken);
        if (attempt is null) return ProspectOutcome<AttemptView>.NotFound(NotAvailable);
        if (attempt.IsOpen && attempt.IsExpired(now)) await ProspectGrading.FinalizeAsync(repository, attempt, now, cancellationToken);

        var questions = (await repository.GetQuestionsAsync(attempt.QuestionIds, cancellationToken)).ToDictionary(question => question.Id);
        var answers = (await repository.GetAnswersAsync(attempt.Id, cancellationToken)).ToDictionary(answer => answer.QuestionId);
        var views = new List<AttemptQuestionView>();
        for (var index = 0; index < attempt.QuestionIds.Length; index++)
        {
            var id = attempt.QuestionIds[index];
            if (!questions.TryGetValue(id, out var question)) continue;
            var level = attempt.QuestionLevels[index];
            var selected = answers.TryGetValue(id, out var own) ? own.SelectedOption : (int?)null;
            views.Add(new AttemptQuestionView(id, index + 1, level, DiagnosticLabels.Level(level), question.Statement, question.Options,
                new MaterialView(question.MaterialKind, question.MaterialText, question.MaterialUrl), selected));
        }

        return ProspectOutcome<AttemptView>.Ok(new AttemptView(attempt.Id, attempt.Status, attempt.StartedAt, attempt.EndsAt,
            answers.Count, attempt.QuestionIds.Length, views));
    }

    /// <summary>Saves or changes the answer to one question. Expired attempts are submitted instead.</summary>
    public async Task<ProspectOutcome<SavedAnswer>> AnswerAsync(Guid attemptId, Guid questionId, int option, string? token,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (!tokens.IsValid(token, attemptId, now)) return ProspectOutcome<SavedAnswer>.Unauthorized(SessionRequired);
        if (option < 0 || option >= ProspectRules.OptionsPerQuestion)
            return ProspectOutcome<SavedAnswer>.Invalid("Elige una de las cuatro opciones.");
        var attempt = await repository.GetAttemptAsync(attemptId, cancellationToken);
        if (attempt is null) return ProspectOutcome<SavedAnswer>.NotFound(NotAvailable);
        if (!attempt.IsOpen) return ProspectOutcome<SavedAnswer>.Conflict("Este examen ya fue enviado.");
        if (attempt.IsExpired(now))
        {
            await ProspectGrading.FinalizeAsync(repository, attempt, now, cancellationToken);
            return ProspectOutcome<SavedAnswer>.Conflict("Se acabó el tiempo: el examen se envió solo.");
        }
        if (!attempt.QuestionIds.Contains(questionId)) return ProspectOutcome<SavedAnswer>.NotFound("La pregunta no pertenece a este examen.");

        var question = (await repository.GetQuestionsAsync([questionId], cancellationToken)).FirstOrDefault();
        if (question is null) return ProspectOutcome<SavedAnswer>.NotFound("La pregunta ya no está disponible.");

        var isCorrect = question.CorrectOption == option;
        var answer = await repository.GetAnswerAsync(attemptId, questionId, cancellationToken);
        if (answer is null) repository.Add(ProspectAnswer.Record(Guid.NewGuid(), attempt, questionId, option, isCorrect, now));
        else answer.Change(option, isCorrect, now);

        if (!await repository.TrySaveChangesAsync(cancellationToken))
            return ProspectOutcome<SavedAnswer>.Conflict("No se guardó la respuesta. Inténtalo otra vez.");
        var answered = await repository.CountAnswersAsync(attemptId, cancellationToken);
        return ProspectOutcome<SavedAnswer>.Ok(new SavedAnswer(questionId, option, answered, attempt.QuestionIds.Length));
    }

    /// <summary>Finishes the exam. Asking again after it ended returns the same answer.</summary>
    public async Task<ProspectOutcome<SubmitResult>> SubmitAsync(Guid attemptId, string? token, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (!tokens.IsValid(token, attemptId, now)) return ProspectOutcome<SubmitResult>.Unauthorized(SessionRequired);
        var attempt = await repository.GetAttemptAsync(attemptId, cancellationToken);
        if (attempt is null) return ProspectOutcome<SubmitResult>.NotFound(NotAvailable);
        if (attempt.IsOpen && await ProspectGrading.FinalizeAsync(repository, attempt, now, cancellationToken))
        {
            // The graphic report is generated by the system when the exam is scored (no user triggers it).
            // Guid.Empty = automatic. If it fails, the admin can still regenerate it from the ficha.
            await reports.GenerateReportAsync(attempt.ProspectId, Guid.Empty, cancellationToken);
            // The email goes out in the background: the student does not wait for it and a mail failure never affects the exam.
            mailSignal.Notify();
        }
        return ProspectOutcome<SubmitResult>.Ok(new SubmitResult(true));
    }

    /// <summary>
    /// The student's own email (13 years or older). Needs the session token. The age is declared by the student:
    /// the registration does not store a birth date, so the check is not verified by the server.
    /// </summary>
    public async Task<ProspectOutcome<SavedStudentEmail>> SetStudentEmailAsync(Guid attemptId, string? token, string? email, int? age,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (!tokens.IsValid(token, attemptId, now)) return ProspectOutcome<SavedStudentEmail>.Unauthorized(SessionRequired);
        if (age is null || age < 13)
            return ProspectOutcome<SavedStudentEmail>.Invalid("Este correo es solo para alumnos de 13 años o más.");

        var attempt = await repository.GetAttemptAsync(attemptId, cancellationToken);
        if (attempt is null) return ProspectOutcome<SavedStudentEmail>.NotFound(NotAvailable);
        if (!attempt.IsOpen || attempt.IsExpired(now)) return ProspectOutcome<SavedStudentEmail>.Conflict("Este examen ya terminó.");
        var prospect = await repository.GetProspectAsync(attempt.ProspectId, cancellationToken);
        if (prospect is null) return ProspectOutcome<SavedStudentEmail>.NotFound(NotAvailable);

        try
        {
            prospect.SetStudentEmail(email, now);
        }
        catch (ArgumentException exception)
        {
            return ProspectOutcome<SavedStudentEmail>.Invalid(exception.Message);
        }
        await repository.SaveChangesAsync(cancellationToken);
        return ProspectOutcome<SavedStudentEmail>.Ok(new SavedStudentEmail(true));
    }

    private async Task<ProspectOutcome<SessionResult>> ResumeAsync(ProspectAttempt attempt, Prospect prospect, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!attempt.IsOpen) return ProspectOutcome<SessionResult>.Conflict("Este examen ya fue enviado.");
        if (attempt.IsExpired(now))
        {
            await ProspectGrading.FinalizeAsync(repository, attempt, now, cancellationToken);
            return ProspectOutcome<SessionResult>.Conflict("El tiempo del examen ya terminó.");
        }
        return ProspectOutcome<SessionResult>.Ok(ToSession(attempt, prospect));
    }

    /// <summary>The clock started when the session was created: the end is counted from that moment.</summary>
    private SessionResult ToSession(ProspectAttempt attempt, Prospect prospect) => new(
        attempt.Id,
        new SessionStudent(prospect.StudentName, prospect.Stage, DiagnosticLabels.Stage(prospect.Stage), prospect.Grade),
        new SessionSchool(prospect.SchoolType, prospect.SchoolType == ProspectSchoolTypes.Private ? "Particular" : "Nacional", prospect.SchoolName),
        attempt.StartedAt,
        attempt.EndsAt,
        tokens.Issue(attempt.Id, attempt.EndsAt));
}

// The team's side (SCRUM-85 to SCRUM-87): question bank, prospects list and detail, reports and manual sending.
// Requires `prospects.manage`.
public sealed class ProspectAdminUseCases(
    IProspectRepository repository,
    IExcelImporter importer,
    IReportPdfGenerator pdfGenerator,
    IReportMailer mailer,
    ReportMailSettings mailSettings,
    TimeProvider timeProvider)
{
    public const int MaxImportRows = 500;
    public const long MaxImportBytes = 5L * 1024 * 1024;
    public const int MaxPageSize = 100;

    private static readonly string[] RequiredHeaders =
        ["etapa", "grado", "tipo_colegio", "nivel", "enunciado", "alternativa_a", "alternativa_b", "alternativa_c", "alternativa_d", "respuesta_correcta"];

    // Spanish words and codes accepted in the file (compared without accents).
    private static readonly Dictionary<string, string> StageWords = new(StringComparer.Ordinal)
    {
        ["primaria"] = ProspectStages.Primary, ["primary"] = ProspectStages.Primary,
        ["secundaria"] = ProspectStages.Secondary, ["secondary"] = ProspectStages.Secondary
    };

    private static readonly Dictionary<string, string> SchoolWords = new(StringComparer.Ordinal)
    {
        ["particular"] = ProspectSchoolTypes.Private, ["private"] = ProspectSchoolTypes.Private,
        ["nacional"] = ProspectSchoolTypes.National, ["national"] = ProspectSchoolTypes.National
    };

    private static readonly Dictionary<string, string> LevelWords = new(StringComparer.Ordinal)
    {
        ["prebasico"] = "prebasic", ["prebasic"] = "prebasic",
        ["basico"] = "basic", ["basic"] = "basic",
        ["intermedio"] = "intermediate", ["intermediate"] = "intermediate",
        ["avanzado"] = "advanced", ["advanced"] = "advanced"
    };

    private static readonly Dictionary<string, string> MaterialWords = new(StringComparer.Ordinal)
    {
        [""] = ProspectMaterialKinds.None, ["ninguno"] = ProspectMaterialKinds.None, ["none"] = ProspectMaterialKinds.None,
        ["texto"] = ProspectMaterialKinds.Text, ["text"] = ProspectMaterialKinds.Text,
        ["grafica"] = ProspectMaterialKinds.Chart, ["grafico"] = ProspectMaterialKinds.Chart, ["chart"] = ProspectMaterialKinds.Chart,
        ["imagen"] = ProspectMaterialKinds.Image, ["image"] = ProspectMaterialKinds.Image,
        ["video"] = ProspectMaterialKinds.Video
    };

    public async Task<ProspectOutcome<IReadOnlyList<BankQuestionView>>> GetBankAsync(string? stage, CancellationToken cancellationToken)
    {
        string? parsed = null;
        if (!string.IsNullOrWhiteSpace(stage))
        {
            parsed = ProspectStages.Parse(stage);
            if (parsed is null) return ProspectOutcome<IReadOnlyList<BankQuestionView>>.Invalid("La etapa es «primary» o «secondary».");
        }
        var questions = await repository.GetBankAsync(parsed, cancellationToken);
        return ProspectOutcome<IReadOnlyList<BankQuestionView>>.Ok(questions.Select(ToBankView).ToArray());
    }

    public async Task<ProspectOutcome<BankQuestionView>> CreateQuestionAsync(ProspectQuestionContent content, CancellationToken cancellationToken)
    {
        ProspectQuestion question;
        try
        {
            question = ProspectQuestion.Create(Guid.NewGuid(), content, timeProvider.GetUtcNow());
        }
        catch (ArgumentException exception)
        {
            return ProspectOutcome<BankQuestionView>.Invalid(exception.Message);
        }
        repository.Add(question);
        await repository.SaveChangesAsync(cancellationToken);
        return ProspectOutcome<BankQuestionView>.Ok(ToBankView(question));
    }

    /// <summary>Replaces a published question. Tests already under way keep what they answered.</summary>
    public async Task<ProspectOutcome<BankQuestionView>> UpdateQuestionAsync(Guid questionId, ProspectQuestionContent content,
        CancellationToken cancellationToken)
    {
        var question = await repository.GetBankQuestionAsync(questionId, cancellationToken);
        if (question is null) return ProspectOutcome<BankQuestionView>.NotFound("No encontramos esa pregunta.");
        try
        {
            question.Replace(content, timeProvider.GetUtcNow());
        }
        catch (ArgumentException exception)
        {
            return ProspectOutcome<BankQuestionView>.Invalid(exception.Message);
        }
        await repository.SaveChangesAsync(cancellationToken);
        return ProspectOutcome<BankQuestionView>.Ok(ToBankView(question));
    }

    /// <summary>Reads the file and validates every row. Stores the import only when all rows are valid.</summary>
    public async Task<ProspectOutcome<ImportPreview>> ImportAsync(string fileName, long length, Stream stream, Guid userId,
        ImportGroup group, CancellationToken cancellationToken)
    {
        if (!fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            return ProspectOutcome<ImportPreview>.Invalid("Sube un archivo .xlsx de la plantilla.");
        if (length > MaxImportBytes) return ProspectOutcome<ImportPreview>.Invalid("El archivo pasa de 5 MB.");

        ExcelImport sheet;
        try
        {
            sheet = importer.Read(stream);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProspectOutcome<ImportPreview>.Invalid("No pudimos leer el Excel. Revisa que sea la plantilla .xlsx.");
        }

        var missing = RequiredHeaders.Where(header => !sheet.Headers.Contains(header)).ToArray();
        if (missing.Length > 0)
            return ProspectOutcome<ImportPreview>.Invalid("Faltan columnas en la primera fila: " + string.Join(", ", missing) + ".");
        if (sheet.Rows.Count > MaxImportRows)
            return ProspectOutcome<ImportPreview>.Invalid($"La plantilla admite como máximo {MaxImportRows} filas.");

        var errors = new List<ImportRowError>();
        var questions = new List<ProspectQuestionContent>();
        foreach (var row in sheet.Rows)
        {
            var (content, error) = ParseRow(row);
            if (content is null) errors.Add(new ImportRowError(row.Number, error ?? "Fila no válida."));
            else if (content.Stage != group.Stage || content.Grade != group.Grade || content.SchoolType != group.SchoolType)
                errors.Add(new ImportRowError(row.Number, "esta fila es de otro grupo. Cada archivo sirve para un solo grupo: " +
                    "el tipo de colegio, la etapa y el grado elegidos antes de subir el archivo."));
            else questions.Add(content);
        }

        if (errors.Count > 0)
            return ProspectOutcome<ImportPreview>.Ok(new ImportPreview(null, sheet.Rows.Count, errors, questions));

        var import = ProspectQuestionImport.Create(Guid.NewGuid(), userId, JsonSerializer.Serialize(questions), questions.Count,
            timeProvider.GetUtcNow());
        repository.Add(import);
        await repository.SaveChangesAsync(cancellationToken);
        return ProspectOutcome<ImportPreview>.Ok(new ImportPreview(import.Id, questions.Count, errors, questions));
    }

    /// <summary>Adds the validated questions of a preview to the bank.</summary>
    public async Task<ProspectOutcome<PublishResult>> PublishImportAsync(Guid importId, CancellationToken cancellationToken)
    {
        var import = await repository.GetImportAsync(importId, cancellationToken);
        if (import is null) return ProspectOutcome<PublishResult>.NotFound("No encontramos esa importación.");
        if (import.Status != ProspectQuestionImport.Preview) return ProspectOutcome<PublishResult>.Conflict("Esta importación ya se publicó.");

        var contents = JsonSerializer.Deserialize<List<ProspectQuestionContent>>(import.Payload) ?? [];
        var now = timeProvider.GetUtcNow();
        try
        {
            foreach (var content in contents) repository.Add(ProspectQuestion.Create(Guid.NewGuid(), content, now));
        }
        catch (ArgumentException exception)
        {
            return ProspectOutcome<PublishResult>.Invalid(exception.Message);
        }
        import.Publish();
        await repository.SaveChangesAsync(cancellationToken);
        return ProspectOutcome<PublishResult>.Ok(new PublishResult(contents.Count));
    }

    public async Task<ProspectOutcome<ProspectPage>> ListAsync(ProspectFilter filter, CancellationToken cancellationToken)
    {
        string? stage = null;
        if (!string.IsNullOrWhiteSpace(filter.Stage))
        {
            stage = ProspectStages.Parse(filter.Stage);
            if (stage is null) return ProspectOutcome<ProspectPage>.Invalid("La etapa es «primary» o «secondary».");
        }
        string? status = null;
        if (!string.IsNullOrWhiteSpace(filter.Status))
        {
            status = ProspectStatuses.All.FirstOrDefault(code => code == filter.Status.Trim());
            if (status is null) return ProspectOutcome<ProspectPage>.Invalid("El estado no existe.");
        }

        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, MaxPageSize);
        var normalized = new ProspectFilter(stage, status, filter.Search, page, pageSize);
        var (items, total) = await repository.SearchProspectsAsync(normalized, cancellationToken);
        var ids = items.Select(item => item.Id).ToArray();
        var attempts = (await repository.GetAttemptsOfProspectsAsync(ids, cancellationToken)).ToDictionary(attempt => attempt.ProspectId);
        var reports = (await repository.GetReportMetaAsync(ids, cancellationToken)).ToDictionary(report => report.ProspectId);

        return ProspectOutcome<ProspectPage>.Ok(new ProspectPage(
            items.Select(item => Summary(item, attempts.GetValueOrDefault(item.Id), reports.GetValueOrDefault(item.Id))).ToArray(),
            page, pageSize, total));
    }

    public async Task<ProspectOutcome<ProspectDetail>> GetDetailAsync(Guid prospectId, CancellationToken cancellationToken)
    {
        var prospect = await repository.GetProspectAsync(prospectId, cancellationToken);
        if (prospect is null) return ProspectOutcome<ProspectDetail>.NotFound("No encontramos a ese alumno.");
        var attempt = await repository.GetAttemptForProspectAsync(prospectId, cancellationToken);
        var report = (await repository.GetReportMetaAsync([prospectId], cancellationToken)).FirstOrDefault();
        var detail = attempt is null ? null : await BuildAttemptDetailAsync(attempt, cancellationToken);

        return ProspectOutcome<ProspectDetail>.Ok(new ProspectDetail(
            Summary(prospect, attempt, report),
            prospect.AccessCode,
            prospect.AccessCodeExpiresAt,
            detail,
            report is null ? null : InfoOf(prospectId, report)));
    }

    /// <summary>
    /// Leaves an exam whose time ran out as if the student had sent it: scored and with its report. False when it could
    /// not be done. Never replaces a report that already exists.
    /// </summary>
    public async Task<bool> CloseEndedExamAsync(Guid prospectId, CancellationToken cancellationToken)
    {
        if ((await repository.GetReportMetaAsync([prospectId], cancellationToken)).Count > 0) return true;
        return (await GenerateReportAsync(prospectId, Guid.Empty, cancellationToken)).Status == ProspectResultStatus.Ok;
    }

    /// <summary>Generates the PDF of a finished exam and stores it, replacing any previous one.</summary>
    public async Task<ProspectOutcome<ReportInfo>> GenerateReportAsync(Guid prospectId, Guid userId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var prospect = await repository.GetProspectAsync(prospectId, cancellationToken);
        if (prospect is null) return ProspectOutcome<ReportInfo>.NotFound("No encontramos a ese alumno.");
        var attempt = await repository.GetAttemptForProspectAsync(prospectId, cancellationToken);
        if (attempt is not null && attempt.IsOpen && attempt.IsExpired(now)
            && !await ProspectGrading.FinalizeAsync(repository, attempt, now, cancellationToken))
            return ProspectOutcome<ReportInfo>.Conflict("El examen se está cerrando en este momento. Inténtalo otra vez.");
        if (attempt is null || attempt.IsOpen) return ProspectOutcome<ReportInfo>.Conflict("El alumno todavía no envía su examen.");

        var data = await BuildReportDataAsync(prospect, attempt, now, cancellationToken);
        var bytes = pdfGenerator.Generate(data);

        var report = await repository.GetReportAsync(prospectId, cancellationToken);
        if (report is null)
        {
            report = ProspectReport.Create(Guid.NewGuid(), prospectId, attempt.Id, bytes, userId, now);
            repository.Add(report);
        }
        else
        {
            report.Regenerate(attempt.Id, bytes, userId, now);
        }
        if (prospect.Status == ProspectStatuses.WithResult) prospect.MoveTo(ProspectStatuses.ReportGenerated, now);
        if (await repository.TrySaveChangesAsync(cancellationToken)) return ProspectOutcome<ReportInfo>.Ok(InfoOf(prospectId, report));

        // The student sent it while the server was closing it: the other one saved the report first, keep that one.
        var saved = await repository.GetReportAsync(prospectId, cancellationToken);
        return saved is null
            ? ProspectOutcome<ReportInfo>.Conflict("No pudimos guardar el informe. Inténtalo otra vez.")
            : ProspectOutcome<ReportInfo>.Ok(InfoOf(prospectId, saved));
    }

    /// <summary>Publishes the result in the parent's portal. Separate from the email: releasing does not send anything.</summary>
    public async Task<ProspectOutcome<ReportInfo>> ReleaseReportAsync(Guid prospectId, Guid userId, CancellationToken cancellationToken)
    {
        var report = await repository.GetReportAsync(prospectId, cancellationToken);
        if (report is null) return ProspectOutcome<ReportInfo>.Conflict("Primero genera el PDF del informe.");
        report.Release(userId, timeProvider.GetUtcNow());
        await repository.SaveChangesAsync(cancellationToken);
        return ProspectOutcome<ReportInfo>.Ok(InfoOf(prospectId, report));
    }

    /// <summary>The stored PDF, for the admin's «Abrir PDF».</summary>
    public async Task<ProspectOutcome<ReportFile>> GetReportFileAsync(Guid prospectId, CancellationToken cancellationToken)
    {
        var report = await repository.GetReportAsync(prospectId, cancellationToken);
        if (report is null) return ProspectOutcome<ReportFile>.NotFound("Ese alumno todavía no tiene PDF.");
        return ProspectOutcome<ReportFile>.Ok(new ReportFile(report.Content, $"diagnostico-{prospectId}.pdf"));
    }

    /// <summary>Manual sending to the parent's email. Recorded with who sent it and to which address.</summary>
    public async Task<ProspectOutcome<ReportInfo>> SendReportAsync(Guid prospectId, Guid userId, CancellationToken cancellationToken)
    {
        if (!mailer.IsConfigured)
            return ProspectOutcome<ReportInfo>.Unavailable(
                "El correo no está configurado en el servidor. Revisa las variables Mail__BridgeUrl y Mail__BridgeKey y vuelve a intentar.");
        var prospect = await repository.GetProspectAsync(prospectId, cancellationToken);
        if (prospect is null) return ProspectOutcome<ReportInfo>.NotFound("No encontramos a ese alumno.");
        var report = await repository.GetReportAsync(prospectId, cancellationToken);
        if (report is null) return ProspectOutcome<ReportInfo>.Conflict("Primero genera el PDF del informe.");

        try
        {
            // A new id each time: pressing the button again must send it again.
            await DeliverAsync(prospect, report, Guid.NewGuid().ToString("N"), userId, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && exception is not OutOfMemoryException)
        {
            return ProspectOutcome<ReportInfo>.Unavailable("No se pudo enviar el correo. Vuelve a intentar en unos minutos.");
        }
        return ProspectOutcome<ReportInfo>.Ok(InfoOf(prospectId, report));
    }

    /// <summary>Automatic sending after the exam. Safe to repeat: the message keeps its id until it is recorded as sent.</summary>
    public async Task<ReportMailResult> SendPendingReportAsync(Guid prospectId, CancellationToken cancellationToken)
    {
        if (!mailer.IsConfigured) return ReportMailResult.Skipped;
        var prospect = await repository.GetProspectAsync(prospectId, cancellationToken);
        var report = await repository.GetReportAsync(prospectId, cancellationToken);
        if (prospect is null || report is null || report.SentAt is not null) return ReportMailResult.Skipped;

        try
        {
            await DeliverAsync(prospect, report, $"informe-{report.Id:N}", Guid.Empty, cancellationToken);
            return ReportMailResult.Sent;
        }
        catch (ReportMailRejectedException)
        {
            return ReportMailResult.Rejected;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && exception is not OutOfMemoryException)
        {
            return ReportMailResult.Failed;
        }
    }

    private async Task DeliverAsync(Prospect prospect, ProspectReport report, string messageId, Guid userId, CancellationToken cancellationToken)
    {
        var attempt = await repository.GetAttemptForProspectAsync(prospect.Id, cancellationToken);
        await mailer.SendAsync(ProspectReportEmail.Build(prospect, attempt, report, mailSettings.PortalUrl, messageId, timeProvider.GetUtcNow()),
            cancellationToken);

        var now = timeProvider.GetUtcNow();
        report.MarkSent(userId, prospect.GuardianEmail, now);
        prospect.MoveTo(ProspectStatuses.ReportSent, now);
        await repository.SaveChangesAsync(cancellationToken);
    }

    private static ReportInfo InfoOf(Guid prospectId, ProspectReport report) => new(report.GeneratedAt, report.SentAt, report.SentTo,
        report.ReleasedAt, PdfUrlOf(prospectId));

    private static ReportInfo InfoOf(Guid prospectId, ProspectReportMeta report) => new(report.GeneratedAt, report.SentAt, report.SentTo,
        report.ReleasedAt, PdfUrlOf(prospectId));

    private static string PdfUrlOf(Guid prospectId) => $"/api/v1/admin/prospects/{prospectId}/report/pdf";

    private async Task<AttemptDetail> BuildAttemptDetailAsync(ProspectAttempt attempt, CancellationToken cancellationToken)
    {
        var review = await BuildReviewAsync(attempt, cancellationToken);
        var score = ProspectScoring.Score(review.Select(line => (line.Level, line.IsCorrect)).ToArray());
        return new AttemptDetail(attempt.Id, attempt.Status, attempt.StartedAt, attempt.EndsAt, attempt.SubmittedAt, attempt.Score,
            attempt.Level, attempt.Level is null ? null : DiagnosticLabels.Level(attempt.Level),
            score.Levels.Select(line => new LevelResult(line.Level, DiagnosticLabels.Level(line.Level), line.Correct, line.Total)).ToArray(),
            review);
    }

    private async Task<IReadOnlyList<AnswerReview>> BuildReviewAsync(ProspectAttempt attempt, CancellationToken cancellationToken)
    {
        var questions = (await repository.GetQuestionsAsync(attempt.QuestionIds, cancellationToken)).ToDictionary(question => question.Id);
        var answers = (await repository.GetAnswersAsync(attempt.Id, cancellationToken)).ToDictionary(answer => answer.QuestionId);
        var review = new List<AnswerReview>();
        for (var index = 0; index < attempt.QuestionIds.Length; index++)
        {
            var id = attempt.QuestionIds[index];
            if (!questions.TryGetValue(id, out var question)) continue;
            answers.TryGetValue(id, out var own);
            review.Add(new AnswerReview(index + 1, attempt.QuestionLevels[index], DiagnosticLabels.Level(attempt.QuestionLevels[index]),
                question.Statement, question.Options, question.CorrectOption, own?.SelectedOption, own?.IsCorrect ?? false));
        }
        return review;
    }

    private async Task<ProspectReportData> BuildReportDataAsync(Prospect prospect, ProspectAttempt attempt, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var review = await BuildReviewAsync(attempt, cancellationToken);
        var score = ProspectScoring.Score(review.Select(line => (line.Level, line.IsCorrect)).ToArray());
        var levels = score.Levels.Select(line => new ProspectReportLevel(line.Level, DiagnosticLabels.Level(line.Level), line.Correct, line.Total)).ToArray();
        return new ProspectReportData(prospect.GuardianName, prospect.StudentName, DiagnosticLabels.Stage(prospect.Stage), prospect.Grade,
            prospect.SchoolType == ProspectSchoolTypes.Private ? "Particular" : "Nacional", prospect.SchoolName, score.Points,
            score.Level, DiagnosticLabels.Level(score.Level), levels, review, now);
    }


    /// <summary>Parses one row of the bank file. Returns the error message when the row is not valid.</summary>
    private static (ProspectQuestionContent? Content, string? Error) ParseRow(ImportedCells row)
    {
        string Cell(string key) => row.Cells.GetValueOrDefault(key) ?? string.Empty;

        var stage = Map(Cell("etapa"), StageWords);
        if (stage is null) return (null, "la etapa debe ser «primaria» o «secundaria».");
        if (!int.TryParse(Cell("grado"), NumberStyles.None, CultureInfo.InvariantCulture, out var grade))
            return (null, "el grado debe ser un número.");
        var schoolType = Map(Cell("tipo_colegio"), SchoolWords);
        if (schoolType is null) return (null, "el tipo de colegio es «particular» o «nacional».");
        var level = Map(Cell("nivel"), LevelWords);
        if (level is null) return (null, "el nivel es «prebásico», «básico», «intermedio» o «avanzado».");

        var correct = Cell("respuesta_correcta").ToUpperInvariant() switch
        {
            "A" or "1" => 0,
            "B" or "2" => 1,
            "C" or "3" => 2,
            "D" or "4" => 3,
            _ => -1
        };
        if (correct < 0) return (null, "la respuesta correcta es A, B, C o D.");

        var kind = Map(Cell("material_tipo"), MaterialWords);
        if (kind is null) return (null, "el tipo de material es «ninguno», «texto», «gráfica», «imagen» o «video».");

        // One «material» column: the text itself when the type is «texto», otherwise the link.
        var material = Cell("material");
        var isText = kind == ProspectMaterialKinds.Text;
        var content = new ProspectQuestionContent(
            stage, grade, schoolType, level, Cell("enunciado"),
            new[] { Cell("alternativa_a"), Cell("alternativa_b"), Cell("alternativa_c"), Cell("alternativa_d") },
            correct, kind,
            isText && material.Length > 0 ? material : null,
            !isText && material.Length > 0 ? material : null);

        try
        {
            ProspectQuestion.Validate(content);
        }
        catch (ArgumentException exception)
        {
            return (null, exception.Message);
        }
        return (content, null);
    }

    private static string? Map(string value, Dictionary<string, string> words) =>
        words.TryGetValue(ProspectText.Fold(value), out var code) ? code : null;

    private static BankQuestionView ToBankView(ProspectQuestion question) => new(question.Id, question.Stage, question.Grade, question.SchoolType,
        question.Level, question.Statement, question.Options, question.CorrectOption,
        new MaterialView(question.MaterialKind, question.MaterialText, question.MaterialUrl));

    private static ProspectListItem Summary(Prospect prospect, ProspectAttempt? attempt, ProspectReportMeta? report) => new(
        prospect.Id, prospect.StudentName, prospect.GuardianName, prospect.GuardianEmail, prospect.GuardianPhone, prospect.Stage,
        DiagnosticLabels.Stage(prospect.Stage), prospect.Grade, prospect.SchoolType, prospect.SchoolName, prospect.Status,
        prospect.CreatedAt, attempt?.Score, attempt?.Level, report is not null);
}
