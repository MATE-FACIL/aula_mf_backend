using Asp.Versioning;
using AulaVirtual.Modules.Authorization.Application;
using AulaVirtual.Modules.Exams.Application.Prospects;
using AulaVirtual.Modules.Exams.Domain.Prospects;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AulaVirtual.Modules.Exams.Api.Controllers;

public sealed record ProspectAnswerRequest(int Option);

public abstract class ProspectControllerBase : ControllerBase
{
    protected bool TryGetUser(out Guid userId) =>
        Guid.TryParse(User.FindFirst("user_id")?.Value, out userId) && userId != Guid.Empty;

    protected ObjectResult Unauthenticated() => Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized.");

    protected IActionResult ToResult<T>(ProspectOutcome<T> result) => result.Status switch
    {
        ProspectResultStatus.Ok => Ok(result.Value),
        ProspectResultStatus.NotFound => Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found", detail: result.Detail),
        ProspectResultStatus.Conflict => Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: result.Detail),
        ProspectResultStatus.Invalid => Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid prospect", detail: result.Detail),
        ProspectResultStatus.Unavailable => Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Unavailable", detail: result.Detail),
        _ => throw new InvalidOperationException("Unknown prospect result.")
    };
}

// The prospects' exam, without an account (SCRUM-47 to SCRUM-49). Anyone with the attempt id can continue it; the
// attempt id is a random GUID returned only by the session.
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

    /// <summary>Starts the exam with the parent's email or the access code, or returns the one under way.</summary>
    [HttpPost("session")]
    public async Task<IActionResult> Session([FromBody] SessionRequest request, CancellationToken cancellationToken) =>
        ToResult(await useCases.SessionAsync(request, cancellationToken));

    [HttpGet("attempts/{attemptId:guid}")]
    public async Task<IActionResult> Attempt(Guid attemptId, CancellationToken cancellationToken) =>
        ToResult(await useCases.GetAttemptAsync(attemptId, cancellationToken));

    [HttpPut("attempts/{attemptId:guid}/answers/{questionId:guid}")]
    public async Task<IActionResult> Answer(Guid attemptId, Guid questionId, [FromBody] ProspectAnswerRequest request,
        CancellationToken cancellationToken) =>
        ToResult(await useCases.AnswerAsync(attemptId, questionId, request.Option, cancellationToken));

    [HttpPost("attempts/{attemptId:guid}/submit")]
    public async Task<IActionResult> Submit(Guid attemptId, CancellationToken cancellationToken) =>
        ToResult(await useCases.SubmitAsync(attemptId, cancellationToken));

    /// <summary>Marker: the parent's sign-in to see results is not defined yet.</summary>
    [HttpPost("guardian/results")]
    public IActionResult GuardianResults() => Problem(statusCode: StatusCodes.Status501NotImplemented, title: "Pendiente",
        detail: "El ingreso del padre para ver resultados todavía no está definido.");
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
    public async Task<IActionResult> Import([FromForm] IFormFile? file, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        if (file is null || file.Length == 0)
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid prospect", detail: "Sube la plantilla .xlsx.");
        await using var stream = file.OpenReadStream();
        return ToResult(await useCases.ImportAsync(file.FileName, file.Length, stream, userId, cancellationToken));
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
