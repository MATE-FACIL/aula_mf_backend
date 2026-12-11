using AulaVirtual.Modules.Exams.Application.Assignments;
using AulaVirtual.Modules.Exams.Domain.Assignments;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AulaVirtual.Modules.Exams.Infrastructure.Persistence;

public sealed class AssignmentRepository(ExamsDbContext db) : IAssignmentRepository
{
    public Task<Assignment?> GetAsync(Guid assignmentId, CancellationToken cancellationToken) =>
        db.Assignments.SingleOrDefaultAsync(assignment => assignment.Id == assignmentId, cancellationToken);

    public async Task<IReadOnlyList<Assignment>> ListByOfferingAsync(Guid offeringId, CancellationToken cancellationToken) =>
        await db.Assignments.AsNoTracking().Where(assignment => assignment.OfferingId == offeringId)
            .OrderBy(assignment => assignment.DueAt).ThenBy(assignment => assignment.Title).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Assignment>> ListPublishedAsync(IReadOnlyCollection<Guid> offeringIds, CancellationToken cancellationToken)
    {
        var ids = offeringIds.ToArray();
        return await db.Assignments.AsNoTracking().Where(assignment => assignment.IsPublished && ids.Contains(assignment.OfferingId))
            .OrderBy(assignment => assignment.DueAt).ThenBy(assignment => assignment.Title).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, AssignmentCounts>> CountAsync(IReadOnlyCollection<Guid> assignmentIds, CancellationToken cancellationToken)
    {
        var ids = assignmentIds.ToArray();
        var rows = await db.AssignmentSubmissions.AsNoTracking().Where(submission => ids.Contains(submission.AssignmentId))
            .GroupBy(submission => submission.AssignmentId)
            .Select(group => new { Id = group.Key, Submitted = group.Count(), Graded = group.Count(submission => submission.GradedAt != null) })
            .ToDictionaryAsync(row => row.Id, row => new AssignmentCounts(row.Submitted, row.Graded), cancellationToken);
        return ids.ToDictionary(id => id, id => rows.GetValueOrDefault(id) ?? new AssignmentCounts(0, 0));
    }

    public async Task<IReadOnlyList<AssignmentSubmission>> GetSubmissionsAsync(Guid assignmentId, CancellationToken cancellationToken) =>
        await db.AssignmentSubmissions.AsNoTracking().Where(submission => submission.AssignmentId == assignmentId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AssignmentSubmission>> GetSubmissionsOfStudentAsync(Guid studentUserId, IReadOnlyCollection<Guid> assignmentIds,
        CancellationToken cancellationToken)
    {
        var ids = assignmentIds.ToArray();
        return await db.AssignmentSubmissions.AsNoTracking()
            .Where(submission => submission.StudentUserId == studentUserId && ids.Contains(submission.AssignmentId)).ToListAsync(cancellationToken);
    }

    public Task<AssignmentSubmission?> GetSubmissionAsync(Guid assignmentId, Guid studentUserId, CancellationToken cancellationToken) =>
        db.AssignmentSubmissions.SingleOrDefaultAsync(
            submission => submission.AssignmentId == assignmentId && submission.StudentUserId == studentUserId, cancellationToken);

    public async Task<IReadOnlyList<AssignmentSubmissionVersion>> GetVersionsAsync(Guid submissionId, CancellationToken cancellationToken) =>
        await db.AssignmentSubmissionVersions.AsNoTracking().Where(version => version.SubmissionId == submissionId)
            .OrderBy(version => version.Version).ToListAsync(cancellationToken);

    public Task<bool> AnySubmissionAsync(Guid assignmentId, CancellationToken cancellationToken) =>
        db.AssignmentSubmissions.AsNoTracking().AnyAsync(submission => submission.AssignmentId == assignmentId, cancellationToken);

    public void Add(Assignment assignment) => db.Assignments.Add(assignment);

    public void Add(AssignmentSubmission submission) => db.AssignmentSubmissions.Add(submission);

    public void Add(AssignmentSubmissionVersion version) => db.AssignmentSubmissionVersions.Add(version);

    public void Remove(Assignment assignment) => db.Assignments.Remove(assignment);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    public async Task<bool> TrySaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another request won the race: forget what this one tried to save.
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
