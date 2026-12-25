using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JustGitNet.Data.Migrations;

/// <inheritdoc />
public partial class _20261225062011_Mirrors : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Mirrors",
            columns: table => new
            {
                RepositoryId = table.Column<int>(type: "INTEGER", nullable: false),
                Url = table.Column<string>(type: "TEXT", nullable: false),
                Username = table.Column<string>(type: "TEXT", nullable: false),
                ProtectedToken = table.Column<string>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                IsPending = table.Column<bool>(type: "INTEGER", nullable: false),
                LastSyncAt = table.Column<long>(type: "INTEGER", nullable: true),
                LastError = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Mirrors", x => x.RepositoryId);
                table.ForeignKey(
                    name: "FK_Mirrors_Repositories_RepositoryId",
                    column: x => x.RepositoryId,
                    principalTable: "Repositories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "Mirrors");
    }
}
