// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;

using DisCatSharp;
using DisCatSharp.Exceptions;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Entities;

internal sealed class GuildRoleSettings
{
	internal const string TrackerStartingPage = "trackers";
	internal const string ManageAppsStartingPage = "test-bots";
	internal const string DocsStartingPage = "docs";

	internal static string ResolveStartingPage(string? page, bool hideTracker, bool hideDocs)
		=> (page, hideTracker, hideDocs) switch
		{
			(DocsStartingPage, _, false) => DocsStartingPage,
			(ManageAppsStartingPage, _, _) or (_, true, _) => ManageAppsStartingPage,
			_ => TrackerStartingPage
		};

	public required string GuildId { get; set; }
	public string? ApplicationRoleId { get; set; }
	public bool AutoAssignApplicationRole { get; set; }
	public string? LibraryDeveloperRoleId { get; set; }
	public bool LibraryDevelopersCanViewUnpublished { get; set; }
	public bool LibraryRoleMappingsEnabled { get; set; }
	public string? BotDeveloperRoleId { get; set; }
	public bool BotDevelopersCanViewUnpublished { get; set; }
	public string? UserRoleId { get; set; }
	public bool AllowTestingShowcases { get; set; }
	public string StartingPage { get; set; } = TrackerStartingPage;
	public bool HideDocsTab { get; set; }
	public Guid? DocsCollectionId { get; set; }
	public bool HideTrackerTab { get; set; }
	public bool AllowAppChannelCreation { get; set; }
	public bool AllowAppChannelCategories { get; set; }
	public string? AppChannelCategoryId { get; set; }
	public string? AppChannelBeforeCategoryId { get; set; }
	public string LibraryRolesJson { get; set; } = "{}";
	public uint Revision { get; set; }

	internal Dictionary<ulong, string> LibraryRoles()
		=> this.LibraryRoleMappingsEnabled && this.LibraryDeveloperRoleId is not null ? this.ReadMappings() : [];

	internal Dictionary<ulong, string> ReadMappings()
		=> JsonSerializer.Deserialize<Dictionary<ulong, string>>(this.LibraryRolesJson) ?? [];

	internal bool TestBotsEnabled => this.LibraryDeveloperRoleId is not null || this.BotDeveloperRoleId is not null || this.UserRoleId is not null;

	internal bool AllowsTestBots(IReadOnlyCollection<ulong> roles)
		=> HasRole(this.LibraryDeveloperRoleId, roles) || HasRole(this.BotDeveloperRoleId, roles) || HasRole(this.UserRoleId, roles);

	internal bool AllowsUnpublishedTrackers(IReadOnlyCollection<ulong> roles)
		=> (this.LibraryDevelopersCanViewUnpublished && HasRole(this.LibraryDeveloperRoleId, roles))
			|| (this.BotDevelopersCanViewUnpublished && HasRole(this.BotDeveloperRoleId, roles));

	internal static async Task<bool> CanViewUnpublishedTrackersAsync(TrackerDbContext db, DiscordConfig config, DiscordClient discord,
		ulong userId, IReadOnlyCollection<ulong>? memberGuilds, CancellationToken token = default)
	{
		var settings = await ListAsync(db, config, token);
		var matches = await Task.WhenAll(settings
			.Where(row => row.LibraryDevelopersCanViewUnpublished || row.BotDevelopersCanViewUnpublished)
			.Select(async row =>
			{
				if (!ulong.TryParse(row.GuildId, out var guildId) || (memberGuilds is not null && !memberGuilds.Contains(guildId))
					|| !discord.Guilds.TryGetValue(guildId, out var guild) || guild.IsUnavailable)
					return false;
				try
				{
					return await guild.TryGetMemberAsync(userId, fetch: true, cancellationToken: token) is { IsBot: false } member
						&& row.AllowsUnpublishedTrackers(member.RoleIds);
				}
				catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException)
				{
					return false;
				}
			}));
		return matches.Any(match => match);
	}

	internal static bool HasRole(string? roleId, IReadOnlyCollection<ulong> roles)
		=> DiscordSnowflake.TryParse(roleId, out var id) && roles.Contains(id);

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
		settings.Property(row => row.AllowTestingShowcases).HasDefaultValue(false);
		settings.Property(row => row.StartingPage).HasMaxLength(16).HasDefaultValue(TrackerStartingPage);
		settings.Property(row => row.HideDocsTab).HasDefaultValue(false);
		settings.Property(row => row.HideTrackerTab).HasDefaultValue(false);
		settings.Property(row => row.AllowAppChannelCreation).HasDefaultValue(false);
		settings.Property(row => row.AllowAppChannelCategories).HasDefaultValue(false);
		settings.Property(row => row.AppChannelCategoryId).HasMaxLength(20);
		settings.Property(row => row.AppChannelBeforeCategoryId).HasMaxLength(20);
		settings.Property(row => row.LibraryRolesJson).HasColumnType("jsonb");
		settings.Property(row => row.Revision).HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
	}

	internal static async Task SeedLegacyAsync(TrackerDbContext db, DiscordConfig config, CancellationToken token = default)
	{
		await using var transaction = await db.Database.BeginTransactionAsync(token);
		foreach (var guildId in BotRegistryRoutes.GetRegistryGuilds(config).Order())
		{
			var primary = guildId == config.DiscordGuild;
			var appRoleId = FormatOptional(config.GuildAppsMapping?.GetValueOrDefault(guildId) ?? 0);
			var libraryRoleId = primary ? FormatOptional(config.LibraryDeveloperRoleId) : null;
			var botRoleId = primary ? FormatOptional(config.BotDeveloperRoleId) : null;
			var mapping = primary ? JsonSerializer.Serialize(config.LibraryRoleMapping ?? []) : "{}";
			await db.Database.ExecuteSqlAsync($"""
				INSERT INTO "GuildRoleSettings" ("GuildId", "ApplicationRoleId", "LibraryDeveloperRoleId", "BotDeveloperRoleId", "LibraryRolesJson", "AutoAssignApplicationRole", "LibraryDevelopersCanViewUnpublished", "BotDevelopersCanViewUnpublished", "LibraryRoleMappingsEnabled")
				VALUES ({DiscordSnowflake.Format(guildId)}, {appRoleId}, {libraryRoleId}, {botRoleId}, {mapping}::jsonb, {appRoleId is not null}, FALSE, FALSE, {libraryRoleId is not null && config.LibraryRoleMapping is { Count: > 0 }})
				ON CONFLICT ("GuildId") DO NOTHING
				""", token);
		}
		await transaction.CommitAsync(token);
	}

	internal static Task<GuildRoleSettings?> FindAsync(TrackerDbContext db, ulong guildId, CancellationToken token = default)
	{
		var key = DiscordSnowflake.Format(guildId);
		return db.Set<GuildRoleSettings>().AsNoTracking().SingleOrDefaultAsync(row => row.GuildId == key, token);
	}

	internal static Task<GuildRoleSettings[]> ListAsync(TrackerDbContext db, DiscordConfig config, CancellationToken token = default)
	{
		var ids = BotRegistryRoutes.GetRegistryGuilds(config).Select(DiscordSnowflake.Format).ToArray();
		return db.Set<GuildRoleSettings>().AsNoTracking().Where(row => ids.Contains(row.GuildId)).ToArrayAsync(token);
	}

	internal static async Task<Dictionary<ulong, string>> ReadLibraryRolesAsync(TrackerDbContext db, DiscordConfig config,
		CancellationToken token = default)
		=> (await ListAsync(db, config, token)).SelectMany(row => row.LibraryRoles()).DistinctBy(pair => pair.Key).ToDictionary(pair => pair.Key, pair => pair.Value);

	private static string? FormatOptional(ulong id) => id is 0 ? null : DiscordSnowflake.Format(id);
}
