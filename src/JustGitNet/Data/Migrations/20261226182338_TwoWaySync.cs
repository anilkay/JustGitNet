using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JustGitNet.Data.Migrations;

/// <inheritdoc />
public partial class _20261226182338_TwoWaySync : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "SyncedFrom",
            table: "Pushes",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Direction",
            table: "Mirrors",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "Failures",
            table: "Mirrors",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "UserId",
            table: "Mirrors",
            type: "INTEGER",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "SyncedFrom",
            table: "Pushes");

        migrationBuilder.DropColumn(
            name: "Direction",
            table: "Mirrors");

        migrationBuilder.DropColumn(
            name: "Failures",
            table: "Mirrors");

        migrationBuilder.DropColumn(
            name: "UserId",
            table: "Mirrors");
    }
}
