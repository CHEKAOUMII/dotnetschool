using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0029_WorkCertificateGender : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "gender",
                table: "work_certificates",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "gender",
                table: "work_certificates");
        }
    }
}
