using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261208113850_AddTestingShowcaseGrant : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "AllowTestingShowcases",
            table: "GuildRoleSettings",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AllowTestingShowcases",
            table: "GuildRoleSettings");
    }
}
