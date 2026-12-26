using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JustGitNet.Data.Migrations;

/// <inheritdoc />
public partial class _20261226191936_CloseWebhookAddresses : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ProtectedUrl",
            table: "Webhooks",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ProtectedUrl",
            table: "Webhooks");
    }
}
