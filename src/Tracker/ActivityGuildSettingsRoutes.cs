// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

internal static class ActivityGuildSettingsRoutes
{
	private sealed record RoleChoice(string Id, string Name, bool AssignableToBots);
	private sealed record LibraryChoice(Guid Id, string Name, bool IsActive, string? DiscordRoleId, string? Language);
	private sealed record UpdateRequest(uint? ExpectedRevision, string? ApplicationRoleId, string? LibraryDeveloperRoleId,
		string? BotDeveloperRoleId, string? UserRoleId, Dictionary<ulong, string>? LibraryMappings, bool? AutoAssignApplicationRole, bool? LibraryDevelopersCanViewUnpublished, bool? BotDevelopersCanViewUnpublished, bool? LibraryRoleMappingsEnabled);

	internal static void Map(WebApplication app, DiscordClient discord, DiscordConfig config, bool designPreview,
		Func<HttpContext, ActivityAuthService, Task<bool>> authorize, Func<HttpContext, ActivityAuthService, Task<bool>> authorizeRead)
	{
		var guildIds = TestBotRegistryRoutes.GetRegistryGuilds(config);
		var routes = app.MapGroup(ApiV1.Admin + "/servers");
		routes.MapGet("/", async (HttpContext context, ActivityAuthService auth) =>
		{
			if (!await authorizeRead(context, auth))
				return Results.StatusCode(403);

			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(guildIds.OrderBy(guildId => guildId != config.DiscordGuild).ThenBy(guildId => guildId)
				.Select(guildId => new
				{
					id = GuildRoleSettings.Format(guildId),
					name = discord.Guilds.GetValueOrDefault(guildId)?.Name ?? config.GuildNames?.GetValueOrDefault(guildId) ?? GuildRoleSettings.Format(guildId),
					isPrimary = guildId == config.DiscordGuild
				}));
		});

		routes.MapGet("/{guildId}/settings", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, string guildId, CancellationToken token) =>
		{
			if (!await authorizeRead(context, auth))
				return Results.StatusCode(403);
			if (!TryGuild(guildId, guildIds, out var id))
				return Results.NotFound();

			context.Response.Headers.CacheControl = "no-store";
			var row = await GuildRoleSettings.FindAsync(db, id, token);
			if (row is null)
				return Results.NotFound();
			var roles = await GetRolesAsync(row, id, designPreview && auth.IsDesignModeActive, discord, token);
			if (roles is null)
				return Error(503, "Discord roles for this server are unavailable. Try again before changing its settings.");
			var libraries = await db.Libraries.AsNoTracking().OrderBy(library => library.Name)
				.Select(library => new LibraryChoice(library.Id, library.Name, library.IsActive, library.DiscordRoleId, library.Language)).ToArrayAsync(token);
			return Results.Json(new
			{
				row.Revision, row.ApplicationRoleId, row.AutoAssignApplicationRole, row.LibraryDeveloperRoleId, row.LibraryDevelopersCanViewUnpublished,
				row.BotDeveloperRoleId, row.BotDevelopersCanViewUnpublished, row.UserRoleId,
				row.LibraryRoleMappingsEnabled, libraryMappings = row.ReadMappings(), roles, libraries
			});
		});

		routes.MapPut("/{guildId}/settings", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, string guildId, UpdateRequest input, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(403);
			if (!TryGuild(guildId, guildIds, out var id))
				return Results.NotFound();

			var row = await db.Set<GuildRoleSettings>().SingleOrDefaultAsync(item => item.GuildId == guildId, token);
			if (row is null)
				return Results.NotFound();
			if (input.ExpectedRevision != row.Revision)
				return Error(409, "Server settings changed. Reload them and try again.");

			var roles = await GetRolesAsync(row, id, designPreview && auth.IsDesignModeActive, discord, token);
			if (roles is null)
				return Error(503, "Discord roles for this server are unavailable. Try again before changing its settings.");
			bool ValidRole(string? value) => value is null || roles.Any(role => role.Id == value);
			if (!ValidRole(input.LibraryDeveloperRoleId) || !ValidRole(input.BotDeveloperRoleId) || !ValidRole(input.UserRoleId)
				|| (input.ApplicationRoleId is not null && !roles.Any(role => role.Id == input.ApplicationRoleId && role.AssignableToBots)))
				return Error(400, "Choose roles that are available in this server. The Application role must be safe to assign to bots.");

			if (input.LibraryRoleMappingsEnabled == true && input.LibraryDeveloperRoleId is null)
				return Error(400, "Choose a Library Developer role before enabling library role mappings.");

			var mappingEnabled = input.LibraryDeveloperRoleId is not null && (input.LibraryRoleMappingsEnabled ?? row.LibraryRoleMappingsEnabled);
			var existing = row.ReadMappings();
			var mappings = input.LibraryMappings ?? existing;
			if (mappings.Count > 250)
				return Error(400, "There are too many library role mappings.");
			var libraries = await db.Libraries.AsNoTracking()
				.Select(library => new LibraryChoice(library.Id, library.Name, library.IsActive, library.DiscordRoleId, library.Language)).ToArrayAsync(token);
			var validLibraries = libraries.Where(library => library.IsActive).Select(library => library.Id.ToString("D")).ToHashSet(StringComparer.Ordinal);
			if (mappings.Any(pair =>
				pair.Value is null || (!string.Equals(existing.GetValueOrDefault(pair.Key), pair.Value, StringComparison.Ordinal)
					&& (!mappingEnabled || !roles.Any(role => role.Id == GuildRoleSettings.Format(pair.Key)) || !validLibraries.Contains(pair.Value)))))
				return Error(400, "Choose roles in this server and libraries from the catalog.");

			// Leave existing legacy assignments intact until an admin explicitly resolves them.
			if (mappings.Where(pair => !string.Equals(existing.GetValueOrDefault(pair.Key), pair.Value, StringComparison.Ordinal))
				.Any(changed => mappings.Any(other => other.Key != changed.Key
					&& ResolvesTo(libraries, other, Guid.Parse(changed.Value)))))
				return Error(400, "Choose only one role per library.");

			if (input.AutoAssignApplicationRole == true && input.ApplicationRoleId is null)
				return Error(400, "Choose an Application role before enabling auto-assign.");

			if ((input.LibraryDevelopersCanViewUnpublished == true && input.LibraryDeveloperRoleId is null)
				|| (input.BotDevelopersCanViewUnpublished == true && input.BotDeveloperRoleId is null))
				return Error(400, "Choose a developer role before granting access to unpublished trackers.");

			var keepLibraryGrant = input.LibraryDeveloperRoleId == row.LibraryDeveloperRoleId && row.LibraryDevelopersCanViewUnpublished;
			var keepBotGrant = input.BotDeveloperRoleId == row.BotDeveloperRoleId && row.BotDevelopersCanViewUnpublished;
			row.LibraryDevelopersCanViewUnpublished = input.LibraryDeveloperRoleId is not null && (input.LibraryDevelopersCanViewUnpublished ?? keepLibraryGrant);
			row.BotDevelopersCanViewUnpublished = input.BotDeveloperRoleId is not null && (input.BotDevelopersCanViewUnpublished ?? keepBotGrant);
			row.ApplicationRoleId = input.ApplicationRoleId;
			row.AutoAssignApplicationRole = input.ApplicationRoleId is not null && (input.AutoAssignApplicationRole ?? row.AutoAssignApplicationRole);
			row.LibraryDeveloperRoleId = input.LibraryDeveloperRoleId;
			row.LibraryRoleMappingsEnabled = mappingEnabled;
			row.BotDeveloperRoleId = input.BotDeveloperRoleId;
			row.UserRoleId = input.UserRoleId;
			row.LibraryRolesJson = JsonSerializer.Serialize(mappings);
			await db.SaveChangesAsync(token);
			return Results.Json(new { row.Revision });
		});
	}

	private static bool ResolvesTo(LibraryChoice[] libraries, KeyValuePair<ulong, string> mapping, Guid libraryId)
	{
		if (Guid.TryParse(mapping.Value, out var target))
			return target == libraryId;

		var roleId = GuildRoleSettings.Format(mapping.Key);
		var library = libraries.FirstOrDefault(item => item.Id == libraryId);
		return library is not null && (library.DiscordRoleId == roleId || library.DiscordRoleId is null
			&& !libraries.Any(item => item.DiscordRoleId == roleId)
			&& string.Equals(library.Name, mapping.Value, StringComparison.OrdinalIgnoreCase));
	}

	internal static bool CanAssignApplicationRole(DiscordRole role)
		=> !role.IsManaged && (role.Permissions & (Permissions.Administrator | Permissions.ManageGuild | Permissions.ManageRoles
			| Permissions.ManageChannels | Permissions.ManageWebhooks | Permissions.KickMembers | Permissions.BanMembers | Permissions.ManageMessages)) == 0;

	private static async Task<RoleChoice[]?> GetRolesAsync(GuildRoleSettings row, ulong id, bool localPreview, DiscordClient discord, CancellationToken token)
	{
		if (localPreview)
		{
			RoleChoice[] samples = [
				new(GuildRoleSettings.Format(id ^ (1UL << 60)), "Preview Application", true), new(GuildRoleSettings.Format(id ^ (1UL << 59)), "Preview Library Developer", true),
				new(GuildRoleSettings.Format(id ^ (1UL << 58)), "Preview Bot Developer", true), new(GuildRoleSettings.Format(id ^ (1UL << 57)), "Preview User", true),
				new(GuildRoleSettings.Format(id ^ (1UL << 56)), "Preview Library", true)
			];
			var configured = new[] { row.ApplicationRoleId, row.LibraryDeveloperRoleId, row.BotDeveloperRoleId, row.UserRoleId }
				.OfType<string>().Concat(row.ReadMappings().Keys.Select(GuildRoleSettings.Format));
			return [.. samples.Concat(configured.Select(roleId => new RoleChoice(roleId, $"Imported role {roleId}", true))).DistinctBy(role => role.Id)];
		}

		try
		{
			var guild = await discord.GetGuildAsync(id, fetch: true, cancellationToken: token);
			if (guild.IsUnavailable)
				return null;
			return [.. guild.Roles.Values.Where(role => role.Id != id).OrderByDescending(role => role.Position)
				.Select(role => new RoleChoice(GuildRoleSettings.Format(role.Id), role.Name, CanAssignApplicationRole(role)))];
		}
		catch (Exception ex) when (ex is NotFoundException or UnauthorizedException)
		{
			return null;
		}
	}

	private static bool TryGuild(string value, IReadOnlySet<ulong> guildIds, out ulong id)
		=> ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && guildIds.Contains(id) && value == GuildRoleSettings.Format(id);

	private static IResult Error(int status, string message) => Results.Json(new { message }, statusCode: status);
}
