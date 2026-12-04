using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261204104810_AddGuildRoleSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "GuildRoleSettings",
            columns: table => new
            {
                GuildId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                ApplicationRoleId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                LibraryDeveloperRoleId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                BotDeveloperRoleId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                UserRoleId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                LibraryRolesJson = table.Column<string>(type: "jsonb", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GuildRoleSettings", x => x.GuildId);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "GuildRoleSettings");
    }
}
