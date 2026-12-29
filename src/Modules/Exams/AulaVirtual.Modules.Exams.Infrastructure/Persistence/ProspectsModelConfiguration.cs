using AulaVirtual.Modules.Exams.Domain.Prospects;
using Microsoft.EntityFrameworkCore;

namespace AulaVirtual.Modules.Exams.Infrastructure.Persistence;

// Prospective students (SCRUM-47 to SCRUM-87). Tables: prospects, prospect_questions, prospect_attempts,
// prospect_answers, prospect_reports and prospect_question_imports. The enrolled students' diagnostic keeps its own tables.
internal static class ProspectsModelConfiguration
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        var prospect = modelBuilder.Entity<Prospect>();
        prospect.ToTable("prospects", ExamsDbOptions.Schema, table =>
        {
            table.HasCheckConstraint("ck_prospects_stage", "stage IN ('primary', 'secondary')");
            table.HasCheckConstraint("ck_prospects_grade", "grade BETWEEN 1 AND 6");
            table.HasCheckConstraint("ck_prospects_school_type", "school_type IN ('private', 'national')");
            table.HasCheckConstraint("ck_prospects_status",
                "status IN ('registered', 'in_test', 'with_result', 'report_generated', 'report_sent', 'enrolled')");
        });
        prospect.HasKey(item => item.Id).HasName("pk_prospects");
        prospect.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        prospect.Property(item => item.GuardianName).HasColumnName("guardian_name").HasMaxLength(150).IsRequired();
        prospect.Property(item => item.GuardianEmail).HasColumnName("guardian_email").HasMaxLength(200).IsRequired();
        prospect.Property(item => item.GuardianDni).HasColumnName("guardian_dni").HasMaxLength(8).IsRequired();
        prospect.Property(item => item.GuardianPhone).HasColumnName("guardian_phone").HasMaxLength(20).IsRequired();
        prospect.Property(item => item.StudentName).HasColumnName("student_name").HasMaxLength(150).IsRequired();
        prospect.Property(item => item.Stage).HasColumnName("stage").HasMaxLength(20).IsRequired();
        prospect.Property(item => item.Grade).HasColumnName("grade").IsRequired();
        prospect.Property(item => item.SchoolType).HasColumnName("school_type").HasMaxLength(20).IsRequired();
        prospect.Property(item => item.SchoolName).HasColumnName("school_name").HasMaxLength(200).IsRequired();
        prospect.Property(item => item.Status).HasColumnName("status").HasMaxLength(30).IsRequired();
        prospect.Property(item => item.AccessCode).HasColumnName("access_code").HasMaxLength(6).IsRequired();
        prospect.Property(item => item.AccessCodeExpiresAt).HasColumnName("access_code_expires_at").IsRequired();
        prospect.Property(item => item.StudentEmail).HasColumnName("student_email").HasMaxLength(200);
        prospect.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        prospect.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        prospect.HasIndex(item => item.AccessCode).IsUnique().HasDatabaseName("ux_prospects_access_code");
        prospect.HasIndex(item => item.GuardianEmail).HasDatabaseName("ix_prospects_guardian_email");
        prospect.HasIndex(item => new { item.Stage, item.Status }).HasDatabaseName("ix_prospects_stage_status");

        var question = modelBuilder.Entity<ProspectQuestion>();
        question.ToTable("prospect_questions", ExamsDbOptions.Schema, table =>
        {
            table.HasCheckConstraint("ck_prospect_questions_stage", "stage IN ('primary', 'secondary')");
            table.HasCheckConstraint("ck_prospect_questions_grade", "grade BETWEEN 1 AND 6");
            table.HasCheckConstraint("ck_prospect_questions_school_type", "school_type IN ('private', 'national')");
            table.HasCheckConstraint("ck_prospect_questions_level", "level IN ('prebasic', 'basic', 'intermediate', 'advanced')");
            table.HasCheckConstraint("ck_prospect_questions_correct", "correct_option BETWEEN 0 AND 3");
            table.HasCheckConstraint("ck_prospect_questions_material", "material_kind IN ('none', 'text', 'chart', 'image', 'video')");
        });
        question.HasKey(item => item.Id).HasName("pk_prospect_questions");
        question.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        question.Property(item => item.Stage).HasColumnName("stage").HasMaxLength(20).IsRequired();
        question.Property(item => item.Grade).HasColumnName("grade").IsRequired();
        question.Property(item => item.SchoolType).HasColumnName("school_type").HasMaxLength(20).IsRequired();
        question.Property(item => item.Level).HasColumnName("level").HasMaxLength(20).IsRequired();
        question.Property(item => item.Statement).HasColumnName("statement").HasMaxLength(1000).IsRequired();
        question.Property(item => item.Options).HasColumnName("options").HasColumnType("text[]").IsRequired();
        question.Property(item => item.CorrectOption).HasColumnName("correct_option").IsRequired();
        question.Property(item => item.MaterialKind).HasColumnName("material_kind").HasMaxLength(10).IsRequired();
        question.Property(item => item.MaterialText).HasColumnName("material_text").HasMaxLength(2000);
        question.Property(item => item.MaterialUrl).HasColumnName("material_url").HasMaxLength(2000);
        question.Property(item => item.IsArchived).HasColumnName("is_archived").IsRequired();
        question.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        question.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        question.HasIndex(item => new { item.Stage, item.Grade, item.SchoolType, item.Level, item.IsArchived })
            .HasDatabaseName("ix_prospect_questions_pool");

        var attempt = modelBuilder.Entity<ProspectAttempt>();
        attempt.ToTable("prospect_attempts", ExamsDbOptions.Schema, table =>
        {
            table.HasCheckConstraint("ck_prospect_attempts_status", "status IN ('in_progress', 'submitted')");
            table.HasCheckConstraint("ck_prospect_attempts_score", "score IS NULL OR score BETWEEN 0 AND 100");
            table.HasCheckConstraint("ck_prospect_attempts_submitted",
                "(status = 'in_progress' AND submitted_at IS NULL AND score IS NULL AND level IS NULL) OR " +
                "(status = 'submitted' AND submitted_at IS NOT NULL AND score IS NOT NULL AND level IS NOT NULL)");
        });
        attempt.HasKey(item => item.Id).HasName("pk_prospect_attempts");
        attempt.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        attempt.Property(item => item.ProspectId).HasColumnName("prospect_id").IsRequired();
        // Only one request can finish an exam: the student's sending or the automatic closing.
        attempt.Property(item => item.Status).HasColumnName("status").HasMaxLength(20).IsRequired().IsConcurrencyToken();
        attempt.Property(item => item.QuestionIds).HasColumnName("question_ids").HasColumnType("uuid[]").IsRequired();
        attempt.Property(item => item.QuestionLevels).HasColumnName("question_levels").HasColumnType("text[]").IsRequired();
        attempt.Property(item => item.StartedAt).HasColumnName("started_at").IsRequired();
        attempt.Property(item => item.EndsAt).HasColumnName("ends_at").IsRequired();
        attempt.Property(item => item.SubmittedAt).HasColumnName("submitted_at");
        attempt.Property(item => item.Score).HasColumnName("score");
        attempt.Property(item => item.Level).HasColumnName("level").HasMaxLength(20);
        // One exam per prospect: also stops a double start from two tabs.
        attempt.HasIndex(item => item.ProspectId).IsUnique().HasDatabaseName("ux_prospect_attempts_prospect");
        attempt.HasOne<Prospect>().WithMany().HasForeignKey(item => item.ProspectId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_prospect_attempts_prospect");

        var answer = modelBuilder.Entity<ProspectAnswer>();
        answer.ToTable("prospect_answers", ExamsDbOptions.Schema, table =>
        {
            table.HasCheckConstraint("ck_prospect_answers_option", "selected_option BETWEEN 0 AND 3");
        });
        answer.HasKey(item => item.Id).HasName("pk_prospect_answers");
        answer.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        answer.Property(item => item.AttemptId).HasColumnName("attempt_id").IsRequired();
        answer.Property(item => item.QuestionId).HasColumnName("question_id").IsRequired();
        answer.Property(item => item.Level).HasColumnName("level").HasMaxLength(20).IsRequired();
        answer.Property(item => item.SelectedOption).HasColumnName("selected_option").IsRequired();
        answer.Property(item => item.IsCorrect).HasColumnName("is_correct").IsRequired();
        answer.Property(item => item.AnsweredAt).HasColumnName("answered_at").IsRequired();
        answer.Property(item => item.UpdatedAt).HasColumnName("updated_at");
        answer.HasIndex(item => new { item.AttemptId, item.QuestionId }).IsUnique().HasDatabaseName("ux_prospect_answers_attempt_question");
        answer.HasOne<ProspectAttempt>().WithMany().HasForeignKey(item => item.AttemptId)
            .OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_prospect_answers_attempt");

        var report = modelBuilder.Entity<ProspectReport>();
        report.ToTable("prospect_reports", ExamsDbOptions.Schema);
        report.HasKey(item => item.Id).HasName("pk_prospect_reports");
        report.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        report.Property(item => item.ProspectId).HasColumnName("prospect_id").IsRequired();
        report.Property(item => item.AttemptId).HasColumnName("attempt_id").IsRequired();
        report.Property(item => item.Content).HasColumnName("content").HasColumnType("bytea").IsRequired();
        report.Property(item => item.GeneratedAt).HasColumnName("generated_at").IsRequired();
        report.Property(item => item.GeneratedByUserId).HasColumnName("generated_by_user_id").IsRequired();
        report.Property(item => item.SentAt).HasColumnName("sent_at");
        report.Property(item => item.SentByUserId).HasColumnName("sent_by_user_id");
        report.Property(item => item.SentTo).HasColumnName("sent_to").HasMaxLength(200);
        report.Property(item => item.ReleasedAt).HasColumnName("released_at");
        report.Property(item => item.ReleasedByUserId).HasColumnName("released_by_user_id");
        report.HasIndex(item => item.ProspectId).IsUnique().HasDatabaseName("ux_prospect_reports_prospect");
        report.HasOne<Prospect>().WithMany().HasForeignKey(item => item.ProspectId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_prospect_reports_prospect");

        var import = modelBuilder.Entity<ProspectQuestionImport>();
        import.ToTable("prospect_question_imports", ExamsDbOptions.Schema, table =>
        {
            table.HasCheckConstraint("ck_prospect_question_imports_status", "status IN ('preview', 'published')");
        });
        import.HasKey(item => item.Id).HasName("pk_prospect_question_imports");
        import.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
        import.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id").IsRequired();
        import.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        import.Property(item => item.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        import.Property(item => item.Payload).HasColumnName("payload").HasColumnType("text").IsRequired();
        import.Property(item => item.RowCount).HasColumnName("row_count").IsRequired();
    }
}
