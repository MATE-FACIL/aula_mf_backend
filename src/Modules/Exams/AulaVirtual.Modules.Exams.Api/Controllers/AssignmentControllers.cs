using Asp.Versioning;
using AulaVirtual.Modules.Exams.Application.Assignments;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace AulaVirtual.Modules.Exams.Api.Controllers;

public abstract class AssignmentControllerBase : ControllerBase
{
    protected bool TryGetUser(out Guid userId) =>
        Guid.TryParse(User.FindFirst("user_id")?.Value, out userId) && userId != Guid.Empty;

    protected ObjectResult Unauthenticated() => Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized.");

    protected IActionResult ToResult<T>(AssignmentOutcome<T> result, int successStatus = StatusCodes.Status200OK) => result.Status switch
    {
        AssignmentResultStatus.Ok => successStatus == StatusCodes.Status200OK ? Ok(result.Value) : StatusCode(successStatus, result.Value),
        AssignmentResultStatus.NotFound => Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found", detail: result.Detail),
        AssignmentResultStatus.Conflict => Problem(statusCode: StatusCodes.Status409Conflict, title: "Conflict", detail: result.Detail),
        AssignmentResultStatus.Invalid => Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid assignment", detail: result.Detail),
        AssignmentResultStatus.Unavailable => Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Storage unavailable", detail: result.Detail),
        _ => throw new InvalidOperationException("Unknown assignment result.")
    };
}

// The teacher's assignments (SCRUM-65/66): only the groups the signed-in teacher is assigned to. Any other group,
// assignment or delivery is a 404, so a teacher cannot tell whether it exists.
[ApiController]
[ApiVersion(1)]
[Route("api/v{version:apiVersion}/teachers/me")]
[Authorize]
public sealed class TeacherAssignmentsController(TeacherAssignmentUseCases useCases) : AssignmentControllerBase
{
    [HttpGet("groups/{offeringId:guid}/assignments")]
    public async Task<IActionResult> List(Guid offeringId, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.ListAsync(userId, offeringId, cancellationToken));
    }

    [HttpPost("groups/{offeringId:guid}/assignments")]
    public async Task<IActionResult> Create(Guid offeringId, AssignmentInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.CreateAsync(userId, offeringId, input, cancellationToken), StatusCodes.Status201Created);
    }

    [HttpGet("assignments/{assignmentId:guid}")]
    public async Task<IActionResult> Get(Guid assignmentId, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.GetAsync(userId, assignmentId, cancellationToken));
    }

    [HttpPut("assignments/{assignmentId:guid}")]
    public async Task<IActionResult> Update(Guid assignmentId, AssignmentInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.UpdateAsync(userId, assignmentId, input, cancellationToken));
    }

    [HttpDelete("assignments/{assignmentId:guid}")]
    public async Task<IActionResult> Delete(Guid assignmentId, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        var result = await useCases.DeleteAsync(userId, assignmentId, cancellationToken);
        return result.Status == AssignmentResultStatus.Ok ? NoContent() : ToResult(result);
    }

    /// <summary>Every student of the group with the state of their delivery.</summary>
    [HttpGet("assignments/{assignmentId:guid}/submissions")]
    public async Task<IActionResult> Submissions(Guid assignmentId, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.SubmissionsAsync(userId, assignmentId, cancellationToken));
    }

    /// <summary>One student's delivery, every version and signed download links that expire.</summary>
    [HttpGet("assignments/{assignmentId:guid}/submissions/{studentUserId:guid}")]
    public async Task<IActionResult> Submission(Guid assignmentId, Guid studentUserId, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.SubmissionAsync(userId, assignmentId, studentUserId, cancellationToken));
    }

    [HttpPut("assignments/{assignmentId:guid}/submissions/{studentUserId:guid}/grade")]
    public async Task<IActionResult> Grade(Guid assignmentId, Guid studentUserId, GradeInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.GradeAsync(userId, assignmentId, studentUserId, input, cancellationToken));
    }
}

// The student's assignments (SCRUM-65/66): everything starts from the caller's own active enrollments and the
// caller's own id. A student never reaches another student's delivery: there is no student id in these routes.
[ApiController]
[ApiVersion(1)]
[Route("api/v{version:apiVersion}/students/me/assignments")]
[Authorize]
public sealed class StudentAssignmentsController(StudentAssignmentUseCases useCases) : AssignmentControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return Ok(await useCases.ListAsync(userId, cancellationToken));
    }

    [HttpGet("{assignmentId:guid}")]
    public async Task<IActionResult> Get(Guid assignmentId, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.GetAsync(userId, assignmentId, cancellationToken));
    }

    /// <summary>
    /// Grants a direct upload to private storage. The client PUTs the file to the returned URL with the returned headers,
    /// then attaches it by sending its fileId when it delivers.
    /// </summary>
    [HttpPost("{assignmentId:guid}/uploads")]
    public async Task<IActionResult> GrantUpload(Guid assignmentId, UploadInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.GrantUploadAsync(userId, assignmentId, input, cancellationToken), StatusCodes.Status201Created);
    }

    /// <summary>Delivers, or replaces the delivery while it is on time and not graded. Sending the same content again changes nothing.</summary>
    [HttpPut("{assignmentId:guid}/submission")]
    public async Task<IActionResult> Submit(Guid assignmentId, SubmitInput input, CancellationToken cancellationToken)
    {
        if (!TryGetUser(out var userId)) return Unauthenticated();
        return ToResult(await useCases.SubmitAsync(userId, assignmentId, input, cancellationToken));
    }
}
