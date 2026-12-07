using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261207151351_AddTestingAppChannelSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "AllowAppChannelCategories",
            table: "GuildRoleSettings",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "AllowAppChannelCreation",
            table: "GuildRoleSettings",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "AppChannelBeforeCategoryId",
            table: "GuildRoleSettings",
            type: "character varying(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "AppChannelCategoryId",
            table: "GuildRoleSettings",
            type: "character varying(20)",
            maxLength: 20,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AllowAppChannelCategories",
            table: "GuildRoleSettings");

        migrationBuilder.DropColumn(
            name: "AllowAppChannelCreation",
            table: "GuildRoleSettings");

        migrationBuilder.DropColumn(
            name: "AppChannelBeforeCategoryId",
            table: "GuildRoleSettings");

        migrationBuilder.DropColumn(
            name: "AppChannelCategoryId",
            table: "GuildRoleSettings");
    }
}
