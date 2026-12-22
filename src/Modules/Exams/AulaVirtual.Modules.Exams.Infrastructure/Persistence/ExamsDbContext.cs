using AulaVirtual.Modules.Exams.Domain.Assignments;
using AulaVirtual.Modules.Exams.Domain.Diagnostics;
using AulaVirtual.Modules.Exams.Domain.Evaluations;
using AulaVirtual.Modules.Exams.Domain.Practice;
using AulaVirtual.Modules.Exams.Domain.Prospects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Migrations.Internal;

namespace AulaVirtual.Modules.Exams.Infrastructure.Persistence;

public sealed class ExamsDbContext(DbContextOptions<ExamsDbContext> options) : DbContext(options)
{
    public DbSet<Exercise> Exercises => Set<Exercise>();
    public DbSet<ExerciseAttempt> Attempts => Set<ExerciseAttempt>();
    public DbSet<DiagnosticQuestion> DiagnosticQuestions => Set<DiagnosticQuestion>();
    public DbSet<DiagnosticAttempt> DiagnosticAttempts => Set<DiagnosticAttempt>();
    public DbSet<DiagnosticAnswer> DiagnosticAnswers => Set<DiagnosticAnswer>();
    public DbSet<Evaluation> Evaluations => Set<Evaluation>();
    public DbSet<EvaluationQuestion> EvaluationQuestions => Set<EvaluationQuestion>();
    public DbSet<EvaluationAttempt> EvaluationAttempts => Set<EvaluationAttempt>();
    public DbSet<EvaluationAnswer> EvaluationAnswers => Set<EvaluationAnswer>();
    public DbSet<Assignment> Assignments => Set<Assignment>();
    public DbSet<AssignmentSubmission> AssignmentSubmissions => Set<AssignmentSubmission>();
    public DbSet<AssignmentSubmissionVersion> AssignmentSubmissionVersions => Set<AssignmentSubmissionVersion>();
    public DbSet<Prospect> Prospects => Set<Prospect>();
    public DbSet<ProspectQuestion> ProspectQuestions => Set<ProspectQuestion>();
    public DbSet<ProspectAttempt> ProspectAttempts => Set<ProspectAttempt>();
    public DbSet<ProspectAnswer> ProspectAnswers => Set<ProspectAnswer>();
    public DbSet<ProspectReport> ProspectReports => Set<ProspectReport>();
    public DbSet<ProspectQuestionImport> ProspectQuestionImports => Set<ProspectQuestionImport>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(ExamsDbOptions.Schema);

        var exercise = modelBuilder.Entity<Exercise>();
        exercise.ToTable("exercises", ExamsDbOptions.Schema, table =>
        {
            table.HasCheckConstraint("ck_exercises_kind", "kind IN ('multiple_choice', 'numeric')");
            table.HasCheckConstraint("ck_exercises_position", "position >= 1");
            table.HasCheckConstraint("ck_exercises_answer",
                "(kind = 'multiple_choice' AND correct_option IS NOT NULL) OR (kind = 'numeric' AND correct_number IS NOT NULL)");
        });
        exercise.HasKey(item => item.Id).HasName("pk_exercises");
        exercise.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        exercise.Property(item => item.LessonId).HasColumnName("lesson_id").IsRequired();
        exercise.Property(item => item.CourseId).HasColumnName("course_id").IsRequired();
        exercise.Property(item => item.Position).HasColumnName("position").IsRequired();
        exercise.Property(item => item.Kind).HasColumnName("kind").HasMaxLength(20)
            .HasConversion(value => ExerciseKinds.ToCode(value),
                value => value == ExerciseKinds.MultipleChoice ? ExerciseKind.MultipleChoice : ExerciseKind.Numeric)
            .IsRequired();
        exercise.Property(item => item.Prompt).HasColumnName("prompt").HasMaxLength(Exercise.MaxPromptLength).IsRequired();
        exercise.Property(item => item.Options).HasColumnName("options").HasColumnType("text[]").IsRequired();
        exercise.Property(item => item.CorrectOption).HasColumnName("correct_option");
        exercise.Property(item => item.CorrectNumber).HasColumnName("correct_number").HasPrecision(18, 6);
        exercise.Property(item => item.Tolerance).HasColumnName("tolerance").HasPrecision(18, 6).IsRequired();
        exercise.Property(item => item.Explanation).HasColumnName("explanation").HasMaxLength(Exercise.MaxExplanationLength);
        exercise.Property(item => item.IsArchived).HasColumnName("is_archived").IsRequired();
        exercise.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        exercise.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        // A lesson's exercises in order, and the per-lesson counts of active ones.
        exercise.HasIndex(item => new { item.LessonId, item.IsArchived, item.Position }).HasDatabaseName("ix_exercises_lesson_active_position");

        var attempt = modelBuilder.Entity<ExerciseAttempt>();
        attempt.ToTable("exercise_attempts", ExamsDbOptions.Schema);
        attempt.HasKey(item => item.Id).HasName("pk_exercise_attempts");
        attempt.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        attempt.Property(item => item.ExerciseId).HasColumnName("exercise_id").IsRequired();
        attempt.Property(item => item.LessonId).HasColumnName("lesson_id").IsRequired();
        attempt.Property(item => item.CourseId).HasColumnName("course_id").IsRequired();
        attempt.Property(item => item.StudentUserId).HasColumnName("student_user_id").IsRequired();
        attempt.Property(item => item.Answer).HasColumnName("answer").HasMaxLength(Exercise.MaxAnswerLength).IsRequired();
        attempt.Property(item => item.IsCorrect).HasColumnName("is_correct").IsRequired();
        attempt.Property(item => item.AnsweredAt).HasColumnName("answered_at").IsRequired();
        attempt.HasOne<Exercise>().WithMany().HasForeignKey(item => item.ExerciseId)
            .HasConstraintName("fk_exercise_attempts_exercises_exercise_id").OnDelete(DeleteBehavior.Restrict);
        // A student's status per exercise and the attempt limit.
        attempt.HasIndex(item => new { item.StudentUserId, item.ExerciseId }).HasDatabaseName("ix_exercise_attempts_student_exercise");
        // Solved per (student, lesson): progress.
        attempt.HasIndex(item => new { item.StudentUserId, item.LessonId, item.IsCorrect }).HasDatabaseName("ix_exercise_attempts_student_lesson");
        // History, newest first.
        attempt.HasIndex(item => new { item.StudentUserId, item.AnsweredAt })
            .HasDatabaseName("ix_exercise_attempts_student_answered_at").IsDescending(false, true);
        attempt.HasIndex(item => item.ExerciseId).HasDatabaseName("ix_exercise_attempts_exercise");

        ConfigureDiagnostics(modelBuilder);
        ConfigureEvaluations(modelBuilder);
        ConfigureAssignments(modelBuilder);
        ProspectsModelConfiguration.Configure(modelBuilder);
    }

    // Assignments of a group, deliveries and their versions (SCRUM-65/66).
    private static void ConfigureAssignments(ModelBuilder modelBuilder)
    {
        var assignment = modelBuilder.Entity<Assignment>();
        assignment.ToTable("assignments", ExamsDbOptions.Schema);
        assignment.HasKey(item => item.Id).HasName("pk_assignments");
        assignment.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        assignment.Property(item => item.OfferingId).HasColumnName("offering_id").IsRequired();
        assignment.Property(item => item.CourseId).HasColumnName("course_id").IsRequired();
        assignment.Property(item => item.Title).HasColumnName("title").HasMaxLength(AssignmentRules.MaxTitleLength).IsRequired();
        assignment.Property(item => item.Instructions).HasColumnName("instructions").HasMaxLength(AssignmentRules.MaxInstructionsLength).IsRequired();
        assignment.Property(item => item.DueAt).HasColumnName("due_at").IsRequired();
        assignment.Property(item => item.IsPublished).HasColumnName("is_published").IsRequired();
        assignment.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id").IsRequired();
        assignment.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        assignment.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        // A group's assignments by deadline, and the published ones of many groups.
        assignment.HasIndex(item => new { item.OfferingId, item.DueAt }).HasDatabaseName("ix_assignments_offering_due_at");

        var submission = modelBuilder.Entity<AssignmentSubmission>();
        submission.ToTable("assignment_submissions", ExamsDbOptions.Schema, table =>
        {
            table.HasCheckConstraint("ck_assignment_submissions_content", "text IS NOT NULL OR file_id IS NOT NULL");
            table.HasCheckConstraint("ck_assignment_submissions_file",
                "(file_id IS NULL AND file_name IS NULL AND file_content_type IS NULL AND file_size IS NULL) OR " +
                "(file_id IS NOT NULL AND file_name IS NOT NULL AND file_content_type IS NOT NULL AND file_size BETWEEN 1 AND 10485760)");
            table.HasCheckConstraint("ck_assignment_submissions_version", "version >= 1");
            table.HasCheckConstraint("ck_assignment_submissions_graded",
                "(graded_at IS NULL AND score IS NULL AND graded_by_user_id IS NULL) OR " +
                "(graded_at IS NOT NULL AND score IS NOT NULL AND graded_by_user_id IS NOT NULL AND score BETWEEN 0 AND 20)");
        });
        submission.HasKey(item => item.Id).HasName("pk_assignment_submissions");
        submission.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        submission.Property(item => item.AssignmentId).HasColumnName("assignment_id").IsRequired();
        submission.Property(item => item.StudentUserId).HasColumnName("student_user_id").IsRequired();
        submission.Property(item => item.Version).HasColumnName("version").IsRequired();
        submission.Property(item => item.Text).HasColumnName("text").HasMaxLength(AssignmentRules.MaxTextLength);
        submission.Property(item => item.FileId).HasColumnName("file_id");
        submission.Property(item => item.FileName).HasColumnName("file_name").HasMaxLength(AssignmentRules.MaxFileNameLength);
        submission.Property(item => item.FileContentType).HasColumnName("file_content_type").HasMaxLength(100);
        submission.Property(item => item.FileSize).HasColumnName("file_size");
        submission.Property(item => item.FirstSubmittedAt).HasColumnName("first_submitted_at").IsRequired();
        submission.Property(item => item.SubmittedAt).HasColumnName("submitted_at").IsRequired();
        submission.Property(item => item.IsLate).HasColumnName("is_late").IsRequired();
        submission.Property(item => item.Score).HasColumnName("score").HasPrecision(4, 1);
        submission.Property(item => item.Feedback).HasColumnName("feedback").HasMaxLength(AssignmentRules.MaxFeedbackLength);
        submission.Property(item => item.GradedAt).HasColumnName("graded_at");
        submission.Property(item => item.GradedByUserId).HasColumnName("graded_by_user_id");
        submission.Ignore(item => item.IsGraded);
        submission.HasOne<Assignment>().WithMany().HasForeignKey(item => item.AssignmentId)
            .HasConstraintName("fk_assignment_submissions_assignments_assignment_id").OnDelete(DeleteBehavior.Cascade);
        // One delivery per student and assignment: also stops a double first delivery from two tabs.
        submission.HasIndex(item => new { item.AssignmentId, item.StudentUserId }).IsUnique().HasDatabaseName("ux_assignment_submissions_assignment_student");
        // The student's deliveries for the list of their assignments.
        submission.HasIndex(item => item.StudentUserId).HasDatabaseName("ix_assignment_submissions_student");

        var version = modelBuilder.Entity<AssignmentSubmissionVersion>();
        version.ToTable("assignment_submission_versions", ExamsDbOptions.Schema);
        version.HasKey(item => item.Id).HasName("pk_assignment_submission_versions");
        version.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        version.Property(item => item.SubmissionId).HasColumnName("submission_id").IsRequired();
        version.Property(item => item.Version).HasColumnName("version").IsRequired();
        version.Property(item => item.Text).HasColumnName("text").HasMaxLength(AssignmentRules.MaxTextLength);
        version.Property(item => item.FileId).HasColumnName("file_id");
        version.Property(item => item.FileName).HasColumnName("file_name").HasMaxLength(AssignmentRules.MaxFileNameLength);
        version.Property(item => item.FileContentType).HasColumnName("file_content_type").HasMaxLength(100);
        version.Property(item => item.FileSize).HasColumnName("file_size");
        version.Property(item => item.SubmittedAt).HasColumnName("submitted_at").IsRequired();
        version.Property(item => item.IsLate).HasColumnName("is_late").IsRequired();
        version.HasOne<AssignmentSubmission>().WithMany().HasForeignKey(item => item.SubmissionId)
            .HasConstraintName("fk_assignment_submission_versions_submissions_submission_id").OnDelete(DeleteBehavior.Cascade);
        // One row per version: two resubmits at once cannot both claim the same number.
        version.HasIndex(item => new { item.SubmissionId, item.Version }).IsUnique().HasDatabaseName("ux_assignment_submission_versions_submission_version");
    }

    // Evaluations of a group with automatic grading (SCRUM-62).
    private static void ConfigureEvaluations(ModelBuilder modelBuilder)
    {
        var evaluation = modelBuilder.Entity<Evaluation>();
        evaluation.ToTable("evaluations", ExamsDbOptions.Schema, table =>
        {
            table.HasCheckConstraint("ck_evaluations_kind", "kind IN ('weekly', 'midterm', 'final')");
            table.HasCheckConstraint("ck_evaluations_window", "closes_at > opens_at");
            table.HasCheckConstraint("ck_evaluations_duration", "duration_minutes BETWEEN 5 AND 180");
        });
        evaluation.HasKey(item => item.Id).HasName("pk_evaluations");
        evaluation.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        evaluation.Property(item => item.OfferingId).HasColumnName("offering_id").IsRequired();
        evaluation.Property(item => item.CourseId).HasColumnName("course_id").IsRequired();
        evaluation.Property(item => item.Kind).HasColumnName("kind").HasMaxLength(20)
            .HasConversion(value => EvaluationKinds.ToCode(value),
                value => value == EvaluationKinds.Midterm ? EvaluationKind.Midterm : value == EvaluationKinds.Final ? EvaluationKind.Final : EvaluationKind.Weekly)
            .IsRequired();
        evaluation.Property(item => item.Title).HasColumnName("title").HasMaxLength(Evaluation.MaxTitleLength).IsRequired();
        evaluation.Property(item => item.OpensAt).HasColumnName("opens_at").IsRequired();
        evaluation.Property(item => item.ClosesAt).HasColumnName("closes_at").IsRequired();
        evaluation.Property(item => item.DurationMinutes).HasColumnName("duration_minutes").IsRequired();
        evaluation.Property(item => item.IsPublished).HasColumnName("is_published").IsRequired();
        evaluation.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id").IsRequired();
        evaluation.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        evaluation.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        // A group's evaluations in calendar order, and the published ones of many groups.
        evaluation.HasIndex(item => new { item.OfferingId, item.OpensAt }).HasDatabaseName("ix_evaluations_offering_opens_at");

        var question = modelBuilder.Entity<EvaluationQuestion>();
        question.ToTable("evaluation_questions", ExamsDbOptions.Schema, table =>
        {
            table.HasCheckConstraint("ck_evaluation_questions_kind", "kind IN ('multiple_choice', 'numeric')");
            table.HasCheckConstraint("ck_evaluation_questions_position", "position >= 1");
            table.HasCheckConstraint("ck_evaluation_questions_answer",
                "(kind = 'multiple_choice' AND correct_option IS NOT NULL) OR (kind = 'numeric' AND correct_number IS NOT NULL)");
        });
        question.HasKey(item => item.Id).HasName("pk_evaluation_questions");
        question.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        question.Property(item => item.EvaluationId).HasColumnName("evaluation_id").IsRequired();
        question.Property(item => item.Position).HasColumnName("position").IsRequired();
        question.Property(item => item.Competency).HasColumnName("competency").HasMaxLength(30).IsRequired();
        question.Property(item => item.Kind).HasColumnName("kind").HasMaxLength(20)
            .HasConversion(value => ExerciseKinds.ToCode(value),
                value => value == ExerciseKinds.MultipleChoice ? ExerciseKind.MultipleChoice : ExerciseKind.Numeric)
            .IsRequired();
        question.Property(item => item.Prompt).HasColumnName("prompt").HasMaxLength(ExerciseRules.MaxPromptLength).IsRequired();
        question.Property(item => item.Options).HasColumnName("options").HasColumnType("text[]").IsRequired();
        question.Property(item => item.CorrectOption).HasColumnName("correct_option");
        question.Property(item => item.CorrectNumber).HasColumnName("correct_number").HasPrecision(18, 6);
        question.Property(item => item.Tolerance).HasColumnName("tolerance").HasPrecision(18, 6).IsRequired();
        question.Property(item => item.Explanation).HasColumnName("explanation").HasMaxLength(ExerciseRules.MaxExplanationLength);
        question.HasOne<Evaluation>().WithMany().HasForeignKey(item => item.EvaluationId)
            .HasConstraintName("fk_evaluation_questions_evaluations_evaluation_id").OnDelete(DeleteBehavior.Cascade);
        question.HasIndex(item => new { item.EvaluationId, item.Position }).IsUnique().HasDatabaseName("ux_evaluation_questions_evaluation_position");

        var attempt = modelBuilder.Entity<EvaluationAttempt>();
        attempt.ToTable("evaluation_attempts", ExamsDbOptions.Schema, table =>
            table.HasCheckConstraint("ck_evaluation_attempts_submitted",
                "(submitted_at IS NULL AND score IS NULL) OR (submitted_at IS NOT NULL AND score IS NOT NULL AND score BETWEEN 0 AND 20)"));
        attempt.HasKey(item => item.Id).HasName("pk_evaluation_attempts");
        attempt.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        attempt.Property(item => item.EvaluationId).HasColumnName("evaluation_id").IsRequired();
        attempt.Property(item => item.StudentUserId).HasColumnName("student_user_id").IsRequired();
        attempt.Property(item => item.StartedAt).HasColumnName("started_at").IsRequired();
        attempt.Property(item => item.Deadline).HasColumnName("deadline").IsRequired();
        attempt.Property(item => item.SubmittedAt).HasColumnName("submitted_at");
        attempt.Property(item => item.CorrectCount).HasColumnName("correct_count").IsRequired();
        attempt.Property(item => item.QuestionCount).HasColumnName("question_count").IsRequired();
        attempt.Property(item => item.Score).HasColumnName("score").HasPrecision(4, 1);
        attempt.Property(item => item.IsLate).HasColumnName("is_late").IsRequired();
        attempt.Ignore(item => item.IsSubmitted);
        attempt.HasOne<Evaluation>().WithMany().HasForeignKey(item => item.EvaluationId)
            .HasConstraintName("fk_evaluation_attempts_evaluations_evaluation_id").OnDelete(DeleteBehavior.Cascade);
        // One attempt per student and evaluation: also stops a double start from two tabs.
        attempt.HasIndex(item => new { item.EvaluationId, item.StudentUserId }).IsUnique().HasDatabaseName("ux_evaluation_attempts_evaluation_student");
        attempt.HasIndex(item => item.StudentUserId).HasDatabaseName("ix_evaluation_attempts_student");

        var answer = modelBuilder.Entity<EvaluationAnswer>();
        answer.ToTable("evaluation_answers", ExamsDbOptions.Schema);
        answer.HasKey(item => item.Id).HasName("pk_evaluation_answers");
        answer.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        answer.Property(item => item.AttemptId).HasColumnName("attempt_id").IsRequired();
        answer.Property(item => item.QuestionId).HasColumnName("question_id").IsRequired();
        answer.Property(item => item.Competency).HasColumnName("competency").HasMaxLength(30).IsRequired();
        answer.Property(item => item.Answer).HasColumnName("answer").HasMaxLength(ExerciseRules.MaxAnswerLength);
        answer.Property(item => item.IsCorrect).HasColumnName("is_correct").IsRequired();
        answer.HasOne<EvaluationAttempt>().WithMany().HasForeignKey(item => item.AttemptId)
            .HasConstraintName("fk_evaluation_answers_evaluation_attempts_attempt_id").OnDelete(DeleteBehavior.Cascade);
        answer.HasOne<EvaluationQuestion>().WithMany().HasForeignKey(item => item.QuestionId)
            .HasConstraintName("fk_evaluation_answers_evaluation_questions_question_id").OnDelete(DeleteBehavior.Cascade);
        answer.HasIndex(item => new { item.AttemptId, item.QuestionId }).IsUnique().HasDatabaseName("ux_evaluation_answers_attempt_question");
        answer.HasIndex(item => item.QuestionId).HasDatabaseName("ix_evaluation_answers_question");
    }

    // Entry diagnostic (SCRUM-47/48).
    private static void ConfigureDiagnostics(ModelBuilder modelBuilder)
    {
        var question = modelBuilder.Entity<DiagnosticQuestion>();
        question.ToTable("diagnostic_questions", ExamsDbOptions.Schema, table =>
        {
            table.HasCheckConstraint("ck_diagnostic_questions_stage", "stage IN ('primary', 'secondary')");
            table.HasCheckConstraint("ck_diagnostic_questions_level", "level IN ('prebasic', 'basic', 'intermediate', 'advanced')");
            table.HasCheckConstraint("ck_diagnostic_questions_kind", "kind IN ('multiple_choice', 'numeric')");
            table.HasCheckConstraint("ck_diagnostic_questions_position", "position >= 1");
            table.HasCheckConstraint("ck_diagnostic_questions_answer",
                "(kind = 'multiple_choice' AND correct_option IS NOT NULL) OR (kind = 'numeric' AND correct_number IS NOT NULL)");
        });
        question.HasKey(item => item.Id).HasName("pk_diagnostic_questions");
        question.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        question.Property(item => item.Stage).HasColumnName("stage").HasMaxLength(20).IsRequired();
        question.Property(item => item.Level).HasColumnName("level").HasMaxLength(20).IsRequired();
        question.Property(item => item.Topic).HasColumnName("topic").HasMaxLength(DiagnosticQuestion.MaxTopicLength).IsRequired();
        question.Property(item => item.Position).HasColumnName("position").IsRequired();
        question.Property(item => item.Kind).HasColumnName("kind").HasMaxLength(20)
            .HasConversion(value => ExerciseKinds.ToCode(value),
                value => value == ExerciseKinds.MultipleChoice ? ExerciseKind.MultipleChoice : ExerciseKind.Numeric)
            .IsRequired();
        question.Property(item => item.Prompt).HasColumnName("prompt").HasMaxLength(ExerciseRules.MaxPromptLength).IsRequired();
        question.Property(item => item.Options).HasColumnName("options").HasColumnType("text[]").IsRequired();
        question.Property(item => item.CorrectOption).HasColumnName("correct_option");
        question.Property(item => item.CorrectNumber).HasColumnName("correct_number").HasPrecision(18, 6);
        question.Property(item => item.Tolerance).HasColumnName("tolerance").HasPrecision(18, 6).IsRequired();
        question.Property(item => item.Explanation).HasColumnName("explanation").HasMaxLength(ExerciseRules.MaxExplanationLength);
        question.Property(item => item.IsArchived).HasColumnName("is_archived").IsRequired();
        question.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        question.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        // A stage's questions in order, and the per-stage count of active ones.
        question.HasIndex(item => new { item.Stage, item.IsArchived, item.Position }).HasDatabaseName("ix_diagnostic_questions_stage_active_position");

        var attempt = modelBuilder.Entity<DiagnosticAttempt>();
        attempt.ToTable("diagnostic_attempts", ExamsDbOptions.Schema, table =>
        {
            table.HasCheckConstraint("ck_diagnostic_attempts_stage", "stage IN ('primary', 'secondary')");
            table.HasCheckConstraint("ck_diagnostic_attempts_status", "status IN ('in_progress', 'completed')");
            table.HasCheckConstraint("ck_diagnostic_attempts_completed",
                "(status = 'in_progress' AND completed_at IS NULL AND suggested_level IS NULL) OR " +
                "(status = 'completed' AND completed_at IS NOT NULL AND suggested_level IS NOT NULL)");
            table.HasCheckConstraint("ck_diagnostic_attempts_confirmed",
                "(confirmed_level IS NULL) = (confirmed_by_user_id IS NULL) AND (confirmed_level IS NULL) = (confirmed_at IS NULL)");
        });
        attempt.HasKey(item => item.Id).HasName("pk_diagnostic_attempts");
        attempt.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        attempt.Property(item => item.StudentUserId).HasColumnName("student_user_id").IsRequired();
        attempt.Property(item => item.Stage).HasColumnName("stage").HasMaxLength(20).IsRequired();
        attempt.Property(item => item.QuestionIds).HasColumnName("question_ids").HasColumnType("uuid[]").IsRequired();
        attempt.Property(item => item.Status).HasColumnName("status").HasMaxLength(20)
            .HasConversion(value => value == DiagnosticStatus.Completed ? "completed" : "in_progress",
                value => value == "completed" ? DiagnosticStatus.Completed : DiagnosticStatus.InProgress)
            .IsRequired();
        attempt.Property(item => item.StartedAt).HasColumnName("started_at").IsRequired();
        attempt.Property(item => item.CompletedAt).HasColumnName("completed_at");
        attempt.Property(item => item.SuggestedLevel).HasColumnName("suggested_level").HasMaxLength(20);
        attempt.Property(item => item.ConfirmedLevel).HasColumnName("confirmed_level").HasMaxLength(20);
        attempt.Property(item => item.ConfirmedByUserId).HasColumnName("confirmed_by_user_id");
        attempt.Property(item => item.ConfirmedAt).HasColumnName("confirmed_at");
        // One diagnostic per student and stage: also stops a double start from two tabs.
        attempt.HasIndex(item => new { item.StudentUserId, item.Stage }).IsUnique().HasDatabaseName("ux_diagnostic_attempts_student_stage");
        // The teacher's list by status, newest first.
        attempt.HasIndex(item => new { item.Status, item.StartedAt }).HasDatabaseName("ix_diagnostic_attempts_status_started_at")
            .IsDescending(false, true);

        var answer = modelBuilder.Entity<DiagnosticAnswer>();
        answer.ToTable("diagnostic_answers", ExamsDbOptions.Schema, table =>
            table.HasCheckConstraint("ck_diagnostic_answers_skipped", "answer IS NOT NULL OR NOT is_correct"));
        answer.HasKey(item => item.Id).HasName("pk_diagnostic_answers");
        answer.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        answer.Property(item => item.AttemptId).HasColumnName("attempt_id").IsRequired();
        answer.Property(item => item.QuestionId).HasColumnName("question_id").IsRequired();
        answer.Property(item => item.Topic).HasColumnName("topic").HasMaxLength(DiagnosticQuestion.MaxTopicLength).IsRequired();
        answer.Property(item => item.Level).HasColumnName("level").HasMaxLength(20).IsRequired();
        answer.Property(item => item.Answer).HasColumnName("answer").HasMaxLength(ExerciseRules.MaxAnswerLength);
        answer.Property(item => item.IsCorrect).HasColumnName("is_correct").IsRequired();
        answer.Property(item => item.AnsweredAt).HasColumnName("answered_at").IsRequired();
        answer.HasOne<DiagnosticAttempt>().WithMany().HasForeignKey(item => item.AttemptId)
            .HasConstraintName("fk_diagnostic_answers_diagnostic_attempts_attempt_id").OnDelete(DeleteBehavior.Cascade);
        answer.HasOne<DiagnosticQuestion>().WithMany().HasForeignKey(item => item.QuestionId)
            .HasConstraintName("fk_diagnostic_answers_diagnostic_questions_question_id").OnDelete(DeleteBehavior.Restrict);
        // One answer per question and attempt; also reads an attempt's answers and counts them.
        answer.HasIndex(item => new { item.AttemptId, item.QuestionId }).IsUnique().HasDatabaseName("ux_diagnostic_answers_attempt_question");
        answer.HasIndex(item => item.QuestionId).HasDatabaseName("ix_diagnostic_answers_question");
    }
}

// Same conventions as the other modules: snake_case migrations history in the module schema.
#pragma warning disable EF1001
public sealed class SnakeCaseNpgsqlHistoryRepository(HistoryRepositoryDependencies dependencies)
    : NpgsqlHistoryRepository(dependencies)
{
    protected override void ConfigureTable(EntityTypeBuilder<HistoryRow> history)
    {
        base.ConfigureTable(history);
        history.Property(row => row.MigrationId).HasColumnName("migration_id");
        history.Property(row => row.ProductVersion).HasColumnName("product_version");
        history.HasKey(row => row.MigrationId).HasName("pk___ef_migrations_history");
    }
}
#pragma warning restore EF1001

public static class ExamsDbOptions
{
    public const string Schema = "exams";

    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", Schema))
            .ReplaceService<IHistoryRepository, SnakeCaseNpgsqlHistoryRepository>();
}

internal sealed class ExamsDbContextFactory : IDesignTimeDbContextFactory<ExamsDbContext>
{
    public ExamsDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("ConnectionStrings__DefaultConnection must be provided externally.");

        var options = new DbContextOptionsBuilder<ExamsDbContext>();
        ExamsDbOptions.Configure(options, connectionString);
        return new ExamsDbContext(options.Options);
    }
}
