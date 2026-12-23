using AulaVirtual.Modules.Exams.Domain.Prospects;

namespace AulaVirtual.Modules.Exams.Tests;

public sealed class ProspectTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, "prebasic")]
    [InlineData(25, "prebasic")]
    [InlineData(30, "basic")]
    [InlineData(50, "basic")]
    [InlineData(55, "intermediate")]
    [InlineData(75, "intermediate")]
    [InlineData(80, "advanced")]
    [InlineData(100, "advanced")]
    public void LevelForScore_UsesTheBandsOfTheSpec(int points, string level) =>
        Assert.Equal(level, ProspectScoring.LevelForScore(points));

    [Fact]
    public void Score_IsFivePointsPerCorrectAnswer_AndUnansweredCountAsWrong()
    {
        var items = new List<(string Level, bool IsCorrect)>();
        foreach (var level in ProspectLevels.All)
            for (var index = 0; index < ProspectRules.QuestionsPerLevel; index++)
                items.Add((level, level != "advanced" && index < 4));

        var score = ProspectScoring.Score(items);

        Assert.Equal(12 * 5, score.Points);
        Assert.Equal("intermediate", score.Level);
        Assert.Equal(4, score.Levels.Single(line => line.Level == "prebasic").Correct);
        Assert.Equal(0, score.Levels.Single(line => line.Level == "advanced").Correct);
        Assert.Equal(5, score.Levels.Single(line => line.Level == "advanced").Total);
    }

    [Fact]
    public void AccessCode_HasSixCharactersFromTheUnambiguousAlphabet()
    {
        for (var index = 0; index < 50; index++)
        {
            var code = ProspectAccessCodes.Generate();
            Assert.True(ProspectAccessCodes.IsWellFormed(code));
            Assert.DoesNotContain('0', code);
            Assert.DoesNotContain('O', code);
            Assert.DoesNotContain('1', code);
            Assert.DoesNotContain('I', code);
        }
    }

    [Fact]
    public void Register_RejectsGradeSixInSecondary_AndBadEmailOrDni()
    {
        var code = ProspectAccessCodes.Generate();
        Assert.Throws<ArgumentException>(() => Prospect.Register(Guid.NewGuid(), "Ana", "ana@mail.com", "12345678", "12", "Luis",
            ProspectStages.Primary, 3, ProspectSchoolTypes.Private, "San Juan", code, Now));
        Assert.Throws<ArgumentException>(() => Prospect.Register(Guid.NewGuid(), "Ana", "ana@mail.com", "12345678", "987654321", "Luis",
            ProspectStages.Secondary, 6, ProspectSchoolTypes.Private, "San Juan", code, Now));
        Assert.Throws<ArgumentException>(() => Prospect.Register(Guid.NewGuid(), "Ana", "no-es-correo", "12345678", "987654321", "Luis",
            ProspectStages.Primary, 3, ProspectSchoolTypes.Private, "San Juan", code, Now));
        Assert.Throws<ArgumentException>(() => Prospect.Register(Guid.NewGuid(), "Ana", "ana@mail.com", "1234", "987654321", "Luis",
            ProspectStages.Primary, 3, ProspectSchoolTypes.Private, "San Juan", code, Now));
    }

    [Fact]
    public void Register_IsPendingWithAccessCodeValidOneMonth()
    {
        var prospect = Prospect.Register(Guid.NewGuid(), "Ana", "Ana@Mail.com", "12345678", "987654321", "Luis", ProspectStages.Primary, 3,
            ProspectSchoolTypes.National, "San Juan", ProspectAccessCodes.Generate(), Now);

        Assert.Equal(ProspectStatuses.Registered, prospect.Status);
        Assert.Equal("ana@mail.com", prospect.GuardianEmail);
        Assert.Equal(Now.AddMonths(1), prospect.AccessCodeExpiresAt);
    }

    [Fact]
    public void QuestionValidation_RequiresFourOptionsAndAValidMaterial()
    {
        var options = new List<string> { "A", "B", "C" };
        Assert.Throws<ArgumentException>(() => ProspectQuestion.Validate(new ProspectQuestionContent(ProspectStages.Primary, 2,
            ProspectSchoolTypes.Private, "basic", "¿Cuánto es 2+2?", options, 0, ProspectMaterialKinds.None, null, null)));

        options.Add("4");
        Assert.Throws<ArgumentException>(() => ProspectQuestion.Validate(new ProspectQuestionContent(ProspectStages.Primary, 2,
            ProspectSchoolTypes.Private, "basic", "¿Cuánto es 2+2?", options, 0, ProspectMaterialKinds.Image, null, "javascript:alert(1)")));
        Assert.Throws<ArgumentException>(() => ProspectQuestion.Validate(new ProspectQuestionContent(ProspectStages.Primary, 2,
            ProspectSchoolTypes.Private, "basic", "¿Cuánto es 2+2?", options, 0, ProspectMaterialKinds.Image, null, "ftp://x.test/a.png")));

        ProspectQuestion.Validate(new ProspectQuestionContent(ProspectStages.Primary, 2, ProspectSchoolTypes.Private, "basic",
            "¿Cuánto es 2+2?", options, 3, ProspectMaterialKinds.Image, null, "https://x.test/a.png"));
    }

    [Fact]
    public void ExamToken_OnlyValidForItsAttempt_UntilTheGraceAfterTheEnd()
    {
        var tokens = new AulaVirtual.Modules.Exams.Application.Prospects.ProspectExamTokens("test-secret-for-unit-tests");
        var attemptId = Guid.NewGuid();
        var endsAt = Now.AddHours(1);
        var token = tokens.Issue(attemptId, endsAt);

        Assert.True(tokens.IsValid(token, attemptId, Now));
        Assert.True(tokens.IsValid(token, attemptId, endsAt.AddHours(2)), "still valid to close an expired exam");
        Assert.False(tokens.IsValid(token, Guid.NewGuid(), Now), "another attempt");
        Assert.False(tokens.IsValid(token + "x", attemptId, Now), "tampered signature");
        Assert.False(tokens.IsValid(token, attemptId, endsAt.AddDays(2)), "expired");
        Assert.False(tokens.IsValid(null, attemptId, Now), "missing");
        Assert.False(new AulaVirtual.Modules.Exams.Application.Prospects.ProspectExamTokens("").IsValid(token, attemptId, Now), "no secret");
    }

    [Fact]
    public void Attempt_NeedsTwentyQuestions_AndExpiresAnHourAfterStart()
    {
        var questions = new List<(Guid QuestionId, string Level)>();
        foreach (var level in ProspectLevels.All)
            for (var index = 0; index < ProspectRules.QuestionsPerLevel; index++)
                questions.Add((Guid.NewGuid(), level));

        Assert.Throws<ArgumentException>(() => ProspectAttempt.Start(Guid.NewGuid(), Guid.NewGuid(), questions.Take(19).ToArray(), Now));

        var attempt = ProspectAttempt.Start(Guid.NewGuid(), Guid.NewGuid(), questions, Now);
        Assert.False(attempt.IsExpired(Now.AddMinutes(59)));
        Assert.True(attempt.IsExpired(Now.AddHours(1)));
    }
}
