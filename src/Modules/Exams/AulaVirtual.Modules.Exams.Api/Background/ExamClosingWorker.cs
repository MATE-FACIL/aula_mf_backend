using AulaVirtual.Modules.Exams.Application.Prospects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AulaVirtual.Modules.Exams.Api.Background;

internal sealed class ExamClosingSignal : WorkerSignal, IExamClosingSignal;

/// <summary>
/// Closes the prospects' exams whose time ran out without the student sending them (closed page, no internet) and
/// generates their report, which is then emailed as any other. Also covers a report that failed when the exam was sent.
/// There is no periodic polling: it queries when the server starts, when an exam starts and when the next one runs out.
/// </summary>
internal sealed class ExamClosingWorker(
    IServiceScopeFactory scopeFactory,
    ExamClosingSignal signal,
    IReportMailSignal mailSignal,
    TimeProvider timeProvider,
    ILogger<ExamClosingWorker> logger) : BackgroundService
{
    /// <summary>The open page sends the exam by itself when the time runs out: it goes first.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);

    /// <summary>Covers a weekend with the server asleep. Older ones are left to the team.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(3);

    private const int BatchSize = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(WorkerTimes.StartDelay, stoppingToken);
            var failures = 0;
            while (true)
            {
                var (failed, nextEnd) = await CloseEndedAsync(stoppingToken);
                failures = failed ? failures + 1 : 0;
                await signal.WaitAsync(WaitFor(failures, nextEnd, timeProvider.GetUtcNow()), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    /// <summary>Until the next exam runs out or until the retry, whichever comes first. With neither, until an exam starts.</summary>
    internal static TimeSpan WaitFor(int failures, DateTimeOffset? nextEnd, DateTimeOffset now)
    {
        TimeSpan? retry = failures > 0 ? WorkerTimes.RetryAfter(failures) : null;
        TimeSpan? next = nextEnd is { } end ? end + Grace - now : null;
        var wait = retry is null || next < retry ? next ?? retry : retry;
        if (wait is null) return Timeout.InfiniteTimeSpan;
        return wait.Value > TimeSpan.FromSeconds(1) ? wait.Value : TimeSpan.FromSeconds(1);
    }

    /// <summary>Closes every exam that is over. Also returns when the next one under way runs out.</summary>
    internal async Task<(bool Failed, DateTimeOffset? NextEnd)> CloseEndedAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                var now = timeProvider.GetUtcNow();
                IReadOnlyList<UnreportedExam> exams;
                using (var scope = scopeFactory.CreateScope())
                {
                    exams = await scope.ServiceProvider.GetRequiredService<IProspectRepository>()
                        .GetUnreportedExamsAsync(now - Window, now - Grace, BatchSize, cancellationToken);
                }

                var ended = exams.Where(exam => exam.EndsAt <= now - Grace).ToArray();
                var failed = false;
                foreach (var exam in ended) failed |= !await CloseAsync(exam.ProspectId, cancellationToken);
                if (failed || ended.Length < BatchSize)
                    return (failed, exams.FirstOrDefault(exam => exam.EndsAt > now - Grace)?.EndsAt);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A failure here must not bring the API down.
            logger.LogWarning(exception, "No se pudieron revisar los exámenes con el tiempo vencido; se reintentará.");
            return (true, null);
        }
    }

    private async Task<bool> CloseAsync(Guid prospectId, CancellationToken cancellationToken)
    {
        try
        {
            // One scope per exam: each PDF is released from memory before the next one.
            using var scope = scopeFactory.CreateScope();
            if (!await scope.ServiceProvider.GetRequiredService<ProspectAdminUseCases>().CloseEndedExamAsync(prospectId, cancellationToken))
            {
                logger.LogWarning("No se pudo cerrar el examen vencido del prospecto {ProspectId}; se reintentará.", prospectId);
                return false;
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // One broken exam must not hold back the others.
            logger.LogError(exception, "No se pudo cerrar el examen vencido del prospecto {ProspectId}; se reintentará.", prospectId);
            return false;
        }

        logger.LogInformation("Se acabó el tiempo del examen del prospecto {ProspectId}: cerrado y con informe.", prospectId);
        mailSignal.Notify();
        return true;
    }
}
