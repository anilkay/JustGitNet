using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JustGitNet.Data.Migrations;

/// <inheritdoc />
public partial class _20261224213812_PushLog : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Pushes",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                RepositoryId = table.Column<int>(type: "INTEGER", nullable: false),
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                PushedAt = table.Column<long>(type: "INTEGER", nullable: false),
                MoreRefs = table.Column<int>(type: "INTEGER", nullable: false),
                IsUndo = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Pushes", x => x.Id);
                table.ForeignKey(
                    name: "FK_Pushes_Repositories_RepositoryId",
                    column: x => x.RepositoryId,
                    principalTable: "Repositories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_Pushes_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "PushedRefs",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                PushId = table.Column<int>(type: "INTEGER", nullable: false),
                RefName = table.Column<string>(type: "TEXT", nullable: false),
                OldId = table.Column<string>(type: "TEXT", nullable: true),
                NewId = table.Column<string>(type: "TEXT", nullable: true),
                Change = table.Column<int>(type: "INTEGER", nullable: false),
                Added = table.Column<int>(type: "INTEGER", nullable: true),
                Lost = table.Column<int>(type: "INTEGER", nullable: true),
                KeptAs = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PushedRefs", x => x.Id);
                table.ForeignKey(
                    name: "FK_PushedRefs_Pushes_PushId",
                    column: x => x.PushId,
                    principalTable: "Pushes",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PushedRefs_PushId",
            table: "PushedRefs",
            column: "PushId");

        migrationBuilder.CreateIndex(
            name: "IX_Pushes_RepositoryId_Id",
            table: "Pushes",
            columns: new[] { "RepositoryId", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_Pushes_UserId",
            table: "Pushes",
            column: "UserId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PushedRefs");

        migrationBuilder.DropTable(
            name: "Pushes");
    }
}
