using AulaVirtual.Modules.Exams.Application.Prospects;
using AulaVirtual.Modules.Exams.Domain.Prospects;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AulaVirtual.Modules.Exams.Infrastructure.Persistence;

public sealed class ProspectRepository(ExamsDbContext db) : IProspectRepository
{
    public void Add(Prospect prospect) => db.Prospects.Add(prospect);
    public void Add(ProspectQuestion question) => db.ProspectQuestions.Add(question);
    public void Add(ProspectAttempt attempt) => db.ProspectAttempts.Add(attempt);
    public void Add(ProspectAnswer answer) => db.ProspectAnswers.Add(answer);
    public void Add(ProspectReport report) => db.ProspectReports.Add(report);
    public void Add(ProspectQuestionImport import) => db.ProspectQuestionImports.Add(import);

    public Task<Prospect?> GetProspectAsync(Guid prospectId, CancellationToken cancellationToken) =>
        db.Prospects.SingleOrDefaultAsync(prospect => prospect.Id == prospectId, cancellationToken);

    public Task<Prospect?> FindByAccessCodeAsync(string accessCode, CancellationToken cancellationToken) =>
        db.Prospects.SingleOrDefaultAsync(prospect => prospect.AccessCode == accessCode, cancellationToken);

    public Task<Prospect?> FindLatestByGuardianEmailAsync(string email, CancellationToken cancellationToken) =>
        db.Prospects.Where(prospect => prospect.GuardianEmail == email)
            .OrderByDescending(prospect => prospect.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<(IReadOnlyList<Prospect> Items, int Total)> SearchProspectsAsync(ProspectFilter filter, CancellationToken cancellationToken)
    {
        IQueryable<Prospect> query = db.Prospects.AsNoTracking();
        if (filter.Stage is not null) query = query.Where(prospect => prospect.Stage == filter.Stage);
        if (filter.Status is not null) query = query.Where(prospect => prospect.Status == filter.Status);
        var search = filter.Search?.Trim().Replace("%", string.Empty).Replace("_", string.Empty);
        if (!string.IsNullOrEmpty(search))
        {
            var pattern = $"%{search}%";
            query = query.Where(prospect => EF.Functions.ILike(prospect.StudentName, pattern)
                || EF.Functions.ILike(prospect.GuardianName, pattern)
                || EF.Functions.ILike(prospect.GuardianEmail, pattern));
        }

        var total = await query.CountAsync(cancellationToken);
        var skip = (filter.Page - 1) * filter.PageSize;
        if (total == 0 || skip >= total) return ([], total);
        var items = await query.OrderByDescending(prospect => prospect.CreatedAt).ThenBy(prospect => prospect.Id)
            .Skip(skip).Take(filter.PageSize).ToListAsync(cancellationToken);
        return (items, total);
    }

    public async Task<IReadOnlyList<ProspectAttempt>> GetAttemptsOfProspectsAsync(IReadOnlyCollection<Guid> prospectIds,
        CancellationToken cancellationToken)
    {
        if (prospectIds.Count == 0) return [];
        var ids = prospectIds.ToArray();
        return await db.ProspectAttempts.AsNoTracking().Where(attempt => ids.Contains(attempt.ProspectId)).ToListAsync(cancellationToken);
    }

    public Task<ProspectAttempt?> GetAttemptForProspectAsync(Guid prospectId, CancellationToken cancellationToken) =>
        db.ProspectAttempts.SingleOrDefaultAsync(attempt => attempt.ProspectId == prospectId, cancellationToken);

    public Task<ProspectAttempt?> GetAttemptAsync(Guid attemptId, CancellationToken cancellationToken) =>
        db.ProspectAttempts.SingleOrDefaultAsync(attempt => attempt.Id == attemptId, cancellationToken);

    public Task<ProspectAnswer?> GetAnswerAsync(Guid attemptId, Guid questionId, CancellationToken cancellationToken) =>
        db.ProspectAnswers.SingleOrDefaultAsync(answer => answer.AttemptId == attemptId && answer.QuestionId == questionId, cancellationToken);

    public async Task<IReadOnlyList<ProspectAnswer>> GetAnswersAsync(Guid attemptId, CancellationToken cancellationToken) =>
        await db.ProspectAnswers.AsNoTracking().Where(answer => answer.AttemptId == attemptId).ToListAsync(cancellationToken);

    public Task<int> CountAnswersAsync(Guid attemptId, CancellationToken cancellationToken) =>
        db.ProspectAnswers.CountAsync(answer => answer.AttemptId == attemptId, cancellationToken);

    public async Task<IReadOnlyList<ProspectQuestion>> GetActiveBankAsync(string stage, int grade, string schoolType,
        CancellationToken cancellationToken) =>
        await db.ProspectQuestions.AsNoTracking()
            .Where(question => question.Stage == stage && question.Grade == grade && question.SchoolType == schoolType && !question.IsArchived)
            .OrderBy(question => question.CreatedAt)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<ProspectQuestion>> GetQuestionsAsync(IReadOnlyCollection<Guid> questionIds, CancellationToken cancellationToken)
    {
        if (questionIds.Count == 0) return [];
        var ids = questionIds.ToArray();
        return await db.ProspectQuestions.AsNoTracking().Where(question => ids.Contains(question.Id)).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ProspectQuestion>> GetBankAsync(string? stage, CancellationToken cancellationToken)
    {
        IQueryable<ProspectQuestion> query = db.ProspectQuestions.AsNoTracking().Where(question => !question.IsArchived);
        if (stage is not null) query = query.Where(question => question.Stage == stage);
        return await query.OrderBy(question => question.Stage).ThenBy(question => question.Grade).ThenBy(question => question.Level)
            .ThenBy(question => question.CreatedAt)
            .ToListAsync(cancellationToken);
    }

    public Task<ProspectQuestion?> GetBankQuestionAsync(Guid questionId, CancellationToken cancellationToken) =>
        db.ProspectQuestions.SingleOrDefaultAsync(question => question.Id == questionId, cancellationToken);

    public Task<ProspectQuestionImport?> GetImportAsync(Guid importId, CancellationToken cancellationToken) =>
        db.ProspectQuestionImports.SingleOrDefaultAsync(import => import.Id == importId, cancellationToken);

    public Task<ProspectReport?> GetReportAsync(Guid prospectId, CancellationToken cancellationToken) =>
        db.ProspectReports.SingleOrDefaultAsync(report => report.ProspectId == prospectId, cancellationToken);

    public async Task<IReadOnlyList<ProspectReportMeta>> GetReportMetaAsync(IReadOnlyCollection<Guid> prospectIds, CancellationToken cancellationToken)
    {
        if (prospectIds.Count == 0) return [];
        var ids = prospectIds.ToArray();
        return await db.ProspectReports.AsNoTracking()
            .Where(report => ids.Contains(report.ProspectId))
            .Select(report => new ProspectReportMeta(report.ProspectId, report.GeneratedAt, report.SentAt, report.SentTo, report.ReleasedAt))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<UnreportedExam>> GetUnreportedExamsAsync(DateTimeOffset since, DateTimeOffset endedBy, int take,
        CancellationToken cancellationToken) =>
        await db.ProspectAttempts.AsNoTracking()
            .Where(attempt => attempt.EndsAt > since
                && !db.ProspectReports.Any(report => report.ProspectId == attempt.ProspectId)
                && (attempt.EndsAt > endedBy || db.ProspectAnswers.Any(answer => answer.AttemptId == attempt.Id)))
            .OrderBy(attempt => attempt.EndsAt)
            .Select(attempt => new UnreportedExam(attempt.ProspectId, attempt.EndsAt))
            .Take(take)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> GetPendingReportMailAsync(DateTimeOffset since, int take, CancellationToken cancellationToken) =>
        await db.ProspectReports.AsNoTracking()
            .Where(report => report.SentAt == null && report.GeneratedByUserId == Guid.Empty && report.GeneratedAt >= since)
            .OrderBy(report => report.GeneratedAt)
            .Select(report => report.ProspectId)
            .Take(take)
            .ToListAsync(cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => db.SaveChangesAsync(cancellationToken);

    public async Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (exception is DbUpdateConcurrencyException
            || exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }
}
