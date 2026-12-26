using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JustGitNet.Data.Migrations;

/// <inheritdoc />
public partial class _20261226124810_PullLooks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PullLooks",
            columns: table => new
            {
                PullRequestId = table.Column<int>(type: "INTEGER", nullable: false),
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                LastEventId = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PullLooks", x => new { x.PullRequestId, x.UserId });
                table.ForeignKey(
                    name: "FK_PullLooks_PullRequests_PullRequestId",
                    column: x => x.PullRequestId,
                    principalTable: "PullRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PullLooks_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PullLooks_UserId",
            table: "PullLooks",
            column: "UserId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PullLooks");
    }
}
