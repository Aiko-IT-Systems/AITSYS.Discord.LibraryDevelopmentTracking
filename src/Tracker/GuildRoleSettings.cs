// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

internal sealed class GuildRoleSettings
{
	public required string GuildId { get; set; }
	public string? ApplicationRoleId { get; set; }
	public bool AutoAssignApplicationRole { get; set; }
	public string? LibraryDeveloperRoleId { get; set; }
	public string? BotDeveloperRoleId { get; set; }
	public string? UserRoleId { get; set; }
	public string LibraryRolesJson { get; set; } = "{}";
	public uint Revision { get; set; }

	internal Dictionary<ulong, string> LibraryRoles()
		=> this.LibraryDeveloperRoleId is null ? [] : this.ReadMappings();

	internal Dictionary<ulong, string> ReadMappings()
		=> JsonSerializer.Deserialize<Dictionary<ulong, string>>(this.LibraryRolesJson) ?? [];

	internal bool TestBotsEnabled => this.BotDeveloperRoleId is not null || this.UserRoleId is not null;

	internal bool AllowsTestBots(IReadOnlyCollection<ulong> roles)
		=> HasRole(this.BotDeveloperRoleId, roles) || HasRole(this.UserRoleId, roles);

	internal static bool HasRole(string? roleId, IReadOnlyCollection<ulong> roles)
		=> ulong.TryParse(roleId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id is not 0 && roles.Contains(id);

	internal static string Format(ulong id) => id.ToString(CultureInfo.InvariantCulture);

	internal static void Configure(ModelBuilder modelBuilder)
	{
		var settings = modelBuilder.Entity<GuildRoleSettings>();
		settings.ToTable("GuildRoleSettings");
		settings.HasKey(row => row.GuildId);
		settings.Property(row => row.GuildId).HasMaxLength(20);
		settings.Property(row => row.ApplicationRoleId).HasMaxLength(20);
		settings.Property(row => row.LibraryDeveloperRoleId).HasMaxLength(20);
		settings.Property(row => row.BotDeveloperRoleId).HasMaxLength(20);
		settings.Property(row => row.UserRoleId).HasMaxLength(20);
		settings.Property(row => row.LibraryRolesJson).HasColumnType("jsonb");
		settings.Property(row => row.Revision).HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
	}

	internal static async Task SeedLegacyAsync(TrackerDbContext db, DiscordConfig config, CancellationToken token = default)
	{
		await using var transaction = await db.Database.BeginTransactionAsync(token);
		foreach (var guildId in TestBotRegistryRoutes.GetRegistryGuilds(config).Order())
		{
			var primary = guildId == config.DiscordGuild;
			var appRoleId = FormatOptional(config.GuildAppsMapping?.GetValueOrDefault(guildId) ?? 0);
			var libraryRoleId = primary ? FormatOptional(config.LibraryDeveloperRoleId) : null;
			var botRoleId = primary ? FormatOptional(config.BotDeveloperRoleId) : null;
			var mapping = primary ? JsonSerializer.Serialize(config.LibraryRoleMapping ?? []) : "{}";
			await db.Database.ExecuteSqlAsync($"""
				INSERT INTO "GuildRoleSettings" ("GuildId", "ApplicationRoleId", "LibraryDeveloperRoleId", "BotDeveloperRoleId", "LibraryRolesJson", "AutoAssignApplicationRole")
				VALUES ({Format(guildId)}, {appRoleId}, {libraryRoleId}, {botRoleId}, {mapping}::jsonb, {appRoleId is not null})
				ON CONFLICT ("GuildId") DO NOTHING
				""", token);
		}
		await transaction.CommitAsync(token);
	}

	internal static Task<GuildRoleSettings?> FindAsync(TrackerDbContext db, ulong guildId, CancellationToken token = default)
	{
		var key = Format(guildId);
		return db.Set<GuildRoleSettings>().AsNoTracking().SingleOrDefaultAsync(row => row.GuildId == key, token);
	}

	internal static Task<GuildRoleSettings[]> ListAsync(TrackerDbContext db, DiscordConfig config, CancellationToken token = default)
	{
		var ids = TestBotRegistryRoutes.GetRegistryGuilds(config).Select(Format).ToArray();
		return db.Set<GuildRoleSettings>().AsNoTracking().Where(row => ids.Contains(row.GuildId)).ToArrayAsync(token);
	}

	internal static async Task<Dictionary<ulong, string>> ReadLibraryRolesAsync(TrackerDbContext db, DiscordConfig config,
		CancellationToken token = default)
		=> (await ListAsync(db, config, token)).SelectMany(row => row.LibraryRoles()).DistinctBy(pair => pair.Key).ToDictionary(pair => pair.Key, pair => pair.Value);

	private static string? FormatOptional(ulong id) => id is 0 ? null : Format(id);
}
