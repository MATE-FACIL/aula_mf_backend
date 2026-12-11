using AulaVirtual.Modules.Courses.Application.Offerings;
using AulaVirtual.Modules.Enrollments.Application;
using AulaVirtual.Modules.Exams.Application.Assignments;
using AulaVirtual.Modules.Exams.Domain.Assignments;
using AulaVirtual.Modules.Users.Application.Abstractions;
using AulaVirtual.SharedKernel.Application.Storage;

namespace AulaVirtual.Modules.Exams.Tests;

public sealed class AssignmentDomainTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Teacher = Guid.NewGuid();
    private static readonly Guid Student = Guid.NewGuid();

    private static Assignment Make(int dueInHours = 24, string? title = "  Tarea 1 ") =>
        Assignment.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Teacher, title, "  Resuelve la guía  ", Noon.AddHours(dueInHours), true, Noon);

    private static SubmissionContent Text(string text = "Mi respuesta") => new(text, null, null, null, null);

    [Fact]
    public void Create_Trims_AndRejectsMissingTitleDeadlineOrTooLongText()
    {
        var assignment = Make();
        Assert.Equal("Tarea 1", assignment.Title);
        Assert.Equal("Resuelve la guía", assignment.Instructions);
        Assert.Throws<ArgumentException>(() => Make(title: " "));
        Assert.Throws<ArgumentException>(() => Make(title: new string('a', AssignmentRules.MaxTitleLength + 1)));
        Assert.Throws<ArgumentException>(() => Assignment.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Teacher, "T", null, default, true, Noon));
        Assert.Throws<ArgumentException>(() => Assignment.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Teacher, "T",
            new string('x', AssignmentRules.MaxInstructionsLength + 1), Noon, true, Noon));
    }

    [Fact]
    public void Gate_FirstDeliveryAlwaysAllowed_ResubmitOnlyOnTimeAndUngraded()
    {
        var assignment = Make(dueInHours: 1);
        Assert.Equal(SubmissionGate.First, assignment.GateFor(null, Noon));
        // Even after the deadline the first delivery is accepted (it will be flagged late).
        Assert.Equal(SubmissionGate.First, assignment.GateFor(null, Noon.AddDays(3)));

        var submission = AssignmentSubmission.Start(Guid.NewGuid(), assignment, Student, Text(), Noon);
        Assert.Equal(SubmissionGate.Resubmit, assignment.GateFor(submission, Noon.AddMinutes(59)));
        Assert.Equal(SubmissionGate.Resubmit, assignment.GateFor(submission, Noon.AddHours(1)));
        Assert.Equal(SubmissionGate.Closed, assignment.GateFor(submission, Noon.AddHours(1).AddSeconds(1)));

        submission.Grade(15m, null, Teacher, Noon.AddMinutes(30));
        Assert.Equal(SubmissionGate.Graded, assignment.GateFor(submission, Noon.AddMinutes(31)));
    }

    [Fact]
    public void Submission_FlagsALateDelivery_AndCountsVersions()
    {
        var assignment = Make(dueInHours: 1);
        var onTime = AssignmentSubmission.Start(Guid.NewGuid(), assignment, Student, Text(), Noon);
        Assert.False(onTime.IsLate);
        Assert.Equal(1, onTime.Version);
        onTime.Resubmit(assignment, Text("Otra"), Noon.AddMinutes(30));
        Assert.Equal(2, onTime.Version);
        Assert.Equal("Otra", onTime.Text);
        Assert.Equal(Noon, onTime.FirstSubmittedAt);
        Assert.Equal(Noon.AddMinutes(30), onTime.SubmittedAt);

        var late = AssignmentSubmission.Start(Guid.NewGuid(), assignment, Student, Text(), Noon.AddHours(2));
        Assert.True(late.IsLate);
        Assert.Throws<InvalidOperationException>(() => late.Resubmit(assignment, Text("Tarde otra vez"), Noon.AddHours(2)));
    }

    [Fact]
    public void Content_NeedsTextOrFile_AndAFileMustBeValid()
    {
        var assignment = Make();
        Assert.Throws<ArgumentException>(() => AssignmentSubmission.Start(Guid.NewGuid(), assignment, Student, new SubmissionContent("  ", null, null, null, null), Noon));
        Assert.Throws<ArgumentException>(() => AssignmentSubmission.Start(Guid.NewGuid(), assignment, Student,
            new SubmissionContent(new string('x', AssignmentRules.MaxTextLength + 1), null, null, null, null), Noon));

        var fileOnly = AssignmentSubmission.Start(Guid.NewGuid(), assignment, Student,
            new SubmissionContent(null, Guid.NewGuid(), @"C:\Users\ana\tarea.pdf", "application/pdf", 1000), Noon);
        Assert.Null(fileOnly.Text);
        Assert.Equal("tarea.pdf", fileOnly.FileName);

        Assert.Throws<ArgumentException>(() => AssignmentSubmission.Start(Guid.NewGuid(), assignment, Student,
            new SubmissionContent(null, Guid.NewGuid(), "a.exe", "application/x-msdownload", 10), Noon));
        Assert.Throws<ArgumentException>(() => AssignmentSubmission.Start(Guid.NewGuid(), assignment, Student,
            new SubmissionContent(null, Guid.NewGuid(), "a.pdf", "application/pdf", AssignmentRules.MaxFileBytes + 1), Noon));
        Assert.Throws<ArgumentException>(() => AssignmentSubmission.Start(Guid.NewGuid(), assignment, Student,
            new SubmissionContent(null, Guid.NewGuid(), "a.pdf", "application/pdf", 0), Noon));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(20, 20)]
    [InlineData(13.25, 13.3)]
    public void Grade_IsOutOfTwenty_WithOneDecimal(double score, double expected)
    {
        var assignment = Make();
        var submission = AssignmentSubmission.Start(Guid.NewGuid(), assignment, Student, Text(), Noon);
        submission.Grade((decimal)score, "  Bien  ", Teacher, Noon);
        Assert.Equal((decimal)expected, submission.Score);
        Assert.Equal("Bien", submission.Feedback);
        Assert.True(submission.IsGraded);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(20.1)]
    public void Grade_RejectsAScoreOutsideZeroToTwenty(double score)
    {
        var submission = AssignmentSubmission.Start(Guid.NewGuid(), Make(), Student, Text(), Noon);
        Assert.Throws<ArgumentException>(() => submission.Grade((decimal)score, null, Teacher, Noon));
        Assert.Throws<ArgumentException>(() => submission.Grade(null, null, Teacher, Noon));
        Assert.False(submission.IsGraded);
    }

    [Fact]
    public void Versions_KeepEveryDelivery()
    {
        var assignment = Make();
        var submission = AssignmentSubmission.Start(Guid.NewGuid(), assignment, Student, Text("uno"), Noon);
        var first = submission.ToVersion(Guid.NewGuid());
        submission.Resubmit(assignment, Text("dos"), Noon.AddMinutes(5));
        var second = submission.ToVersion(Guid.NewGuid());
        Assert.Equal((1, "uno"), (first.Version, first.Text));
        Assert.Equal((2, "dos"), (second.Version, second.Text));
        Assert.Equal(submission.Id, second.SubmissionId);
    }

    [Fact]
    public void FileTypes_AreOnlyPdfImagesAndZip()
    {
        foreach (var type in new[] { "application/pdf", "image/png", "image/jpeg", "image/webp", "application/zip", "application/x-zip-compressed", "IMAGE/PNG" })
            Assert.True(AssignmentRules.IsAllowedType(type), type);
        foreach (var type in new[] { "text/html", "application/javascript", "video/mp4", "application/x-msdownload", "", null })
            Assert.False(AssignmentRules.IsAllowedType(type), type);
    }

    [Fact]
    public void ObjectKey_IncludesTheStudent_AndIsAcceptedByTheStorageRules()
    {
        var assignment = Guid.NewGuid();
        var one = FileObjectKeys.AssignmentSubmission(assignment, Student, Guid.NewGuid());
        FileObjectKeys.Validate(one);
        Assert.Contains(Student.ToString("N"), one);
        Assert.NotEqual(one, FileObjectKeys.AssignmentSubmission(assignment, Guid.NewGuid(), Guid.NewGuid()));
    }
}

public sealed class AssignmentUseCaseTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Offering = Guid.NewGuid();
    private static readonly Guid Course = Guid.NewGuid();
    private static readonly Guid Teacher = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Beto = Guid.NewGuid();
    private static readonly Guid Outsider = Guid.NewGuid();
    private static readonly Guid OtherTeacher = Guid.NewGuid();

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // One fake for every cross-module contract: Ana and Beto are enrolled in the group; Teacher teaches it.
    private sealed class Fakes : IStudentCourseAccess, IOfferingDirectory, ITeachingDirectory, IEnrollmentRoster, IUserDirectory
    {
        public Task<bool> CanStudyAsync(Guid studentUserId, Guid courseId, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<IReadOnlyList<Guid>> GetActiveOfferingIdsAsync(Guid studentUserId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>(studentUserId == Ana || studentUserId == Beto ? [Offering] : []);

        public Task<OfferingSummary?> GetAsync(Guid offeringId, CancellationToken cancellationToken) =>
            Task.FromResult<OfferingSummary?>(new OfferingSummary(offeringId, Course, "Álgebra", "Grupo A", 8, true));

        public Task<IReadOnlyList<OfferingSummary>> GetManyAsync(IReadOnlyCollection<Guid> offeringIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OfferingSummary>>(offeringIds.Select(id => new OfferingSummary(id, Course, "Álgebra", "Grupo A", 8, true)).ToArray());

        public Task<IReadOnlyList<OfferingSummary>> ListAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<TeacherGroup>> GetGroupsAsync(Guid teacherUserId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TeacherGroup>>(teacherUserId == Teacher
                ? [new TeacherGroup(Offering, Course, "Álgebra", "Grupo A", true, 8, 10, null, null)]
                : []);

        public Task<IReadOnlyList<GroupSession>?> GetGroupSessionsAsync(Guid teacherUserId, Guid offeringId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> GetActiveStudentIdsAsync(Guid courseOfferingId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>([Ana, Beto]);

        public Task<IReadOnlyDictionary<Guid, int>> CountActiveAsync(IReadOnlyCollection<Guid> courseOfferingIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, int>>(courseOfferingIds.ToDictionary(id => id, _ => 2));

        public Task<UserSearchPage> SearchAsync(UserSearchQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        Task<UserSummary?> IUserDirectory.GetAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<UserSummary?>(Summary(userId));

        // Same signature as IOfferingDirectory.GetManyAsync: the users' one is implemented explicitly.
        Task<IReadOnlyList<UserSummary>> IUserDirectory.GetManyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<UserSummary>>(userIds.Select(Summary).ToArray());

        public Task<int> CountAsync(DateTimeOffset? createdSince, CancellationToken cancellationToken) => throw new NotSupportedException();

        private static UserSummary Summary(Guid id) =>
            new(id, id == Ana ? "Ana" : id == Beto ? "Beto" : "Otro", "Pérez", null, null, null, null, Noon, 0);
    }

    private sealed class MemoryStorage : IFileStorage
    {
        public Dictionary<string, FileObjectInfo> Objects { get; } = [];
        public List<string> Deleted { get; } = [];

        /// <summary>Pretends the browser uploaded the file with the grant.</summary>
        public void Put(string key, string contentType, long size) =>
            Objects[key] = new FileObjectInfo(key, FileVisibility.Private, contentType, size, Noon);

        public Task<StoredObject> StoreAsync(StoreFileRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteAsync(string objectKey, FileVisibility visibility, CancellationToken cancellationToken = default)
        {
            Deleted.Add(objectKey);
            Objects.Remove(objectKey);
            return Task.CompletedTask;
        }

        public Task<FileObjectInfo?> GetInfoAsync(string objectKey, FileVisibility visibility, CancellationToken cancellationToken = default) =>
            Task.FromResult(Objects.GetValueOrDefault(objectKey));

        public Uri? GetPublicUrl(string objectKey) => null;

        public Task<Uri> GetPrivateDownloadUrlAsync(string objectKey, TimeSpan expiresIn, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Uri("https://files.example/" + objectKey + "?signed=1"));

        public Task<DirectUploadGrant> CreateDirectUploadAsync(DirectUploadRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DirectUploadGrant(new Uri("https://files.example/" + request.ObjectKey), "PUT",
                new Dictionary<string, string> { ["Content-Type"] = request.ContentType }, Noon.AddMinutes(15)));
    }

    private sealed class MemoryRepository : IAssignmentRepository
    {
        public List<Assignment> Assignments { get; } = [];
        public List<AssignmentSubmission> Submissions { get; } = [];
        public List<AssignmentSubmissionVersion> Versions { get; } = [];
        public bool NextSaveLosesTheRace { get; set; }

        public Task<Assignment?> GetAsync(Guid assignmentId, CancellationToken cancellationToken) =>
            Task.FromResult(Assignments.FirstOrDefault(item => item.Id == assignmentId));

        public Task<IReadOnlyList<Assignment>> ListByOfferingAsync(Guid offeringId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Assignment>>(Assignments.Where(item => item.OfferingId == offeringId).OrderBy(item => item.DueAt).ToArray());

        public Task<IReadOnlyList<Assignment>> ListPublishedAsync(IReadOnlyCollection<Guid> offeringIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Assignment>>(Assignments.Where(item => item.IsPublished && offeringIds.Contains(item.OfferingId)).OrderBy(item => item.DueAt).ToArray());

        public Task<IReadOnlyDictionary<Guid, AssignmentCounts>> CountAsync(IReadOnlyCollection<Guid> assignmentIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, AssignmentCounts>>(assignmentIds.ToDictionary(id => id, id =>
                new AssignmentCounts(Submissions.Count(item => item.AssignmentId == id), Submissions.Count(item => item.AssignmentId == id && item.IsGraded))));

        public Task<IReadOnlyList<AssignmentSubmission>> GetSubmissionsAsync(Guid assignmentId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AssignmentSubmission>>(Submissions.Where(item => item.AssignmentId == assignmentId).ToArray());

        public Task<IReadOnlyList<AssignmentSubmission>> GetSubmissionsOfStudentAsync(Guid studentUserId, IReadOnlyCollection<Guid> assignmentIds,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AssignmentSubmission>>(Submissions.Where(item => item.StudentUserId == studentUserId && assignmentIds.Contains(item.AssignmentId)).ToArray());

        public Task<AssignmentSubmission?> GetSubmissionAsync(Guid assignmentId, Guid studentUserId, CancellationToken cancellationToken) =>
            Task.FromResult(Submissions.FirstOrDefault(item => item.AssignmentId == assignmentId && item.StudentUserId == studentUserId));

        public Task<IReadOnlyList<AssignmentSubmissionVersion>> GetVersionsAsync(Guid submissionId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AssignmentSubmissionVersion>>(Versions.Where(item => item.SubmissionId == submissionId).OrderBy(item => item.Version).ToArray());

        public Task<bool> AnySubmissionAsync(Guid assignmentId, CancellationToken cancellationToken) =>
            Task.FromResult(Submissions.Any(item => item.AssignmentId == assignmentId));

        public void Add(Assignment assignment) => Assignments.Add(assignment);

        public void Add(AssignmentSubmission submission) => Submissions.Add(submission);

        public void Add(AssignmentSubmissionVersion version) => Versions.Add(version);

        public void Remove(Assignment assignment) => Assignments.Remove(assignment);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> TrySaveAsync(CancellationToken cancellationToken)
        {
            if (!NextSaveLosesTheRace) return Task.FromResult(true);
            NextSaveLosesTheRace = false;
            return Task.FromResult(false);
        }
    }

    private sealed class World
    {
        public Clock Clock { get; } = new(Noon);
        public MemoryRepository Repository { get; } = new();
        public MemoryStorage Storage { get; } = new();
        public Fakes Directory { get; } = new();
        public TeacherAssignmentUseCases Teacher { get; }
        public StudentAssignmentUseCases Student { get; }

        public World(bool withStorage = true)
        {
            var files = new AssignmentFiles(withStorage ? Storage : null);
            Teacher = new TeacherAssignmentUseCases(Repository, Directory, Directory, Directory, files, Clock);
            Student = new StudentAssignmentUseCases(Repository, Directory, Directory, files, Clock);
        }

        public async Task<Guid> PublishAsync(int dueInHours = 24, bool published = true)
        {
            var result = await Teacher.CreateAsync(AssignmentUseCaseTests.Teacher, Offering,
                new AssignmentInput("Tarea 1", "Haz la guía", Noon.AddHours(dueInHours), published), default);
            Assert.Equal(AssignmentResultStatus.Ok, result.Status);
            return result.Value!.Id;
        }

        /// <summary>The whole upload dance for one student: grant, "PUT" to storage, deliver.</summary>
        public async Task<AssignmentOutcome<StudentAssignmentDetailView>> DeliverFileAsync(Guid student, Guid assignmentId, string type = "application/pdf",
            long size = 5000, string? text = null)
        {
            var grant = await Student.GrantUploadAsync(student, assignmentId, new UploadInput(type, size), default);
            Assert.Equal(AssignmentResultStatus.Ok, grant.Status);
            Storage.Put(AssignmentFiles.Key(assignmentId, student, grant.Value!.FileId), type, size);
            return await Student.SubmitAsync(student, assignmentId, new SubmitInput(text, grant.Value.FileId, "informe.pdf"), default);
        }
    }

    // ─── Teacher ───────────────────────────────────────────────────────

    [Fact]
    public async Task Teacher_PublishesForHisGroup_AndAnotherTeacherSeesNothing()
    {
        var world = new World();
        var id = await world.PublishAsync();

        var mine = await world.Teacher.ListAsync(Teacher, Offering, default);
        Assert.Equal(AssignmentResultStatus.Ok, mine.Status);
        var row = Assert.Single(mine.Value!);
        Assert.Equal((id, 0, 2), (row.Id, row.Submitted, row.Enrolled));

        // A teacher who is not assigned: a 404 for the group and for the assignment, never a hint that it exists.
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Teacher.ListAsync(OtherTeacher, Offering, default)).Status);
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Teacher.GetAsync(OtherTeacher, id, default)).Status);
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Teacher.SubmissionsAsync(OtherTeacher, id, default)).Status);
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Teacher.GradeAsync(OtherTeacher, id, Ana, new GradeInput(10, null), default)).Status);
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Teacher.CreateAsync(OtherTeacher, Offering,
            new AssignmentInput("X", null, Noon.AddDays(1), true), default)).Status);
        // A student is not a teacher either.
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Teacher.GetAsync(Ana, id, default)).Status);
    }

    [Fact]
    public async Task Teacher_CreateRejectsInvalidInput_WithoutSavingAnything()
    {
        var world = new World();
        var result = await world.Teacher.CreateAsync(Teacher, Offering, new AssignmentInput(" ", null, Noon.AddDays(1), true), default);
        Assert.Equal(AssignmentResultStatus.Invalid, result.Status);
        Assert.Empty(world.Repository.Assignments);
        Assert.Equal(AssignmentResultStatus.Invalid, (await world.Teacher.CreateAsync(Teacher, Offering, new AssignmentInput("T", null, null, true), default)).Status);
    }

    [Fact]
    public async Task Teacher_CannotDeleteOrUnpublishOnceAStudentDelivered()
    {
        var world = new World();
        var id = await world.PublishAsync();
        Assert.Equal(AssignmentResultStatus.Ok, (await world.Student.SubmitAsync(Ana, id, new SubmitInput("hola", null, null), default)).Status);

        Assert.Equal(AssignmentResultStatus.Conflict, (await world.Teacher.DeleteAsync(Teacher, id, default)).Status);
        Assert.Equal(AssignmentResultStatus.Conflict, (await world.Teacher.UpdateAsync(Teacher, id, new AssignmentInput("Tarea 1", null, Noon.AddDays(1), false), default)).Status);
        Assert.Equal(AssignmentResultStatus.Ok, (await world.Teacher.UpdateAsync(Teacher, id, new AssignmentInput("Tarea 1 bis", null, Noon.AddDays(2), true), default)).Status);
        Assert.Single(world.Repository.Assignments);
    }

    [Fact]
    public async Task Teacher_DeletesAnAssignmentNobodyDelivered()
    {
        var world = new World();
        var id = await world.PublishAsync();
        Assert.Equal(AssignmentResultStatus.Ok, (await world.Teacher.DeleteAsync(Teacher, id, default)).Status);
        Assert.Empty(world.Repository.Assignments);
    }

    [Fact]
    public async Task Teacher_SeesEveryStudent_OpensTheDelivery_AndGrades()
    {
        var world = new World();
        var id = await world.PublishAsync();
        Assert.Equal(AssignmentResultStatus.Ok, (await world.DeliverFileAsync(Ana, id, text: "mi respuesta")).Status);

        var roster = (await world.Teacher.SubmissionsAsync(Teacher, id, default)).Value!;
        Assert.Equal(["Ana Pérez", "Beto Pérez"], roster.Students.Select(row => row.FullName));
        Assert.Equal(["submitted", "not_submitted"], roster.Students.Select(row => row.Status));
        Assert.Equal("informe.pdf", roster.Students[0].FileName);
        Assert.Null(roster.AverageScore);

        var detail = await world.Teacher.SubmissionAsync(Teacher, id, Ana, default);
        Assert.Equal("mi respuesta", detail.Value!.Submission.Text);
        Assert.StartsWith("https://files.example/assignments/", detail.Value.Submission.File!.Url);
        Assert.Single(detail.Value.Versions);

        // Beto has not delivered: nothing to open or grade.
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Teacher.SubmissionAsync(Teacher, id, Beto, default)).Status);
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Teacher.GradeAsync(Teacher, id, Beto, new GradeInput(10, null), default)).Status);

        Assert.Equal(AssignmentResultStatus.Invalid, (await world.Teacher.GradeAsync(Teacher, id, Ana, new GradeInput(25, null), default)).Status);
        var graded = await world.Teacher.GradeAsync(Teacher, id, Ana, new GradeInput(17.5m, "Muy bien"), default);
        Assert.Equal((17.5m, "Muy bien"), (graded.Value!.Submission.Score, graded.Value.Submission.Feedback));

        roster = (await world.Teacher.SubmissionsAsync(Teacher, id, default)).Value!;
        Assert.Equal("graded", roster.Students[0].Status);
        Assert.Equal(17.5m, roster.AverageScore);
        Assert.Equal((1, 1), (roster.Assignment.Submitted, roster.Assignment.Graded));
    }

    // ─── Student ───────────────────────────────────────────────────────

    [Fact]
    public async Task Student_SeesOnlyPublishedAssignmentsOfHisOwnGroup()
    {
        var world = new World();
        var published = await world.PublishAsync();
        await world.PublishAsync(published: false);

        var mine = await world.Student.ListAsync(Ana, default);
        var row = Assert.Single(mine);
        Assert.Equal((published, "pending", "Álgebra"), (row.Id, row.Status, row.CourseTitle));

        // Not enrolled: an empty list, and a 404 for every action on the assignment.
        Assert.Empty(await world.Student.ListAsync(Outsider, default));
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Student.GetAsync(Outsider, published, default)).Status);
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Student.SubmitAsync(Outsider, published, new SubmitInput("hola", null, null), default)).Status);
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Student.GrantUploadAsync(Outsider, published, new UploadInput("application/pdf", 10), default)).Status);
        // A draft is invisible even to a student of the group.
        var draft = world.Repository.Assignments.Single(item => !item.IsPublished).Id;
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Student.GetAsync(Ana, draft, default)).Status);
        Assert.Equal(AssignmentResultStatus.NotFound, (await world.Student.SubmitAsync(Ana, draft, new SubmitInput("hola", null, null), default)).Status);
    }

    [Fact]
    public async Task Student_DeliversText_AndEachStudentHasHisOwnDelivery()
    {
        var world = new World();
        var id = await world.PublishAsync();
        var delivered = await world.Student.SubmitAsync(Ana, id, new SubmitInput("  respuesta de Ana  ", null, null), default);
        Assert.Equal("submitted", delivered.Value!.Status);
        Assert.Equal("respuesta de Ana", delivered.Value.Submission!.Text);

        // Beto sees no delivery from Ana: everything starts from the caller's id.
        var betos = await world.Student.GetAsync(Beto, id, default);
        Assert.Null(betos.Value!.Submission);
        Assert.Equal("pending", betos.Value.Status);
        Assert.Equal("submitted", (await world.Student.ListAsync(Ana, default)).Single().Status);
        Assert.Equal("pending", (await world.Student.ListAsync(Beto, default)).Single().Status);
    }

    [Fact]
    public async Task Student_NeedsTextOrAFile()
    {
        var world = new World();
        var id = await world.PublishAsync();
        Assert.Equal(AssignmentResultStatus.Invalid, (await world.Student.SubmitAsync(Ana, id, new SubmitInput("   ", null, null), default)).Status);
        Assert.Empty(world.Repository.Submissions);
    }

    [Fact]
    public async Task Student_ResubmitsBeforeTheDeadline_AndTheHistoryKeepsEveryVersion()
    {
        var world = new World();
        var id = await world.PublishAsync(dueInHours: 2);
        await world.Student.SubmitAsync(Ana, id, new SubmitInput("uno", null, null), default);
        world.Clock.Now = Noon.AddHours(1);
        var second = await world.Student.SubmitAsync(Ana, id, new SubmitInput("dos", null, null), default);
        Assert.Equal((2, "dos"), (second.Value!.Submission!.Version, second.Value.Submission.Text));

        Assert.Single(world.Repository.Submissions);
        var detail = await world.Teacher.SubmissionAsync(Teacher, id, Ana, default);
        Assert.Equal([2, 1], detail.Value!.Versions.Select(item => item.Version));
        Assert.Equal(["dos", "uno"], detail.Value.Versions.Select(item => item.Text));
    }

    [Fact]
    public async Task Student_SendingTheSameContentAgain_ChangesNothing()
    {
        var world = new World();
        var id = await world.PublishAsync();
        await world.Student.SubmitAsync(Ana, id, new SubmitInput("igual", null, null), default);
        var again = await world.Student.SubmitAsync(Ana, id, new SubmitInput("igual", null, null), default);
        Assert.Equal(AssignmentResultStatus.Ok, again.Status);
        Assert.Equal(1, again.Value!.Submission!.Version);
        Assert.Single(world.Repository.Versions);
    }

    [Fact]
    public async Task Student_AfterTheDeadline_FirstDeliveryIsLate_ButNothingCanChange()
    {
        var world = new World();
        var id = await world.PublishAsync(dueInHours: 1);
        world.Clock.Now = Noon.AddHours(5);

        var detail = await world.Student.GetAsync(Ana, id, default);
        Assert.Equal(("overdue", true), (detail.Value!.Status, detail.Value.CanSubmit));
        Assert.Contains("tardía", detail.Value.Notice);

        var late = await world.Student.SubmitAsync(Ana, id, new SubmitInput("tarde", null, null), default);
        Assert.Equal(AssignmentResultStatus.Ok, late.Status);
        Assert.True(late.Value!.Submission!.IsLate);
        Assert.Equal(("submitted", false), (late.Value.Status, late.Value.CanSubmit));
        Assert.Equal(AssignmentResultStatus.Conflict, (await world.Student.SubmitAsync(Ana, id, new SubmitInput("otra", null, null), default)).Status);
        Assert.Equal(AssignmentResultStatus.Conflict, (await world.Student.GrantUploadAsync(Ana, id, new UploadInput("application/pdf", 10), default)).Status);
        Assert.Single(world.Repository.Versions);
    }

    [Fact]
    public async Task Student_CannotChangeAGradedDelivery()
    {
        var world = new World();
        var id = await world.PublishAsync();
        await world.Student.SubmitAsync(Ana, id, new SubmitInput("hola", null, null), default);
        await world.Teacher.GradeAsync(Teacher, id, Ana, new GradeInput(14, "ok"), default);

        var detail = (await world.Student.GetAsync(Ana, id, default)).Value!;
        Assert.Equal(("graded", false, 14m), (detail.Status, detail.CanSubmit, detail.Submission!.Score));
        Assert.Equal(AssignmentResultStatus.Conflict, (await world.Student.SubmitAsync(Ana, id, new SubmitInput("cambio", null, null), default)).Status);
        Assert.Equal(14m, (await world.Student.ListAsync(Ana, default)).Single().Score);
    }

    [Fact]
    public async Task File_UploadsWithAGrant_AndTheSizeAndTypeComeFromStorage()
    {
        var world = new World();
        var id = await world.PublishAsync();
        var delivered = await world.DeliverFileAsync(Ana, id, "application/pdf", 4096);
        var file = delivered.Value!.Submission!.File!;
        Assert.Equal(("informe.pdf", "application/pdf", 4096L), (file.Name, file.ContentType, file.Size));
        Assert.Contains(Ana.ToString("N"), file.Url);
    }

    [Theory]
    [InlineData("text/html", 100)]
    [InlineData("application/x-msdownload", 100)]
    [InlineData("application/pdf", 0)]
    [InlineData("application/pdf", 10485761)]
    public async Task File_TheGrantIsRefusedForABadTypeOrSize(string type, long size)
    {
        var world = new World();
        var id = await world.PublishAsync();
        var grant = await world.Student.GrantUploadAsync(Ana, id, new UploadInput(type, size), default);
        Assert.Equal(AssignmentResultStatus.Invalid, grant.Status);
    }

    [Fact]
    public async Task File_AnObjectBiggerThanAllowed_IsRejectedAndDeleted()
    {
        var world = new World();
        var id = await world.PublishAsync();
        var grant = (await world.Student.GrantUploadAsync(Ana, id, new UploadInput("application/pdf", 1000), default)).Value!;
        // The browser lied: the real object is huge.
        world.Storage.Put(AssignmentFiles.Key(id, Ana, grant.FileId), "application/pdf", AssignmentRules.MaxFileBytes + 1);
        var result = await world.Student.SubmitAsync(Ana, id, new SubmitInput(null, grant.FileId, "a.pdf"), default);
        Assert.Equal(AssignmentResultStatus.Invalid, result.Status);
        Assert.Single(world.Storage.Deleted);
        Assert.Empty(world.Repository.Submissions);
    }

    [Fact]
    public async Task File_NotUploadedOrFromAnotherStudent_IsRejected()
    {
        var world = new World();
        var id = await world.PublishAsync();
        // The grant was never used.
        var unused = (await world.Student.GrantUploadAsync(Ana, id, new UploadInput("application/pdf", 1000), default)).Value!;
        Assert.Equal(AssignmentResultStatus.Invalid, (await world.Student.SubmitAsync(Ana, id, new SubmitInput(null, unused.FileId, "a.pdf"), default)).Status);

        // Ana uploads; Beto tries to attach her file id: it does not exist under HIS key.
        var anas = (await world.Student.GrantUploadAsync(Ana, id, new UploadInput("application/pdf", 1000), default)).Value!;
        world.Storage.Put(AssignmentFiles.Key(id, Ana, anas.FileId), "application/pdf", 1000);
        var stolen = await world.Student.SubmitAsync(Beto, id, new SubmitInput(null, anas.FileId, "robado.pdf"), default);
        Assert.Equal(AssignmentResultStatus.Invalid, stolen.Status);
        Assert.Empty(world.Repository.Submissions);
        Assert.Equal(AssignmentResultStatus.Invalid, (await world.Student.SubmitAsync(Ana, id, new SubmitInput(null, Guid.Empty, "a.pdf"), default)).Status);
    }

    [Fact]
    public async Task File_ReplacedByANewOne_KeepsTheOldInTheHistory()
    {
        var world = new World();
        var id = await world.PublishAsync(dueInHours: 3);
        var first = await world.DeliverFileAsync(Ana, id, "application/pdf", 1000);
        var firstFile = first.Value!.Submission!.File!.Url;
        world.Clock.Now = Noon.AddHours(1);
        var second = await world.DeliverFileAsync(Ana, id, "image/png", 2000, text: "con imagen");
        Assert.Equal(2, second.Value!.Submission!.Version);
        Assert.NotEqual(firstFile, second.Value.Submission.File!.Url);

        var detail = (await world.Teacher.SubmissionAsync(Teacher, id, Ana, default)).Value!;
        Assert.Equal(["image/png", "application/pdf"], detail.Versions.Select(item => item.File!.ContentType));
        Assert.Empty(world.Storage.Deleted);
    }

    [Fact]
    public async Task File_KeepingTheSameFileWhileEditingTheText_DoesNotAskStorageAgain()
    {
        var world = new World();
        var id = await world.PublishAsync();
        var first = await world.DeliverFileAsync(Ana, id);
        var fileId = world.Repository.Submissions.Single().FileId;
        world.Storage.Objects.Clear();

        var edited = await world.Student.SubmitAsync(Ana, id, new SubmitInput("agrego una nota", fileId, null), default);
        Assert.Equal(AssignmentResultStatus.Ok, edited.Status);
        Assert.Equal((2, "agrego una nota", "informe.pdf"), (edited.Value!.Submission!.Version, edited.Value.Submission.Text, edited.Value.Submission.File!.Name));
        Assert.Equal(fileId, edited.Value.Submission.File!.FileId);
        Assert.Equal(AssignmentResultStatus.Ok, first.Status);
    }

    [Fact]
    public async Task File_WithoutStorage_TextStillWorks_AndAFileIsUnavailable()
    {
        var world = new World(withStorage: false);
        var id = await world.PublishAsync();
        var grant = await world.Student.GrantUploadAsync(Ana, id, new UploadInput("application/pdf", 100), default);
        Assert.Equal(AssignmentResultStatus.Unavailable, grant.Status);
        Assert.Equal(AssignmentResultStatus.Unavailable, (await world.Student.SubmitAsync(Ana, id, new SubmitInput(null, Guid.NewGuid(), "a.pdf"), default)).Status);
        Assert.Equal(AssignmentResultStatus.Ok, (await world.Student.SubmitAsync(Ana, id, new SubmitInput("solo texto", null, null), default)).Status);
    }

    [Fact]
    public async Task Concurrency_TheLoserOfARaceGetsAConflict_AndNoDuplicateRemains()
    {
        var world = new World();
        var id = await world.PublishAsync();
        world.Repository.NextSaveLosesTheRace = true;
        var lost = await world.Student.SubmitAsync(Ana, id, new SubmitInput("a la vez", null, null), default);
        Assert.Equal(AssignmentResultStatus.Conflict, lost.Status);

        // Retrying (after a reload) works once the race is over.
        world.Repository.Submissions.Clear();
        world.Repository.Versions.Clear();
        Assert.Equal(AssignmentResultStatus.Ok, (await world.Student.SubmitAsync(Ana, id, new SubmitInput("a la vez", null, null), default)).Status);
        Assert.Single(world.Repository.Submissions);
    }
}
