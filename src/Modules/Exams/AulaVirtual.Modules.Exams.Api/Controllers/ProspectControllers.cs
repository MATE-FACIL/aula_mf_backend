using Asp.Versioning;
using AulaVirtual.Modules.Authorization.Application;
using AulaVirtual.Modules.Exams.Application.Prospects;
using AulaVirtual.Modules.Exams.Domain.Prospects;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AulaVirtual.Modules.Exams.Api.Controllers;

/// <summary>The answer body. <c>OptionIndex</c> is an alias of <c>Option</c> (0 to 3); send one of them.</summary>
public sealed record ProspectAnswerRequest(int? Option, int? OptionIndex)
{
    public int? Chosen => Option ?? OptionIndex;
}

public sealed record ProspectStudentEmailRequest(string? Email, int? Age);

public abstract class ProspectControllerBase : ControllerBase
{
    protected bool TryGetUser(out Guid userId) =>
        Guid.TryParse(User.FindFirst("user_id")?.Value, out userId) && userId != Guid.Empty;

    protected ObjectResult Unauthenticated() => Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized.");

    /// <summary>The exam token: the Bearer header first, then the httpOnly cookie.</summary>
    protected string? ExamToken()
    {
        var header = Request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return header["Bearer ".Length..].Trim();
        return Request.Cookies[ProspectExamTokens.CookieName];
    }

    protected IActionResult ToResult<T>(ProspectOutcome<T> result) => result.Status switch
    {
        ProspectResultStatus.Ok => Ok(result.Value),
        ProspectResultStatus.NotFound => Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found", detail: result.Detail),
        ProspectResultStatus.Conflict => Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: result.Detail),
        ProspectResultStatus.Invalid => Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid prospect", detail: result.Detail),
        ProspectResultStatus.Unavailable => Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Unavailable", detail: result.Detail),
        ProspectResultStatus.Unauthorized => Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized", detail: result.Detail),
        _ => throw new InvalidOperationException("Unknown prospect result.")
    };
}

// The prospects' exam, without an account (SCRUM-47 to SCRUM-49). Every attempt endpoint needs the exam token that
// the session returns (Bearer or the cookie <c>pd_examen</c>), must match the attempt, and only works while it is open.
[ApiController]
[ApiVersion(1)]
[AllowAnonymous]
[Route("api/v{version:apiVersion}/public/diagnostics")]
public sealed class PublicProspectDiagnosticsController(ProspectRegistrationUseCases useCases) : ProspectControllerBase
{
    /// <summary>The parent registers the student. Returns the prospect and the access code (valid one month).</summary>
    [HttpPost("registrations")]
    public async Task<IActionResult> Register([FromBody] RegistrationRequest request, CancellationToken cancellationToken) =>
        ToResult(await useCases.RegisterAsync(request, cancellationToken));

    /// <summary>Starts the exam (the clock starts here) or returns the one under way. Sets the httpOnly cookie.</summary>
    [HttpPost("session")]
    public async Task<IActionResult> Session([FromBody] SessionRequest request, CancellationToken cancellationToken)
    {
        var outcome = await useCases.SessionAsync(request, cancellationToken);
        if (outcome.Status == ProspectResultStatus.Ok && outcome.Value is not null)
        {
            Response.Cookies.Append(ProspectExamTokens.CookieName, outcome.Value.ExamToken, new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Lax,
                Path = ProspectExamTokens.CookiePath,
                Expires = outcome.Value.EndsAt + ProspectExamTokens.GraceAfterEnd
            });
        }
        return ToResult(outcome);
    }

    [HttpGet("attempts/{attemptId:guid}")]
    public async Task<IActionResult> Attempt(Guid attemptId, CancellationToken cancellationToken) =>
        ToResult(await useCases.GetAttemptAsync(attemptId, ExamToken(), cancellationToken));

    /// <summary>Saves or changes one answer. Body: <c>{ "option": 0-3 }</c> or <c>{ "optionIndex": 0-3 }</c>.</summary>
    [HttpPut("attempts/{attemptId:guid}/answers/{questionId:guid}")]
    public async Task<IActionResult> Answer(Guid attemptId, Guid questionId, [FromBody] ProspectAnswerRequest request,
        CancellationToken cancellationToken)
    {
        if (request.Chosen is not { } chosen)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid prospect", detail: "Elige una opción (option u optionIndex).");
        return ToResult(await useCases.AnswerAsync(attemptId, questionId, chosen, ExamToken(), cancellationToken));
    }

    [HttpPost("attempts/{attemptId:guid}/submit")]
    public async Task<IActionResult> Submit(Guid attemptId, CancellationToken cancellationToken) =>
        ToResult(await useCases.SubmitAsync(attemptId, ExamToken(), cancellationToken));

    /// <summary>The student's own email, for 13 years or older. Body: <c>{ "email", "age" }</c>. Creates no account.</summary>
    [HttpPut("attempts/{attemptId:guid}/student-email")]
    public async Task<IActionResult> StudentEmail(Guid attemptId, [FromBody] ProspectStudentEmailRequest request, CancellationToken cancellationToken) =>
        ToResult(await useCases.SetStudentEmailAsync(attemptId, ExamToken(), request.Email, request.Age, cancellationToken));

}

// The team's question bank for the prospects' exam (SCRUM-85).
[ApiController]
[ApiVersion(1)]
[Route("api/v{version:apiVersion}/admin/diagnostics/questions")]
[Authorize(Policy = Permissions.ProspectsManage)]
public sealed class ProspectQuestionAdminController(ProspectAdminUseCases useCases) : ProspectControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? stage, CancellationToken cancellationToken) =>
        ToResult(await useCases.GetBankAsync(stage, cancellationToken));

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] ProspectQuestionContent body, CancellationToken cancellationToken) =>
        ToResult(await useCases.CreateQuestionAsync(body, cancellationToken));

    [HttpPut("{questionId:guid}")]
    public async Task<IActionResult> Update(Guid questionId, [FromBody] ProspectQuestionContent body, CancellationToken cancellationToken) =>
        ToResult(await useCases.UpdateQuestionAsync(questionId, body, cancellationToken));

    /// <summary>Uploads the template. Returns the preview with the errors; the import is stored only when there are none.</summary>
    [HttpPost("import")]
    [Consumes("multipart/form-data")]
    public async Task<IActionResult> Import([FromForm] IFormFile? file, [FromForm] string? stage, [FromForm] int? grade,
        [FromForm] string? schoolType, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        if (file is null || file.Length == 0)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid prospect", detail: "Sube la plantilla .xlsx.");
        var maxGrade = stage == ProspectStages.Primary ? 6 : stage == ProspectStages.Secondary ? 5 : 0;
        if (grade is null || grade < 1 || grade > maxGrade || !ProspectSchoolTypes.All.Contains(schoolType ?? string.Empty))
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid prospect",
                detail: "Elige el tipo de colegio, la etapa y el grado antes de subir el archivo.");
        await using var stream = file.OpenReadStream();
        var group = new ImportGroup(stage!, grade.Value, schoolType!);
        return ToResult(await useCases.ImportAsync(file.FileName, file.Length, stream, userId, group, cancellationToken));
    }

    [HttpPost("import/{importId:guid}/publish")]
    public async Task<IActionResult> Publish(Guid importId, CancellationToken cancellationToken) =>
        ToResult(await useCases.PublishImportAsync(importId, cancellationToken));
}

// The team's list of prospects, their exam and results, and the report (SCRUM-86, SCRUM-87).
[ApiController]
[ApiVersion(1)]
[Route("api/v{version:apiVersion}/admin/prospects")]
[Authorize(Policy = Permissions.ProspectsManage)]
public sealed class ProspectAdminController(ProspectAdminUseCases useCases) : ProspectControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken, [FromQuery] string? stage = null,
        [FromQuery] string? status = null, [FromQuery] string? search = null, [FromQuery] int page = 1, [FromQuery] int pageSize = 20) =>
        ToResult(await useCases.ListAsync(new ProspectFilter(stage, status, search, page, pageSize), cancellationToken));

    [HttpGet("{prospectId:guid}")]
    public async Task<IActionResult> Get(Guid prospectId, CancellationToken cancellationToken) =>
        ToResult(await useCases.GetDetailAsync(prospectId, cancellationToken));

    [HttpPost("{prospectId:guid}/report")]
    public async Task<IActionResult> GenerateReport(Guid prospectId, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.GenerateReportAsync(prospectId, userId, cancellationToken));
    }

    /// <summary>The PDF, for the admin's «Abrir PDF» (report.pdfUrl).</summary>
    [HttpGet("{prospectId:guid}/report/pdf")]
    public async Task<IActionResult> DownloadReport(Guid prospectId, CancellationToken cancellationToken)
    {
        var outcome = await useCases.GetReportFileAsync(prospectId, cancellationToken);
        if (outcome.Status != ProspectResultStatus.Ok || outcome.Value is null) return ToResult(outcome);
        return File(outcome.Value.Content, "application/pdf", outcome.Value.FileName);
    }

    /// <summary>Publishes the result in the parent's portal. A separate step from sending the email.</summary>
    [HttpPost("{prospectId:guid}/report/release")]
    public async Task<IActionResult> ReleaseReport(Guid prospectId, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.ReleaseReportAsync(prospectId, userId, cancellationToken));
    }

    /// <summary>Manual sending of the PDF to the parent. Only when the administrator asks for it.</summary>
    [HttpPost("{prospectId:guid}/report/send")]
    public async Task<IActionResult> SendReport(Guid prospectId, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.SendReportAsync(prospectId, userId, cancellationToken));
    }
}

public sealed record GuardianSignInRequest(string? Email, string? AccessCode);

// The parent's entry and portal (SCRUM-48, SCRUM-88): email plus access code, then a Bearer portal token.
[ApiController]
[ApiVersion(1)]
[AllowAnonymous]
[Route("api/v{version:apiVersion}/public/diagnostics/guardian")]
public sealed class PublicProspectGuardianController(ProspectGuardianUseCases useCases) : ProspectControllerBase
{
    [HttpPost("session")]
    public async Task<IActionResult> SignIn([FromBody] GuardianSignInRequest request, CancellationToken cancellationToken) =>
        ToResult(await useCases.SignInAsync(request.Email, request.AccessCode, cancellationToken));

    [HttpGet("portal")]
    public async Task<IActionResult> Portal(CancellationToken cancellationToken) =>
        ToResult(await useCases.PortalAsync(BearerToken(), cancellationToken));

    [HttpGet("portal/report.pdf")]
    public async Task<IActionResult> Report(CancellationToken cancellationToken)
    {
        var outcome = await useCases.ReportAsync(BearerToken(), cancellationToken);
        if (outcome.Status != ProspectResultStatus.Ok || outcome.Value is null) return ToResult(outcome);
        return File(outcome.Value.Content, "application/pdf", outcome.Value.FileName);
    }

    private string? BearerToken()
    {
        var header = Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
    }
}
