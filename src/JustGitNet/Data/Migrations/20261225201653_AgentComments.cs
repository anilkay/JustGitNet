using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JustGitNet.Data.Migrations;

/// <inheritdoc />
public partial class _20261225201653_AgentComments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Agent",
            table: "PullEvents",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Fix",
            table: "PullEvents",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "FixLines",
            table: "PullEvents",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "FixStart",
            table: "PullEvents",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "FixedBy",
            table: "PullEvents",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "CanComment",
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
            table: "PullEvents");

        migrationBuilder.DropColumn(
            name: "Fix",
            table: "PullEvents");

        migrationBuilder.DropColumn(
            name: "FixLines",
            table: "PullEvents");

        migrationBuilder.DropColumn(
            name: "FixStart",
            table: "PullEvents");

        migrationBuilder.DropColumn(
            name: "FixedBy",
            table: "PullEvents");

        migrationBuilder.DropColumn(
            name: "CanComment",
            table: "AccessTokens");
    }
}
