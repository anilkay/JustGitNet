using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JustGitNet.Data.Migrations;

/// <inheritdoc />
public partial class _20261226124112_AgentWork : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Agent",
            table: "Pushes",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Agent",
            table: "PullRequests",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsForAgent",
            table: "AccessTokens",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Agent",
            table: "Pushes");

        migrationBuilder.DropColumn(
            name: "Agent",
            table: "PullRequests");

        migrationBuilder.DropColumn(
            name: "IsForAgent",
            table: "AccessTokens");
    }
}
