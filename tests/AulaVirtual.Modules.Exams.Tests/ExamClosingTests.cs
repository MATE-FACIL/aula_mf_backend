using System.Reflection;
using AulaVirtual.Modules.Exams.Api.Background;
using AulaVirtual.Modules.Exams.Application.Prospects;
using AulaVirtual.Modules.Exams.Domain.Prospects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AulaVirtual.Modules.Exams.Tests;

/// <summary>Exams whose time ran out without the student sending them.</summary>
public sealed class ExamClosingTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset End = Start + ProspectRules.TestDuration;

    [Fact]
    public async Task Close_ScoresWhatWasAnswered_AndLeavesTheReportReadyToBeEmailed()
    {
        var store = new Store(End.AddHours(9));
        var (prospect, attempt) = store.AddExam(Start, correctAnswers: 4);

        Assert.True(await store.UseCases().CloseEndedExamAsync(prospect.Id, CancellationToken.None));

        Assert.Equal(20, attempt.Score);
        // It ended when its time ran out, not nine hours later.
        Assert.Equal(End, attempt.SubmittedAt);
        var report = Assert.Single(store.Reports);
        Assert.Equal(Guid.Empty, report.GeneratedByUserId);
        Assert.Null(report.SentAt);
        Assert.Equal(ProspectStatuses.ReportGenerated, prospect.Status);
    }

    [Fact]
    public async Task Close_GeneratesTheMissingReport_OfAnExamThatWasAlreadyClosed()
    {
        var store = new Store(End.AddMinutes(5));
        var (prospect, attempt) = store.AddExam(Start, correctAnswers: 4);
        attempt.Submit(ProspectScoring.Score([]), End);

        Assert.True(await store.UseCases().CloseEndedExamAsync(prospect.Id, CancellationToken.None));

        Assert.Single(store.Reports);
    }

    [Fact]
    public async Task Close_DoesNotTouchAnExamUnderWay()
    {
        var store = new Store(End.AddMinutes(-1));
        var (prospect, attempt) = store.AddExam(Start, correctAnswers: 4);

        Assert.False(await store.UseCases().CloseEndedExamAsync(prospect.Id, CancellationToken.None));

        Assert.True(attempt.IsOpen);
        Assert.Empty(store.Reports);
    }

    [Fact]
    public async Task Close_KeepsTheReportTheTeamGenerated()
    {
        var store = new Store(End.AddMinutes(5));
        var (prospect, attempt) = store.AddExam(Start, correctAnswers: 4);
        var admin = Guid.NewGuid();
        store.Reports.Add(ProspectReport.Create(Guid.NewGuid(), prospect.Id, attempt.Id, [1], admin, End));

        Assert.True(await store.UseCases().CloseEndedExamAsync(prospect.Id, CancellationToken.None));

        Assert.Equal(admin, Assert.Single(store.Reports).GeneratedByUserId);
        Assert.Equal(0, store.PdfsGenerated);
    }

    [Fact]
    public async Task Close_KeepsTheFirstReport_WhenTheStudentSendsItAtTheSameTime()
    {
        var store = new Store(End.AddMinutes(5));
        var (prospect, attempt) = store.AddExam(Start, correctAnswers: 4);
        var first = ProspectReport.Create(Guid.NewGuid(), prospect.Id, attempt.Id, [1], Guid.Empty, End);
        store.SavedByAnotherRequest = first;

        Assert.True(await store.UseCases().CloseEndedExamAsync(prospect.Id, CancellationToken.None));

        Assert.Same(first, Assert.Single(store.Reports));
    }

    [Fact]
    public async Task OnlyOneRequestFinishesTheExam_TheOtherLeavesTheReportToIt()
    {
        var store = new Store(End.AddMinutes(5)) { FinishedByAnotherRequest = true };
        var (_, attempt) = store.AddExam(Start, correctAnswers: 4);
        var mail = new MailSignal();
        var tokens = new ProspectExamTokens("secreto-de-prueba-con-mas-de-32-caracteres");
        var student = new ProspectRegistrationUseCases(store.Repository(), store, tokens, store.UseCases(), mail, new ExamClosingSignal());

        var sent = await student.SubmitAsync(attempt.Id, tokens.Issue(attempt.Id, attempt.EndsAt), CancellationToken.None);

        // The student sees the exam as sent, but the report and its email belong to the request that got there first.
        Assert.Equal(ProspectResultStatus.Ok, sent.Status);
        Assert.Empty(store.Reports);
        Assert.Equal(0, mail.Notices);
        Assert.Equal(0, store.PdfsGenerated);
    }

    [Fact]
    public async Task Worker_ClosesTheEnded_NotifiesTheEmail_AndWaitsForTheNext()
    {
        var store = new Store(End.AddMinutes(5));
        var (ended, _) = store.AddExam(Start, correctAnswers: 4);
        var (_, underWay) = store.AddExam(Start.AddMinutes(30), correctAnswers: 1);
        var mail = new MailSignal();

        var (failed, nextEnd) = await store.Worker(mail).CloseEndedAsync(CancellationToken.None);

        Assert.False(failed);
        Assert.Equal(underWay.EndsAt, nextEnd);
        Assert.Equal(ended.Id, Assert.Single(store.Reports).ProspectId);
        Assert.Equal(1, mail.Notices);
    }

    [Fact]
    public async Task Worker_ABrokenExamDoesNotHoldBackTheOthers()
    {
        var store = new Store(End.AddMinutes(5));
        var (broken, _) = store.AddExam(Start.AddMinutes(-1), correctAnswers: 4);
        var (healthy, _) = store.AddExam(Start, correctAnswers: 4);
        store.BrokenPdfOf = broken.StudentName;

        var (failed, _) = await store.Worker(new MailSignal()).CloseEndedAsync(CancellationToken.None);

        Assert.True(failed);
        Assert.Equal(healthy.Id, Assert.Single(store.Reports).ProspectId);
    }

    [Fact]
    public async Task Worker_ClosesMoreThanOneBatch()
    {
        var store = new Store(End.AddMinutes(30));
        for (var index = 0; index < 45; index++) store.AddExam(Start.AddSeconds(index), correctAnswers: 1);

        var (failed, nextEnd) = await store.Worker(new MailSignal()).CloseEndedAsync(CancellationToken.None);

        Assert.False(failed);
        Assert.Null(nextEnd);
        Assert.Equal(45, store.Reports.Count);
    }

    [Theory]
    [InlineData(0, null, -1)] // Nothing to do: until an exam starts.
    [InlineData(0, 600, 720)] // The next exam ends in 10 minutes, plus the 2 the open page has to send it.
    [InlineData(0, -120, 1)]
    [InlineData(1, null, 60)]
    [InlineData(1, 600, 60)]
    [InlineData(3, 600, 720)]
    [InlineData(9, null, 1800)]
    public void Wait_IsUntilTheNextEndOrTheRetry(int failures, int? nextEndSeconds, int expectedSeconds)
    {
        var expected = expectedSeconds < 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(expectedSeconds);
        DateTimeOffset? nextEnd = nextEndSeconds is { } seconds ? End.AddSeconds(seconds) : null;
        Assert.Equal(expected, ExamClosingWorker.WaitFor(failures, nextEnd, End));
    }

    private sealed class MailSignal : IReportMailSignal
    {
        public int Notices { get; private set; }
        public void Notify() => Notices++;
    }

    /// <summary>The prospects, exams and reports in memory, with the clock stopped.</summary>
    private sealed class Store(DateTimeOffset now) : TimeProvider, IReportPdfGenerator
    {
        public List<Prospect> Prospects { get; } = [];
        public List<ProspectAttempt> Attempts { get; } = [];
        public List<ProspectAnswer> Answers { get; } = [];
        public List<ProspectReport> Reports { get; } = [];
        public ProspectReport? Added { get; set; }
        public ProspectReport? SavedByAnotherRequest { get; set; }
        public bool FinishedByAnotherRequest { get; set; }
        public string? BrokenPdfOf { get; set; }
        public int PdfsGenerated { get; private set; }

        public override DateTimeOffset GetUtcNow() => now;

        public byte[] Generate(ProspectReportData data)
        {
            if (data.StudentName == BrokenPdfOf) throw new InvalidOperationException("PDF roto");
            PdfsGenerated++;
            return "%PDF-1.7 prueba"u8.ToArray();
        }

        public (Prospect Prospect, ProspectAttempt Attempt) AddExam(DateTimeOffset start, int correctAnswers)
        {
            var prospect = Prospect.Register(Guid.NewGuid(), "Ana", "ana@example.org", "12345678", "987654321", $"Alumno {Prospects.Count}",
                ProspectStages.Primary, 3, ProspectSchoolTypes.Private, "San Juan", ProspectAccessCodes.Generate(), start);
            var questions = ProspectLevels.All
                .SelectMany(level => Enumerable.Range(0, ProspectRules.QuestionsPerLevel).Select(_ => (Guid.NewGuid(), level))).ToArray();
            var attempt = ProspectAttempt.Start(Guid.NewGuid(), prospect.Id, questions, start);
            prospect.MoveTo(ProspectStatuses.InTest, start);
            foreach (var questionId in attempt.QuestionIds.Take(correctAnswers))
                Answers.Add(ProspectAnswer.Record(Guid.NewGuid(), attempt, questionId, 0, isCorrect: true, start));
            Prospects.Add(prospect);
            Attempts.Add(attempt);
            return (prospect, attempt);
        }

        public IProspectRepository Repository()
        {
            var repository = DispatchProxy.Create<IProspectRepository, RepositoryStub>();
            ((RepositoryStub)(object)repository).Store = this;
            return repository;
        }

        public ProspectAdminUseCases UseCases() =>
            new(Repository(), null!, this, null!, new ReportMailSettings(string.Empty), this);

        public ExamClosingWorker Worker(IReportMailSignal mail)
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => Repository());
            services.AddScoped(_ => UseCases());
            return new ExamClosingWorker(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), new ExamClosingSignal(),
                mail, this, NullLogger<ExamClosingWorker>.Instance);
        }

        public bool Save()
        {
            if (FinishedByAnotherRequest) return false;
            if (Added is null) return true;
            var report = Added;
            Added = null;
            if (SavedByAnotherRequest is not null)
            {
                Reports.Add(SavedByAnotherRequest);
                return false;
            }
            Reports.Add(report);
            return true;
        }
    }

    // Only the calls the closing needs; any other one fails the test.
    public class RepositoryStub : DispatchProxy
    {
        internal object Store { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var store = (Store)Store;
            var id = args?.FirstOrDefault() as Guid?;
            switch (targetMethod?.Name)
            {
                case nameof(IProspectRepository.GetProspectAsync):
                    return Task.FromResult(store.Prospects.SingleOrDefault(prospect => prospect.Id == id));
                case nameof(IProspectRepository.GetAttemptAsync):
                    return Task.FromResult(store.Attempts.SingleOrDefault(attempt => attempt.Id == id));
                case nameof(IProspectRepository.GetAttemptForProspectAsync):
                    return Task.FromResult(store.Attempts.SingleOrDefault(attempt => attempt.ProspectId == id));
                case nameof(IProspectRepository.GetReportAsync):
                    return Task.FromResult(store.Reports.SingleOrDefault(report => report.ProspectId == id));
                case nameof(IProspectRepository.GetReportMetaAsync):
                    var ids = (IReadOnlyCollection<Guid>)args![0]!;
                    return Task.FromResult<IReadOnlyList<ProspectReportMeta>>(store.Reports.Where(report => ids.Contains(report.ProspectId))
                        .Select(report => new ProspectReportMeta(report.ProspectId, report.GeneratedAt, report.SentAt, report.SentTo, report.ReleasedAt)).ToArray());
                case nameof(IProspectRepository.GetAnswersAsync):
                    return Task.FromResult<IReadOnlyList<ProspectAnswer>>(store.Answers.Where(answer => answer.AttemptId == id).ToArray());
                case nameof(IProspectRepository.GetQuestionsAsync):
                    return Task.FromResult<IReadOnlyList<ProspectQuestion>>([]);
                case nameof(IProspectRepository.GetUnreportedExamsAsync):
                    var (since, endedBy, take) = ((DateTimeOffset)args![0]!, (DateTimeOffset)args[1]!, (int)args[2]!);
                    return Task.FromResult<IReadOnlyList<UnreportedExam>>(store.Attempts
                        .Where(attempt => attempt.EndsAt > since && store.Reports.All(report => report.ProspectId != attempt.ProspectId)
                            && (attempt.EndsAt > endedBy || store.Answers.Any(answer => answer.AttemptId == attempt.Id)))
                        .OrderBy(attempt => attempt.EndsAt).Take(take)
                        .Select(attempt => new UnreportedExam(attempt.ProspectId, attempt.EndsAt)).ToArray());
                case nameof(IProspectRepository.Add):
                    store.Added = (ProspectReport)args![0]!;
                    return null;
                case nameof(IProspectRepository.SaveChangesAsync):
                    return Task.CompletedTask;
                case nameof(IProspectRepository.TrySaveChangesAsync):
                    return Task.FromResult(store.Save());
                default:
                    throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }
}
