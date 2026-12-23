using System;
using AulaVirtual.Modules.Exams.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AulaVirtual.Modules.Exams.Infrastructure.Persistence.Migrations
{
    /// <summary>Teléfono del padre o madre en el registro de la prueba de entrada.</summary>
    [DbContext(typeof(ExamsDbContext))]
    [Migration("20261223120000_AddGuardianPhone")]
    public partial class AddGuardianPhone : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "guardian_phone",
                schema: "exams",
                table: "prospects",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "guardian_phone",
                schema: "exams",
                table: "prospects");
        }
    }
}
