// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp;
using DisCatSharp.Enums;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Routes;

internal static class ActivityLibraryTeamRoutes
{
	private const int MaxPeople = 100;
	private sealed record Person(string Id, string Username, string? DisplayName, string? AvatarHash);
	private sealed record Team(string Status, Person[] People, bool Truncated = false);

	internal static void Map(WebApplication app, DiscordClient discord, DiscordConfig config)
	{
		app.MapGet(ApiV1.Activity + "/libraries/{libraryKey}/team", async (HttpContext context, string libraryKey,
			TrackerDbContext db, ActivityAuthService auth, ActivitySystemHealth health, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "private, no-store";
			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.Json(new Team("notConfigured", []));

			var library = await db.Libraries.AsNoTracking().Where(item => item.Key == libraryKey && item.IsActive)
				.Select(item => new { item.Id, item.Name, item.DiscordRoleId }).SingleOrDefaultAsync(token);
			if (library is null)
				return Results.NotFound();

			// The guarded design process has no Gateway connection. Never query real people from it.
			if (auth.IsDesignModeActive)
				return Results.Json(new Team("preview", []));

			if (session.LaunchContext is not { GuildId: { } guildId, ChannelId: { } channelId }
				|| !BotRegistryRoutes.GetRegistryGuilds(config).Contains(guildId)
				|| !session.GuildIds.Contains(guildId))
				return Results.Json(new Team("notConfigured", []));

			var settings = await GuildRoleSettings.FindAsync(db, guildId, token);
			if (settings is null || settings.HideTrackerTab || !DiscordSnowflake.TryParseCanonical(settings.LibraryDeveloperRoleId, out var developerRole))
				return Results.Json(new Team("notConfigured", []));

			var mappings = settings.LibraryRoles();
			if (mappings.Count is 0)
				return Results.Json(new Team("notConfigured", []));

			var legacyRoleIds = mappings.Where(pair => !Guid.TryParse(pair.Value, out _)).Select(pair => DiscordSnowflake.Format(pair.Key)).ToArray();
			var boundRoles = (await db.Libraries.AsNoTracking().Where(item => item.DiscordRoleId != null && legacyRoleIds.Contains(item.DiscordRoleId))
				.Select(item => item.DiscordRoleId!).Distinct().ToListAsync(token)).ToHashSet(StringComparer.Ordinal);
			var libraryRoles = MatchLibraryRoles(mappings, boundRoles, library.Id, library.Name, library.DiscordRoleId);
			if (libraryRoles.Count is 0)
				return Results.Json(new Team("notConfigured", []));

			if (!discord.Guilds.TryGetValue(guildId, out var guild) || !health.HasLiveGuildMemberCache(guild))
				return Results.Json(new Team("unavailable", []));

			if (!guild.Members.TryGetValue(session.UserId, out var viewer) || viewer.IsBot
				|| !guild.Channels.TryGetValue(channelId, out var channel)
				|| (channel.PermissionsFor(viewer) & Permissions.AccessChannels) != Permissions.AccessChannels)
				return Results.Json(new Team("notConfigured", []));

			libraryRoles.IntersectWith(guild.Roles.Keys);
			if (!guild.Roles.ContainsKey(developerRole) || libraryRoles.Count is 0)
				return Results.Json(new Team("notConfigured", []));

			var people = guild.Members.Values.Where(member => IsLibraryDeveloper(member.IsBot, member.RoleIds, developerRole, libraryRoles))
				.OrderBy(member => member.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(member => member.Id)
				.Take(MaxPeople + 1).Select(member => new Person(DiscordSnowflake.Format(member.Id), member.Username, member.DisplayName, member.AvatarHash)).ToArray();
			if (!health.HasLiveGuildMemberCache(guild))
				return Results.Json(new Team("unavailable", []));

			return Results.Json(new Team("ready", people.Length > MaxPeople ? people[..MaxPeople] : people, people.Length > MaxPeople));
		});
	}

	internal static HashSet<ulong> MatchLibraryRoles(IReadOnlyDictionary<ulong, string> mappings, IReadOnlySet<string> boundRoles,
		Guid libraryId, string name, string? libraryRoleId)
		=> [.. mappings.Where(pair =>
		{
			if (Guid.TryParse(pair.Value, out var id))
				return id == libraryId;
			var roleId = DiscordSnowflake.Format(pair.Key);
			return boundRoles.Contains(roleId)
				? roleId == libraryRoleId
				: libraryRoleId is null && string.Equals(name, pair.Value, StringComparison.OrdinalIgnoreCase);
		}).Select(pair => pair.Key)];

	internal static bool IsLibraryDeveloper(bool isBot, IReadOnlyCollection<ulong> roles, ulong developerRole, IReadOnlySet<ulong> libraryRoles)
		=> !isBot && roles.Contains(developerRole) && roles.Any(role => role != developerRole && libraryRoles.Contains(role));
}
