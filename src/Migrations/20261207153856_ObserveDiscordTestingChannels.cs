using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AITSYS.Discord.LibraryDevelopmentTracking.Migrations;

/// <inheritdoc />
public partial class _20261207153856_ObserveDiscordTestingChannels : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ObservedTestingChannels",
            columns: table => new
            {
                GuildId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                ChannelId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                ApplicationId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                ParentId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Position = table.Column<int>(type: "integer", nullable: false),
                Type = table.Column<int>(type: "integer", nullable: false),
                OverwritesJson = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ObservedTestingChannels", x => new { x.GuildId, x.ChannelId });
            });

        migrationBuilder.CreateIndex(
            name: "IX_ObservedTestingChannels_GuildId_ApplicationId",
            table: "ObservedTestingChannels",
            columns: new[] { "GuildId", "ApplicationId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ObservedTestingChannels");
    }
}
