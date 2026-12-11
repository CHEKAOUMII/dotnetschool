using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations;

public partial class _0033_AcademicIntegrity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(ReadScript("Up"));

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(ReadScript("Down"));

    private static string ReadScript(string direction)
    {
        using Stream stream = typeof(_0033_AcademicIntegrity).Assembly.GetManifestResourceStream(
            $"Pencil2.Migrations.AcademicIntegrity.{direction}.sql")
            ?? throw new InvalidOperationException("Academic integrity migration script is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
