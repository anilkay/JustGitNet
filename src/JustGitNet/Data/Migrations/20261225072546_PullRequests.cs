using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JustGitNet.Data.Migrations;

/// <inheritdoc />
public partial class _20261225072546_PullRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "PullNumber",
            table: "Pushes",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "PullRequests",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                RepositoryId = table.Column<int>(type: "INTEGER", nullable: false),
                Number = table.Column<int>(type: "INTEGER", nullable: false),
                Title = table.Column<string>(type: "TEXT", nullable: false),
                Description = table.Column<string>(type: "TEXT", nullable: false),
                Source = table.Column<string>(type: "TEXT", nullable: false),
                Target = table.Column<string>(type: "TEXT", nullable: false),
                AuthorId = table.Column<int>(type: "INTEGER", nullable: false),
                CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                State = table.Column<int>(type: "INTEGER", nullable: false),
                EndedAt = table.Column<long>(type: "INTEGER", nullable: true),
                BaseId = table.Column<string>(type: "TEXT", nullable: true),
                HeadId = table.Column<string>(type: "TEXT", nullable: true),
                MergeId = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PullRequests", x => x.Id);
                table.ForeignKey(
                    name: "FK_PullRequests_Repositories_RepositoryId",
                    column: x => x.RepositoryId,
                    principalTable: "Repositories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PullRequests_Users_AuthorId",
                    column: x => x.AuthorId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "PullEvents",
            columns: table => new
            {
                Id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                PullRequestId = table.Column<int>(type: "INTEGER", nullable: false),
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                At = table.Column<long>(type: "INTEGER", nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                Text = table.Column<string>(type: "TEXT", nullable: false),
                CommitId = table.Column<string>(type: "TEXT", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PullEvents", x => x.Id);
                table.ForeignKey(
                    name: "FK_PullEvents_PullRequests_PullRequestId",
                    column: x => x.PullRequestId,
                    principalTable: "PullRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_PullEvents_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PullEvents_PullRequestId",
            table: "PullEvents",
            column: "PullRequestId");

        migrationBuilder.CreateIndex(
            name: "IX_PullEvents_UserId",
            table: "PullEvents",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "IX_PullRequests_AuthorId",
            table: "PullRequests",
            column: "AuthorId");

        migrationBuilder.CreateIndex(
            name: "IX_PullRequests_RepositoryId_Number",
            table: "PullRequests",
            columns: new[] { "RepositoryId", "Number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_PullRequests_RepositoryId_Source_Target",
            table: "PullRequests",
            columns: new[] { "RepositoryId", "Source", "Target" },
            unique: true,
            filter: "State = 1");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PullEvents");

        migrationBuilder.DropTable(
            name: "PullRequests");

        migrationBuilder.DropColumn(
            name: "PullNumber",
            table: "Pushes");
    }
}
