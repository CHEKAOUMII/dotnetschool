using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pencil2.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class _0032_SchoolFileCorrespondence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "school_file_letters",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TransferId = table.Column<int>(type: "INTEGER", nullable: false),
                    BatchId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Reference = table.Column<string>(type: "TEXT", nullable: false),
                    LetterDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    RecipientSchool = table.Column<string>(type: "TEXT", nullable: false),
                    RecipientDirectorate = table.Column<string>(type: "TEXT", nullable: false),
                    RecipientAcademy = table.Column<string>(type: "TEXT", nullable: false),
                    StudentCode = table.Column<string>(type: "TEXT", nullable: false),
                    StudentName = table.Column<string>(type: "TEXT", nullable: false),
                    Section = table.Column<string>(type: "TEXT", nullable: false),
                    IncomingRequestReference = table.Column<string>(type: "TEXT", nullable: true),
                    IncomingRequestDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    DispatchReference = table.Column<string>(type: "TEXT", nullable: true),
                    DispatchedOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    ReceiptReference = table.Column<string>(type: "TEXT", nullable: true),
                    ReceivedOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<string>(type: "TEXT", nullable: false),
                    DeletedAt = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_school_file_letters", x => x.Id);
                    table.ForeignKey(
                        name: "FK_school_file_letters_student_massar_transfers_TransferId",
                        column: x => x.TransferId,
                        principalTable: "student_massar_transfers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_school_file_letters_BatchId_TransferId",
                table: "school_file_letters",
                columns: new[] { "BatchId", "TransferId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_school_file_letters_TransferId",
                table: "school_file_letters",
                column: "TransferId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "school_file_letters");
        }
    }
}
