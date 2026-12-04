// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using DisCatSharp;
using DisCatSharp.ApplicationCommands.Context;
using DisCatSharp.Entities;
using DisCatSharp.Exceptions;

using Microsoft.Extensions.DependencyInjection;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

public static class Utilities
{
	/// <summary>Returns the library roles the caller can use across configured servers.</summary>
	internal static async Task<(bool HasAccess, Dictionary<ulong, string> Roles, bool IsAdmin)> CheckAccessAsync(this InteractionContext ctx, DiscordConfig config)
	{
		var admin = ctx.User.IsStaff || ctx.UserId is 856780995629154305;
		if (admin)
			return (true, [], true);

		var factory = DiscordBot.TrackerScopeFactory ?? throw new InvalidOperationException("The tracker database is still starting up.");
		await using var scope = factory.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
		var settings = await GuildRoleSettings.ListAsync(db, config);
		var memberships = await Task.WhenAll(settings.Where(row => row.LibraryDeveloperRoleId is not null).Select(async row =>
		{
			if (!ulong.TryParse(row.GuildId, out var guildId) || !ctx.Client.Guilds.TryGetValue(guildId, out var guild) || guild.IsUnavailable)
				return (Row: row, Member: (DiscordMember?)null);
			try
			{
				return (Row: row, Member: await guild.TryGetMemberAsync(ctx.UserId, fetch: true));
			}
			catch (Exception ex) when (ex is NotFoundException or UnauthorizedException)
			{
				return (Row: row, Member: (DiscordMember?)null);
			}
		}));
		var roles = new Dictionary<ulong, string>();
		foreach (var (row, member) in memberships)
			if (member is { IsBot: false } && GuildRoleSettings.HasRole(row.LibraryDeveloperRoleId, member.RoleIds))
				foreach (var (roleId, library) in row.LibraryRoles())
					if (member.RoleIds.Contains(roleId))
						roles[roleId] = library;

		if (roles.Count is 0)
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent("You need a Library Developer role and a mapped library role to use this command."));
		return (roles.Count is not 0, roles, false);
	}
}
