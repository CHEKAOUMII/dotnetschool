using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations;

public partial class _0034_ArchivingCorrespondenceAndImportIntegrity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(ReadScript("Up"));

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql(ReadScript("Down"));

    private static string ReadScript(string direction)
    {
        using Stream stream = typeof(_0034_ArchivingCorrespondenceAndImportIntegrity).Assembly.GetManifestResourceStream(
            $"Pencil2.Migrations.ArchivingCorrespondenceAndImportIntegrity.{direction}.sql")
            ?? throw new InvalidOperationException("Archiving/correspondence/import integrity migration script is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
