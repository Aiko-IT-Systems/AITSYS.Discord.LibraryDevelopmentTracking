// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using DisCatSharp;
using DisCatSharp.ApplicationCommands.Context;
using DisCatSharp.Entities;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

public static class Utilities
{
	/// <summary>
	/// Checks if the user has access to library developer commands and returns access status, the member, and allowed libraries.
	/// </summary>
	/// <param name="ctx">The interaction context.</param>
	/// <param name="config">The Discord configuration.</param>
	///
	/// <returns>
	/// A tuple containing:
	/// <list type="bullet">
	/// <item><description>HasAccess: Whether the user has access.</description></item>
	/// <item><description>Member: The Discord member object, or null if not found.</description></item>
	/// <item><description>AllowedLibraries: A dictionary of allowed library roles, or null if none.</description></item>
	/// </list>
	/// </returns>
	public static async Task<(bool HasAccess, DiscordMember? Member, Dictionary<ulong, DiscordRole>? AllowedLibraries, bool IsAdmin)> CheckAccessAsync(this InteractionContext ctx, DiscordConfig config)
	{
		// TODO: Adjust as needed
		var admin = ctx.User.IsStaff || ctx.UserId is 856780995629154305;

		ctx.Client.Guilds[config.DiscordGuild].Members.TryGetValue(ctx.User.Id, out var member);

		if (!admin && !(member?.RoleIds.Contains(config.LibraryDeveloperRoleId) ?? false))
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent("You need to be a library developer to use this command."));
			return (false, member, null, admin);
		}

		var allowedLibraries = !admin
			? member?.Roles.Where(role => config.LibraryRoleMapping.ContainsKey(role.Id)).ToDictionary(role => role.Id, role => role) ?? []
			: config.LibraryRoleMapping.Select(map => ctx.Client.Guilds[config.DiscordGuild].GetRole(map.Key)!).ToDictionary(role => role.Id, role => role);

		if (allowedLibraries is null or { Count: 0 })
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent("You do not have any library roles assigned to you. Please contact a server administrator."));
			return (false, member, null, admin);
		}

		return (true, member, allowedLibraries, admin);
	}
}
