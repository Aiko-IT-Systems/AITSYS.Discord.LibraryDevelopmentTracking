using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261207152159_TrackManagedTestingChannels : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ManagedTestingChannels",
            columns: table => new
            {
                GuildId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                ChannelId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                CreatorId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                ApplicationId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ManagedTestingChannels", x => new { x.GuildId, x.ChannelId });
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ManagedTestingChannels");
    }
}
