using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AulaVirtual.Modules.Exams.Infrastructure.Persistence.Migrations
{
    /// <summary>Prospective students: prospects, their bank, exams, answers, reports and bank imports (SCRUM-47 to SCRUM-87).</summary>
    [DbContext(typeof(ExamsDbContext))]
    [Migration("20261212120000_AddProspects")]
    public partial class AddProspects : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "prospects",
                schema: "exams",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    guardian_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    guardian_email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    guardian_dni = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    student_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    stage = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    grade = table.Column<int>(type: "integer", nullable: false),
                    school_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    school_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    access_code = table.Column<string>(type: "character varying(6)", maxLength: 6, nullable: false),
                    access_code_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    student_email = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prospects", x => x.id);
                    table.CheckConstraint("ck_prospects_stage", "stage IN ('primary', 'secondary')");
                    table.CheckConstraint("ck_prospects_grade", "grade BETWEEN 1 AND 6");
                    table.CheckConstraint("ck_prospects_school_type", "school_type IN ('private', 'national')");
                    table.CheckConstraint("ck_prospects_status",
                        "status IN ('registered', 'in_test', 'with_result', 'report_generated', 'report_sent', 'enrolled')");
                });

            migrationBuilder.CreateTable(
                name: "prospect_questions",
                schema: "exams",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    stage = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    grade = table.Column<int>(type: "integer", nullable: false),
                    school_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    level = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    statement = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    options = table.Column<string[]>(type: "text[]", nullable: false),
                    correct_option = table.Column<int>(type: "integer", nullable: false),
                    material_kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    material_text = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    material_url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    is_archived = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prospect_questions", x => x.id);
                    table.CheckConstraint("ck_prospect_questions_stage", "stage IN ('primary', 'secondary')");
                    table.CheckConstraint("ck_prospect_questions_grade", "grade BETWEEN 1 AND 6");
                    table.CheckConstraint("ck_prospect_questions_school_type", "school_type IN ('private', 'national')");
                    table.CheckConstraint("ck_prospect_questions_level", "level IN ('prebasic', 'basic', 'intermediate', 'advanced')");
                    table.CheckConstraint("ck_prospect_questions_correct", "correct_option BETWEEN 0 AND 3");
                    table.CheckConstraint("ck_prospect_questions_material", "material_kind IN ('none', 'text', 'chart', 'image', 'video')");
                });

            migrationBuilder.CreateTable(
                name: "prospect_attempts",
                schema: "exams",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    prospect_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    question_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    question_levels = table.Column<string[]>(type: "text[]", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    score = table.Column<int>(type: "integer", nullable: true),
                    level = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prospect_attempts", x => x.id);
                    table.ForeignKey(
                        name: "fk_prospect_attempts_prospect",
                        column: x => x.prospect_id,
                        principalSchema: "exams",
                        principalTable: "prospects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.CheckConstraint("ck_prospect_attempts_status", "status IN ('in_progress', 'submitted')");
                    table.CheckConstraint("ck_prospect_attempts_score", "score IS NULL OR score BETWEEN 0 AND 100");
                    table.CheckConstraint("ck_prospect_attempts_submitted",
                        "(status = 'in_progress' AND submitted_at IS NULL AND score IS NULL AND level IS NULL) OR " +
                        "(status = 'submitted' AND submitted_at IS NOT NULL AND score IS NOT NULL AND level IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "prospect_answers",
                schema: "exams",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    question_id = table.Column<Guid>(type: "uuid", nullable: false),
                    level = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    selected_option = table.Column<int>(type: "integer", nullable: false),
                    is_correct = table.Column<bool>(type: "boolean", nullable: false),
                    answered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prospect_answers", x => x.id);
                    table.ForeignKey(
                        name: "fk_prospect_answers_attempt",
                        column: x => x.attempt_id,
                        principalSchema: "exams",
                        principalTable: "prospect_attempts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.CheckConstraint("ck_prospect_answers_option", "selected_option BETWEEN 0 AND 3");
                });

            migrationBuilder.CreateTable(
                name: "prospect_reports",
                schema: "exams",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    prospect_id = table.Column<Guid>(type: "uuid", nullable: false),
                    attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content = table.Column<byte[]>(type: "bytea", nullable: false),
                    generated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    generated_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sent_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sent_to = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    released_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prospect_reports", x => x.id);
                    table.ForeignKey(
                        name: "fk_prospect_reports_prospect",
                        column: x => x.prospect_id,
                        principalSchema: "exams",
                        principalTable: "prospects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "prospect_question_imports",
                schema: "exams",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    payload = table.Column<string>(type: "text", nullable: false),
                    row_count = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_prospect_question_imports", x => x.id);
                    table.CheckConstraint("ck_prospect_question_imports_status", "status IN ('preview', 'published')");
                });

            migrationBuilder.CreateIndex(
                name: "ux_prospects_access_code",
                schema: "exams",
                table: "prospects",
                column: "access_code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_prospects_guardian_email",
                schema: "exams",
                table: "prospects",
                column: "guardian_email");

            migrationBuilder.CreateIndex(
                name: "ix_prospects_stage_status",
                schema: "exams",
                table: "prospects",
                columns: new[] { "stage", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_prospect_questions_pool",
                schema: "exams",
                table: "prospect_questions",
                columns: new[] { "stage", "grade", "school_type", "level", "is_archived" });

            migrationBuilder.CreateIndex(
                name: "ux_prospect_attempts_prospect",
                schema: "exams",
                table: "prospect_attempts",
                column: "prospect_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_prospect_answers_attempt_question",
                schema: "exams",
                table: "prospect_answers",
                columns: new[] { "attempt_id", "question_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_prospect_reports_prospect",
                schema: "exams",
                table: "prospect_reports",
                column: "prospect_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "prospect_question_imports", schema: "exams");
            migrationBuilder.DropTable(name: "prospect_reports", schema: "exams");
            migrationBuilder.DropTable(name: "prospect_answers", schema: "exams");
            migrationBuilder.DropTable(name: "prospect_attempts", schema: "exams");
            migrationBuilder.DropTable(name: "prospect_questions", schema: "exams");
            migrationBuilder.DropTable(name: "prospects", schema: "exams");
        }
    }
}
