using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using AulaVirtual.Modules.Exams.Api.Mail;
using AulaVirtual.Modules.Exams.Application.Prospects;
using AulaVirtual.Modules.Exams.Domain.Prospects;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AulaVirtual.Modules.Exams.Tests;

public sealed class ReportMailTests
{
    private const string Key = "clave-de-prueba-con-mas-de-32-caracteres";
    private const string PortalUrl = "https://aula.example.org/padre/ingreso";
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Pdf = "%PDF-1.7 prueba"u8.ToArray();

    // ---------- What the parent reads ----------

    [Fact]
    public void Email_HasTheResult_ThePortalLink_AndHowToSignIn()
    {
        var (prospect, attempt, report) = FinishedExam();

        var email = ProspectReportEmail.Build(prospect, attempt, report, PortalUrl, "id", Now);

        Assert.Equal("ana@example.org", email.ToEmail);
        Assert.Equal(Pdf, email.Attachment);
        foreach (var body in new[] { email.TextBody, email.HtmlBody })
        {
            Assert.Contains(PortalUrl, body);
            Assert.Contains("ana@example.org", body);
            Assert.Contains(prospect.AccessCode, body);
            Assert.Contains("29/01/2027", body);
            Assert.Contains("100 de 100", body);
        }
    }

    [Fact]
    public void Email_LeavesOutTheAccess_WhenTheCodeExpired()
    {
        var (prospect, attempt, report) = FinishedExam();

        var email = ProspectReportEmail.Build(prospect, attempt, report, PortalUrl, "id", Now.AddMonths(2));

        Assert.DoesNotContain(prospect.AccessCode, email.TextBody);
        Assert.DoesNotContain(PortalUrl, email.HtmlBody);
    }

    [Fact]
    public void Email_EscapesWhatTheParentTyped()
    {
        var (prospect, attempt, report) = FinishedExam(guardian: "Ana <script>alert(1)</script>");

        var email = ProspectReportEmail.Build(prospect, attempt, report, PortalUrl, "id", Now);

        Assert.DoesNotContain("<script>", email.HtmlBody);
    }

    // ---------- Automatic and manual sending ----------

    [Fact]
    public async Task Pending_IsSentOnce_AndRecordedAsAutomatic()
    {
        var (prospect, attempt, report) = FinishedExam();
        var mailer = new FakeMailer();
        var useCases = UseCases(prospect, attempt, report, mailer);

        Assert.Equal(ReportMailResult.Sent, await useCases.SendPendingReportAsync(prospect.Id, CancellationToken.None));
        Assert.Equal(ReportMailResult.Skipped, await useCases.SendPendingReportAsync(prospect.Id, CancellationToken.None));

        Assert.Single(mailer.Sent);
        Assert.Equal(ProspectStatuses.ReportSent, prospect.Status);
        Assert.Equal(Guid.Empty, report.SentByUserId);
        Assert.Equal("ana@example.org", report.SentTo);
    }

    [Fact]
    public async Task Pending_StaysPendingAfterAFailure_AndKeepsItsMessageId()
    {
        var (prospect, attempt, report) = FinishedExam();
        // An HttpClient timeout arrives as a cancellation that nobody asked for.
        var mailer = new FakeMailer { Failure = new TaskCanceledException() };
        var useCases = UseCases(prospect, attempt, report, mailer);

        Assert.Equal(ReportMailResult.Failed, await useCases.SendPendingReportAsync(prospect.Id, CancellationToken.None));
        Assert.Null(report.SentAt);

        mailer.Failure = null;
        Assert.Equal(ReportMailResult.Sent, await useCases.SendPendingReportAsync(prospect.Id, CancellationToken.None));
        Assert.Single(mailer.Tried.Select(email => email.MessageId).Distinct());
    }

    [Fact]
    public async Task Pending_ReportsARefusedMessage()
    {
        var (prospect, attempt, report) = FinishedExam();
        var useCases = UseCases(prospect, attempt, report, new FakeMailer { Failure = new ReportMailRejectedException("no") });

        Assert.Equal(ReportMailResult.Rejected, await useCases.SendPendingReportAsync(prospect.Id, CancellationToken.None));
    }

    [Fact]
    public async Task Manual_SendsAgain_WithANewMessageId()
    {
        var (prospect, attempt, report) = FinishedExam();
        var mailer = new FakeMailer();
        var useCases = UseCases(prospect, attempt, report, mailer);
        var admin = Guid.NewGuid();

        await useCases.SendReportAsync(prospect.Id, admin, CancellationToken.None);
        await useCases.SendReportAsync(prospect.Id, admin, CancellationToken.None);

        Assert.Equal(2, mailer.Sent.Select(email => email.MessageId).Distinct().Count());
        Assert.Equal(admin, report.SentByUserId);
    }

    // ---------- Request to the hosting ----------

    [Theory]
    [InlineData("https://hosting.example.org/api/aula.php", Key, true)]
    [InlineData("http://localhost:8000/api/aula.php", Key, true)]
    [InlineData("http://hosting.example.org/api/aula.php", Key, false)]
    [InlineData("https://hosting.example.org/api/aula.php", "corta", false)]
    [InlineData("", Key, false)]
    public void Hosting_NeedsHttpsAndALongKey(string url, string key, bool expected) =>
        Assert.Equal(expected, Mailer(new Hosting(), url, key).IsConfigured);

    [Fact]
    public async Task Hosting_ReceivesASignedRequest_WithoutTheKey()
    {
        var hosting = new Hosting((HttpStatusCode.OK, """{"ok":true}"""));

        await Mailer(hosting).SendAsync(Email(), CancellationToken.None);

        var request = Assert.Single(hosting.Requests);
        Assert.Equal(Now.ToUnixTimeSeconds().ToString(), request.Date);
        Assert.Equal(HostingReportMailer.Sign(Key, request.Date, request.Body), request.Signature);
        Assert.DoesNotContain(Key, Encoding.UTF8.GetString(request.Body));
        using var json = JsonDocument.Parse(request.Body);
        Assert.Equal("ana@example.org", json.RootElement.GetProperty("para").GetString());
        Assert.Equal(Pdf, json.RootElement.GetProperty("adjuntos")[0].GetProperty("contenido").GetBytesFromBase64());
    }

    [Fact]
    public async Task Hosting_AnswersTheAntiBotPageOnce()
    {
        var hosting = new Hosting(
            (HttpStatusCode.Conflict, """<script>document.cookie = "humans_21909=1"; location.reload()</script>"""),
            (HttpStatusCode.OK, """{"ok":true}"""));

        await Mailer(hosting).SendAsync(Email(), CancellationToken.None);

        Assert.Equal([null, "humans_21909=1"], hosting.Requests.Select(request => request.Cookie));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, """{"ok":false,"error":"mail"}""")]
    [InlineData(HttpStatusCode.Unauthorized, """{"ok":false,"error":"signature"}""")]
    [InlineData(HttpStatusCode.Redirect, "")]
    [InlineData(HttpStatusCode.OK, "<html>otra página</html>")]
    public async Task Hosting_AnyOtherAnswerIsAFailure(HttpStatusCode status, string body) =>
        await Assert.ThrowsAsync<HttpRequestException>(() => Mailer(new Hosting((status, body))).SendAsync(Email(), CancellationToken.None));

    [Fact]
    public async Task Hosting_InvalidMessageIsNotWorthRetrying() =>
        await Assert.ThrowsAsync<ReportMailRejectedException>(() =>
            Mailer(new Hosting((HttpStatusCode.UnprocessableEntity, """{"ok":false,"error":"to"}"""))).SendAsync(Email(), CancellationToken.None));

    // ---------- Helpers ----------

    private static ReportEmail Email() => new("informe-prueba", "ana@example.org", "Ana", "Asunto", "Texto", "<p>Texto</p>", "informe.pdf", Pdf);

    private static (Prospect Prospect, ProspectAttempt Attempt, ProspectReport Report) FinishedExam(string guardian = "Ana")
    {
        var prospect = Prospect.Register(Guid.NewGuid(), guardian, "ana@example.org", "12345678", "987654321", "Luis",
            ProspectStages.Primary, 3, ProspectSchoolTypes.Private, "San Juan", ProspectAccessCodes.Generate(), Now);
        var questions = ProspectLevels.All
            .SelectMany(level => Enumerable.Range(0, ProspectRules.QuestionsPerLevel).Select(_ => (Guid.NewGuid(), level))).ToArray();
        var attempt = ProspectAttempt.Start(Guid.NewGuid(), prospect.Id, questions, Now);
        attempt.Submit(ProspectScoring.Score(questions.Select(question => (question.level, true)).ToArray()), Now);
        return (prospect, attempt, ProspectReport.Create(Guid.NewGuid(), prospect.Id, attempt.Id, Pdf, Guid.Empty, Now));
    }

    private static ProspectAdminUseCases UseCases(Prospect prospect, ProspectAttempt attempt, ProspectReport report, IReportMailer mailer)
    {
        var repository = DispatchProxy.Create<IProspectRepository, RepositoryStub>();
        var stub = (RepositoryStub)(object)repository;
        stub.Prospect = prospect;
        stub.Attempt = attempt;
        stub.Report = report;
        return new ProspectAdminUseCases(repository, null!, null!, mailer, new ReportMailSettings(PortalUrl), new FixedTime());
    }

    private static HostingReportMailer Mailer(Hosting hosting, string url = "https://hosting.example.org/api/aula.php", string key = Key) =>
        new(hosting, new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Mail:BridgeUrl"] = url,
            ["Mail:BridgeKey"] = key
        }).Build(), new FixedTime(), NullLogger<HostingReportMailer>.Instance);

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeMailer : IReportMailer
    {
        public List<ReportEmail> Tried { get; } = [];
        public List<ReportEmail> Sent { get; } = [];
        public Exception? Failure { get; set; }
        public bool IsConfigured => true;

        public Task SendAsync(ReportEmail email, CancellationToken cancellationToken)
        {
            Tried.Add(email);
            if (Failure is not null) return Task.FromException(Failure);
            Sent.Add(email);
            return Task.CompletedTask;
        }
    }

    // Only the calls the sending needs; any other one fails the test.
    public class RepositoryStub : DispatchProxy
    {
        public Prospect? Prospect { get; set; }
        public ProspectAttempt? Attempt { get; set; }
        public ProspectReport? Report { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(IProspectRepository.GetProspectAsync) => Task.FromResult(Prospect),
            nameof(IProspectRepository.GetAttemptForProspectAsync) => Task.FromResult(Attempt),
            nameof(IProspectRepository.GetReportAsync) => Task.FromResult(Report),
            nameof(IProspectRepository.SaveChangesAsync) => Task.CompletedTask,
            _ => throw new NotSupportedException(targetMethod?.Name)
        };
    }

    private sealed record Received(string Date, string Signature, string? Cookie, byte[] Body);

    private sealed class Hosting(params (HttpStatusCode Status, string Body)[] answers) : HttpMessageHandler, IHttpClientFactory
    {
        public List<Received> Requests { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = answers[Requests.Count];
            Requests.Add(new Received(
                request.Headers.GetValues("X-Aula-Fecha").Single(),
                request.Headers.GetValues("X-Aula-Firma").Single(),
                request.Headers.TryGetValues("Cookie", out var cookie) ? cookie.Single() : null,
                await request.Content!.ReadAsByteArrayAsync(cancellationToken)));
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }
}
