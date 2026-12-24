using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JustGitNet.Data.Migrations;

/// <inheritdoc />
public partial class _20261224124341_Journey : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "StationVisits",
            columns: table => new
            {
                UserId = table.Column<int>(type: "INTEGER", nullable: false),
                Station = table.Column<int>(type: "INTEGER", nullable: false),
                ReachedAt = table.Column<long>(type: "INTEGER", nullable: false),
                IsSeen = table.Column<bool>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StationVisits", x => new { x.UserId, x.Station });
                table.ForeignKey(
                    name: "FK_StationVisits_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "StationVisits");
    }
}
