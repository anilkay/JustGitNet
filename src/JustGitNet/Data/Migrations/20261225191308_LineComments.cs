using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JustGitNet.Data.Migrations;

/// <inheritdoc />
public partial class _20261225191308_LineComments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "DoneById",
            table: "PullEvents",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsOld",
            table: "PullEvents",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<int>(
            name: "Line",
            table: "PullEvents",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Path",
            table: "PullEvents",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Quote",
            table: "PullEvents",
            type: "TEXT",
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<int>(
            name: "ReplyToId",
            table: "PullEvents",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_PullEvents_DoneById",
            table: "PullEvents",
            column: "DoneById");

        migrationBuilder.CreateIndex(
            name: "IX_PullEvents_ReplyToId",
            table: "PullEvents",
            column: "ReplyToId");

        migrationBuilder.AddForeignKey(
            name: "FK_PullEvents_PullEvents_ReplyToId",
            table: "PullEvents",
            column: "ReplyToId",
            principalTable: "PullEvents",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.AddForeignKey(
            name: "FK_PullEvents_Users_DoneById",
            table: "PullEvents",
            column: "DoneById",
            principalTable: "Users",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_PullEvents_PullEvents_ReplyToId",
            table: "PullEvents");

        migrationBuilder.DropForeignKey(
            name: "FK_PullEvents_Users_DoneById",
            table: "PullEvents");

        migrationBuilder.DropIndex(
            name: "IX_PullEvents_DoneById",
            table: "PullEvents");

        migrationBuilder.DropIndex(
            name: "IX_PullEvents_ReplyToId",
            table: "PullEvents");

        migrationBuilder.DropColumn(
            name: "DoneById",
            table: "PullEvents");

        migrationBuilder.DropColumn(
            name: "IsOld",
            table: "PullEvents");

        migrationBuilder.DropColumn(
            name: "Line",
            table: "PullEvents");

        migrationBuilder.DropColumn(
            name: "Path",
            table: "PullEvents");

        migrationBuilder.DropColumn(
            name: "Quote",
            table: "PullEvents");

        migrationBuilder.DropColumn(
            name: "ReplyToId",
            table: "PullEvents");
    }
}
