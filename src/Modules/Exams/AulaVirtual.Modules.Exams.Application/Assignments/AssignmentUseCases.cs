using AulaVirtual.Modules.Courses.Application.Offerings;
using AulaVirtual.Modules.Enrollments.Application;
using AulaVirtual.Modules.Exams.Domain.Assignments;
using AulaVirtual.Modules.Users.Application.Abstractions;

namespace AulaVirtual.Modules.Exams.Application.Assignments;

/// <summary>Shared mapping, so the teacher and the student read a delivery the same way.</summary>
internal static class AssignmentMapping
{
    public const string Pending = "pending";
    public const string Overdue = "overdue";
    public const string Submitted = "submitted";
    public const string Graded = "graded";

    public static string StatusOf(Assignment assignment, AssignmentSubmission? submission, DateTimeOffset now) =>
        submission is { IsGraded: true } ? Graded
        : submission is not null ? Submitted
        : assignment.IsPastDue(now) ? Overdue : Pending;

    public static string Clean(string message)
    {
        var cut = message.IndexOf(" (Parameter", StringComparison.Ordinal);
        return cut > 0 ? message[..cut] : message;
    }

    public static async Task<SubmissionFileView?> FileViewAsync(AssignmentFiles files, Guid assignmentId, Guid studentUserId, Guid? fileId,
        string? name, string? contentType, long? size, CancellationToken cancellationToken)
    {
        if (fileId is not { } id || name is null || contentType is null || size is null) return null;
        return new SubmissionFileView(id, name, contentType, size.Value, await files.SignAsync(assignmentId, studentUserId, id, cancellationToken));
    }

    public static async Task<SubmissionView> SubmissionViewAsync(AssignmentFiles files, AssignmentSubmission submission,
        CancellationToken cancellationToken) =>
        new(submission.Version, submission.Text,
            await FileViewAsync(files, submission.AssignmentId, submission.StudentUserId, submission.FileId, submission.FileName,
                submission.FileContentType, submission.FileSize, cancellationToken),
            submission.FirstSubmittedAt, submission.SubmittedAt, submission.IsLate, submission.Score, submission.Feedback, submission.GradedAt);
}

// The teacher's side of the assignments (SCRUM-65/66): a teacher manages the assignments of the groups they are
// assigned to. A group that is not theirs, and an assignment of such a group, answer "not found". A student's delivery
// is read and graded only through an assignment the teacher owns.
public sealed class TeacherAssignmentUseCases(
    IAssignmentRepository repository,
    ITeachingDirectory teaching,
    IEnrollmentRoster roster,
    IUserDirectory users,
    AssignmentFiles files,
    TimeProvider timeProvider)
{
    private const string NotYours = "No tienes asignado ese grupo.";
    private const string AssignmentNotFound = "No encontramos esa tarea en tus grupos.";

    public async Task<AssignmentOutcome<IReadOnlyList<AssignmentView>>> ListAsync(Guid teacherUserId, Guid offeringId,
        CancellationToken cancellationToken)
    {
        if (await GroupAsync(teacherUserId, offeringId, cancellationToken) is null)
            return AssignmentOutcome<IReadOnlyList<AssignmentView>>.NotFound(NotYours);
        var assignments = await repository.ListByOfferingAsync(offeringId, cancellationToken);
        return AssignmentOutcome<IReadOnlyList<AssignmentView>>.Ok(await ViewsAsync(assignments, offeringId, cancellationToken));
    }

    public async Task<AssignmentOutcome<AssignmentView>> CreateAsync(Guid teacherUserId, Guid offeringId, AssignmentInput input,
        CancellationToken cancellationToken)
    {
        var group = await GroupAsync(teacherUserId, offeringId, cancellationToken);
        if (group is null) return AssignmentOutcome<AssignmentView>.NotFound(NotYours);
        Assignment assignment;
        try
        {
            assignment = Assignment.Create(Guid.NewGuid(), offeringId, group.CourseId, teacherUserId, input.Title, input.Instructions,
                input.DueAt ?? default, input.IsPublished, timeProvider.GetUtcNow());
        }
        catch (ArgumentException exception)
        {
            return AssignmentOutcome<AssignmentView>.Invalid(AssignmentMapping.Clean(exception.Message));
        }

        repository.Add(assignment);
        await repository.SaveChangesAsync(cancellationToken);
        return await ViewAsync(assignment, cancellationToken);
    }

    public async Task<AssignmentOutcome<AssignmentView>> GetAsync(Guid teacherUserId, Guid assignmentId, CancellationToken cancellationToken)
    {
        var assignment = await OwnedAsync(teacherUserId, assignmentId, cancellationToken);
        return assignment is null ? AssignmentOutcome<AssignmentView>.NotFound(AssignmentNotFound) : await ViewAsync(assignment, cancellationToken);
    }

    public async Task<AssignmentOutcome<AssignmentView>> UpdateAsync(Guid teacherUserId, Guid assignmentId, AssignmentInput input,
        CancellationToken cancellationToken)
    {
        var assignment = await OwnedAsync(teacherUserId, assignmentId, cancellationToken);
        if (assignment is null) return AssignmentOutcome<AssignmentView>.NotFound(AssignmentNotFound);
        if (!input.IsPublished && await repository.AnySubmissionAsync(assignmentId, cancellationToken))
            return AssignmentOutcome<AssignmentView>.Conflict("Ya hay alumnos que entregaron esta tarea: no se puede volver a borrador.");
        try
        {
            assignment.Update(input.Title, input.Instructions, input.DueAt ?? default, input.IsPublished, timeProvider.GetUtcNow());
        }
        catch (ArgumentException exception)
        {
            return AssignmentOutcome<AssignmentView>.Invalid(AssignmentMapping.Clean(exception.Message));
        }

        await repository.SaveChangesAsync(cancellationToken);
        return await ViewAsync(assignment, cancellationToken);
    }

    public async Task<AssignmentOutcome<bool>> DeleteAsync(Guid teacherUserId, Guid assignmentId, CancellationToken cancellationToken)
    {
        var assignment = await OwnedAsync(teacherUserId, assignmentId, cancellationToken);
        if (assignment is null) return AssignmentOutcome<bool>.NotFound(AssignmentNotFound);
        if (await repository.AnySubmissionAsync(assignmentId, cancellationToken))
            return AssignmentOutcome<bool>.Conflict("Ya hay alumnos que entregaron esta tarea: no se puede borrar.");
        repository.Remove(assignment);
        await repository.SaveChangesAsync(cancellationToken);
        return AssignmentOutcome<bool>.Ok(true);
    }

    /// <summary>Every student of the group with the state of their delivery, plus the average grade. Fixed number of queries.</summary>
    public async Task<AssignmentOutcome<TeacherSubmissionsView>> SubmissionsAsync(Guid teacherUserId, Guid assignmentId,
        CancellationToken cancellationToken)
    {
        var assignment = await OwnedAsync(teacherUserId, assignmentId, cancellationToken);
        if (assignment is null) return AssignmentOutcome<TeacherSubmissionsView>.NotFound(AssignmentNotFound);

        var view = (await ViewsAsync([assignment], assignment.OfferingId, cancellationToken))[0];
        var submissions = await repository.GetSubmissionsAsync(assignmentId, cancellationToken);
        var students = await roster.GetActiveStudentIdsAsync(assignment.OfferingId, cancellationToken);
        // A student who delivered and then left the group still has their delivery.
        var everyone = students.Concat(submissions.Select(submission => submission.StudentUserId)).Distinct().ToArray();
        var names = (await users.GetManyAsync(everyone, cancellationToken)).ToDictionary(user => user.Id, user => user.FullName);
        var submissionOf = submissions.ToDictionary(submission => submission.StudentUserId);

        var rows = everyone.Select(studentId =>
        {
            var name = names.GetValueOrDefault(studentId) ?? "(cuenta eliminada)";
            if (!submissionOf.TryGetValue(studentId, out var submission))
                return new TeacherSubmissionRow(studentId, name, "not_submitted", null, false, null, null);
            return new TeacherSubmissionRow(studentId, name, submission.IsGraded ? AssignmentMapping.Graded : AssignmentMapping.Submitted,
                submission.SubmittedAt, submission.IsLate, submission.Score, submission.FileName);
        }).OrderBy(row => row.FullName, StringComparer.CurrentCultureIgnoreCase).ToArray();

        var scored = rows.Where(row => row.Score is not null).ToArray();
        decimal? average = scored.Length == 0 ? null : Math.Round(scored.Average(row => row.Score!.Value), 1, MidpointRounding.AwayFromZero);
        return AssignmentOutcome<TeacherSubmissionsView>.Ok(new TeacherSubmissionsView(view, average, rows));
    }

    /// <summary>One delivery with every version and signed links to its files; not found when the student has not delivered.</summary>
    public async Task<AssignmentOutcome<TeacherSubmissionDetailView>> SubmissionAsync(Guid teacherUserId, Guid assignmentId, Guid studentUserId,
        CancellationToken cancellationToken)
    {
        var assignment = await OwnedAsync(teacherUserId, assignmentId, cancellationToken);
        if (assignment is null) return AssignmentOutcome<TeacherSubmissionDetailView>.NotFound(AssignmentNotFound);
        return await DetailAsync(assignment, studentUserId, cancellationToken);
    }

    public async Task<AssignmentOutcome<TeacherSubmissionDetailView>> GradeAsync(Guid teacherUserId, Guid assignmentId, Guid studentUserId,
        GradeInput input, CancellationToken cancellationToken)
    {
        var assignment = await OwnedAsync(teacherUserId, assignmentId, cancellationToken);
        if (assignment is null) return AssignmentOutcome<TeacherSubmissionDetailView>.NotFound(AssignmentNotFound);
        var submission = await repository.GetSubmissionAsync(assignmentId, studentUserId, cancellationToken);
        if (submission is null) return AssignmentOutcome<TeacherSubmissionDetailView>.NotFound("Este alumno todavía no entregó la tarea.");
        try
        {
            submission.Grade(input.Score, input.Feedback, teacherUserId, timeProvider.GetUtcNow());
        }
        catch (ArgumentException exception)
        {
            return AssignmentOutcome<TeacherSubmissionDetailView>.Invalid(AssignmentMapping.Clean(exception.Message));
        }

        await repository.SaveChangesAsync(cancellationToken);
        return await DetailAsync(assignment, studentUserId, cancellationToken);
    }

    // ─── helpers ───────────────────────────────────────────────────────

    private async Task<TeacherGroup?> GroupAsync(Guid teacherUserId, Guid offeringId, CancellationToken cancellationToken) =>
        (await teaching.GetGroupsAsync(teacherUserId, cancellationToken)).FirstOrDefault(group => group.OfferingId == offeringId);

    private async Task<Assignment?> OwnedAsync(Guid teacherUserId, Guid assignmentId, CancellationToken cancellationToken)
    {
        var assignment = await repository.GetAsync(assignmentId, cancellationToken);
        return assignment is not null && await GroupAsync(teacherUserId, assignment.OfferingId, cancellationToken) is not null ? assignment : null;
    }

    private async Task<AssignmentOutcome<AssignmentView>> ViewAsync(Assignment assignment, CancellationToken cancellationToken) =>
        AssignmentOutcome<AssignmentView>.Ok((await ViewsAsync([assignment], assignment.OfferingId, cancellationToken))[0]);

    /// <summary>Counts in one grouped query and the roster size in one, whatever the number of assignments.</summary>
    private async Task<IReadOnlyList<AssignmentView>> ViewsAsync(IReadOnlyList<Assignment> assignments, Guid offeringId,
        CancellationToken cancellationToken)
    {
        if (assignments.Count == 0) return [];
        var counts = await repository.CountAsync(assignments.Select(assignment => assignment.Id).ToArray(), cancellationToken);
        var enrolled = (await roster.CountActiveAsync([offeringId], cancellationToken)).GetValueOrDefault(offeringId);
        return assignments.Select(assignment =>
        {
            var count = counts.GetValueOrDefault(assignment.Id) ?? new AssignmentCounts(0, 0);
            return new AssignmentView(assignment.Id, assignment.OfferingId, assignment.CourseId, assignment.Title, assignment.Instructions,
                assignment.DueAt, assignment.IsPublished, count.Submitted, count.Graded, enrolled);
        }).ToArray();
    }

    private async Task<AssignmentOutcome<TeacherSubmissionDetailView>> DetailAsync(Assignment assignment, Guid studentUserId,
        CancellationToken cancellationToken)
    {
        var submission = await repository.GetSubmissionAsync(assignment.Id, studentUserId, cancellationToken);
        if (submission is null) return AssignmentOutcome<TeacherSubmissionDetailView>.NotFound("Este alumno todavía no entregó la tarea.");
        var versions = await repository.GetVersionsAsync(submission.Id, cancellationToken);
        var name = (await users.GetAsync(studentUserId, cancellationToken))?.FullName ?? "(cuenta eliminada)";

        var history = new List<SubmissionVersionView>(versions.Count);
        foreach (var version in versions.OrderByDescending(item => item.Version))
            history.Add(new SubmissionVersionView(version.Version, version.Text,
                await AssignmentMapping.FileViewAsync(files, assignment.Id, studentUserId, version.FileId, version.FileName, version.FileContentType,
                    version.FileSize, cancellationToken), version.SubmittedAt, version.IsLate));
        return AssignmentOutcome<TeacherSubmissionDetailView>.Ok(new TeacherSubmissionDetailView(studentUserId, name,
            await AssignmentMapping.SubmissionViewAsync(files, submission, cancellationToken), history));
    }
}

// The student's side (SCRUM-65/66): only PUBLISHED assignments of the groups where the student has an ACTIVE enrollment.
// The deadline is judged with the server's clock; the browser's clock only draws the countdown. The student sees and
// changes only their own delivery: everything starts from the caller's id.
public sealed class StudentAssignmentUseCases(
    IAssignmentRepository repository,
    IStudentCourseAccess access,
    IOfferingDirectory offerings,
    AssignmentFiles files,
    TimeProvider timeProvider)
{
    private const string NotFound = "Esta tarea no está disponible para ti.";

    /// <summary>Active enrollments (1), groups (1), assignments (1) and the student's deliveries (1): fixed cost.</summary>
    public async Task<IReadOnlyList<StudentAssignmentView>> ListAsync(Guid studentUserId, CancellationToken cancellationToken)
    {
        var offeringIds = await access.GetActiveOfferingIdsAsync(studentUserId, cancellationToken);
        if (offeringIds.Count == 0) return [];
        var assignments = await repository.ListPublishedAsync(offeringIds, cancellationToken);
        if (assignments.Count == 0) return [];

        var groups = (await offerings.GetManyAsync(offeringIds, cancellationToken)).ToDictionary(group => group.Id);
        var submissions = (await repository.GetSubmissionsOfStudentAsync(studentUserId, assignments.Select(item => item.Id).ToArray(), cancellationToken))
            .ToDictionary(submission => submission.AssignmentId);
        var now = timeProvider.GetUtcNow();
        return assignments.Select(assignment =>
        {
            submissions.TryGetValue(assignment.Id, out var submission);
            groups.TryGetValue(assignment.OfferingId, out var group);
            return new StudentAssignmentView(assignment.Id, assignment.Title, group?.CourseTitle ?? string.Empty, group?.Name ?? string.Empty,
                assignment.DueAt, AssignmentMapping.StatusOf(assignment, submission, now), submission?.IsLate ?? false, submission?.Score);
        }).ToArray();
    }

    public async Task<AssignmentOutcome<StudentAssignmentDetailView>> GetAsync(Guid studentUserId, Guid assignmentId, CancellationToken cancellationToken)
    {
        var assignment = await AccessibleAsync(studentUserId, assignmentId, cancellationToken);
        if (assignment is null) return AssignmentOutcome<StudentAssignmentDetailView>.NotFound(NotFound);
        var submission = await repository.GetSubmissionAsync(assignmentId, studentUserId, cancellationToken);
        return AssignmentOutcome<StudentAssignmentDetailView>.Ok(await DetailAsync(assignment, studentUserId, submission, cancellationToken));
    }

    /// <summary>A short-lived grant to upload one file; refused when the delivery can no longer change or the file is not allowed.</summary>
    public async Task<AssignmentOutcome<UploadGrantView>> GrantUploadAsync(Guid studentUserId, Guid assignmentId, UploadInput input,
        CancellationToken cancellationToken)
    {
        var assignment = await AccessibleAsync(studentUserId, assignmentId, cancellationToken);
        if (assignment is null) return AssignmentOutcome<UploadGrantView>.NotFound(NotFound);
        if (!AssignmentRules.IsAllowedType(input.ContentType))
            return AssignmentOutcome<UploadGrantView>.Invalid("Solo se aceptan archivos PDF, imágenes (PNG, JPG, WebP) o ZIP.");
        if (input.Size is not { } size || size <= 0 || size > AssignmentRules.MaxFileBytes)
            return AssignmentOutcome<UploadGrantView>.Invalid("El archivo debe pesar como máximo 10 MB.");

        var submission = await repository.GetSubmissionAsync(assignmentId, studentUserId, cancellationToken);
        var gate = assignment.GateFor(submission, timeProvider.GetUtcNow());
        if (gate is SubmissionGate.Graded or SubmissionGate.Closed)
            return AssignmentOutcome<UploadGrantView>.Conflict(GateMessage(gate));
        if (!files.Available) return AssignmentOutcome<UploadGrantView>.Unavailable("El almacenamiento de archivos no está disponible. Puedes entregar solo texto.");
        return AssignmentOutcome<UploadGrantView>.Ok(await files.GrantUploadAsync(assignmentId, studentUserId, input.ContentType!, size, cancellationToken));
    }

    /// <summary>
    /// Delivers or replaces the delivery. Sending the same content again changes nothing (no new version); two sends at
    /// once leave one delivery and one of them gets a conflict.
    /// </summary>
    public async Task<AssignmentOutcome<StudentAssignmentDetailView>> SubmitAsync(Guid studentUserId, Guid assignmentId, SubmitInput input,
        CancellationToken cancellationToken)
    {
        var assignment = await AccessibleAsync(studentUserId, assignmentId, cancellationToken);
        if (assignment is null) return AssignmentOutcome<StudentAssignmentDetailView>.NotFound(NotFound);

        var now = timeProvider.GetUtcNow();
        var existing = await repository.GetSubmissionAsync(assignmentId, studentUserId, cancellationToken);
        var gate = assignment.GateFor(existing, now);
        if (gate is SubmissionGate.Graded or SubmissionGate.Closed)
            return AssignmentOutcome<StudentAssignmentDetailView>.Conflict(GateMessage(gate));

        var content = await ContentAsync(assignment, studentUserId, existing, input, cancellationToken);
        if (content.Problem is not null) return content.Problem;

        try
        {
            var text = content.Value!.Text?.Trim();
            if (existing is not null && (text ?? string.Empty) == (existing.Text ?? string.Empty) && content.Value.FileId == existing.FileId)
                return AssignmentOutcome<StudentAssignmentDetailView>.Ok(await DetailAsync(assignment, studentUserId, existing, cancellationToken));

            if (existing is null)
            {
                existing = AssignmentSubmission.Start(Guid.NewGuid(), assignment, studentUserId, content.Value, now);
                repository.Add(existing);
            }
            else
            {
                existing.Resubmit(assignment, content.Value, now);
            }

            repository.Add(existing.ToVersion(Guid.NewGuid()));
        }
        catch (ArgumentException exception)
        {
            return AssignmentOutcome<StudentAssignmentDetailView>.Invalid(AssignmentMapping.Clean(exception.Message));
        }

        if (!await repository.TrySaveAsync(cancellationToken))
            return AssignmentOutcome<StudentAssignmentDetailView>.Conflict("Tu entrega cambió en otra pestaña: recarga la página y revisa su estado.");

        return AssignmentOutcome<StudentAssignmentDetailView>.Ok(await DetailAsync(assignment, studentUserId, existing, cancellationToken));
    }

    // ─── helpers ───────────────────────────────────────────────────────

    private sealed record Built(SubmissionContent? Value, AssignmentOutcome<StudentAssignmentDetailView>? Problem);

    /// <summary>
    /// The content to save. A file is believed only after storage confirms it exists under THIS student's key, and its size
    /// and type come from storage, never from the request. The file already attached is kept without asking storage again.
    /// </summary>
    private async Task<Built> ContentAsync(Assignment assignment, Guid studentUserId, AssignmentSubmission? existing, SubmitInput input,
        CancellationToken cancellationToken)
    {
        if (input.FileId is not { } fileId) return new Built(new SubmissionContent(input.Text, null, null, null, null), null);
        if (fileId == Guid.Empty)
            return new Built(null, AssignmentOutcome<StudentAssignmentDetailView>.Invalid("El archivo no es válido."));

        if (existing is { FileId: { } current } && current == fileId)
            return new Built(new SubmissionContent(input.Text, fileId, input.FileName ?? existing.FileName, existing.FileContentType, existing.FileSize), null);

        if (!files.Available)
            return new Built(null, AssignmentOutcome<StudentAssignmentDetailView>.Unavailable("El almacenamiento de archivos no está disponible. Puedes entregar solo texto."));
        var info = await files.FindAsync(assignment.Id, studentUserId, fileId, cancellationToken);
        if (info is null)
            return new Built(null, AssignmentOutcome<StudentAssignmentDetailView>.Invalid("No encontramos el archivo: vuelve a subirlo (el permiso dura 15 minutos)."));
        if (info.Size > AssignmentRules.MaxFileBytes || info.Size <= 0 || !AssignmentRules.IsAllowedType(info.ContentType))
        {
            await files.DeleteAsync(assignment.Id, studentUserId, fileId, cancellationToken);
            return new Built(null, AssignmentOutcome<StudentAssignmentDetailView>.Invalid("El archivo no cumple las reglas: PDF, imagen o ZIP de hasta 10 MB."));
        }

        return new Built(new SubmissionContent(input.Text, fileId, input.FileName, info.ContentType, info.Size), null);
    }

    private async Task<Assignment?> AccessibleAsync(Guid studentUserId, Guid assignmentId, CancellationToken cancellationToken)
    {
        var assignment = await repository.GetAsync(assignmentId, cancellationToken);
        if (assignment is not { IsPublished: true }) return null;
        var offeringIds = await access.GetActiveOfferingIdsAsync(studentUserId, cancellationToken);
        return offeringIds.Contains(assignment.OfferingId) ? assignment : null;
    }

    private async Task<StudentAssignmentDetailView> DetailAsync(Assignment assignment, Guid studentUserId, AssignmentSubmission? submission,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var gate = assignment.GateFor(submission, now);
        var group = await offerings.GetAsync(assignment.OfferingId, cancellationToken);
        var canSubmit = gate is SubmissionGate.First or SubmissionGate.Resubmit;
        var notice = gate switch
        {
            SubmissionGate.First when assignment.IsPastDue(now) => "La fecha límite pasó: tu entrega se registrará como tardía.",
            SubmissionGate.Graded or SubmissionGate.Closed => GateMessage(gate),
            _ => null
        };
        return new StudentAssignmentDetailView(assignment.Id, assignment.Title, assignment.Instructions, group?.CourseTitle ?? string.Empty,
            group?.Name ?? string.Empty, assignment.DueAt, AssignmentMapping.StatusOf(assignment, submission, now), canSubmit, notice,
            submission is null ? null : await AssignmentMapping.SubmissionViewAsync(files, submission, cancellationToken));
    }

    private static string GateMessage(SubmissionGate gate) => gate == SubmissionGate.Graded
        ? "Tu profesor ya calificó esta tarea: no se puede cambiar la entrega."
        : "La fecha límite pasó: ya no se puede cambiar tu entrega.";
}
