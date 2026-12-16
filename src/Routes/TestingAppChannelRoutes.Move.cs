// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;

using Microsoft.AspNetCore.Http;

using static AITSYS.Discord.LibraryDevelopmentTracking.Helpers.TrackerHttpResults;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Routes;

internal static partial class TestingAppChannelRoutes
{
	private static bool IsMoveRequest(ChannelInput input)
		=> input.ChannelId is not null && input.TargetCategoryId is not null && !input.Category && !input.Delete
			&& !input.RenameOnly && input.Name is null && !input.Private
			&& input.AppIds is not { Length: > 0 } && input.GuestIds is not { Length: > 0 };

	private static bool CanMove(Access access, DiscordChannel channel, GuildChannelInventory channels,
		IReadOnlyDictionary<ulong, ManagedTestingChannel> managed)
		=> CanList(access, channel) && !IsProtectedTarget(access, channel, channels)
			&& (channel.ParentId is not { } parent
				|| DiscordSnowflake.Format(parent) == access.Settings.AppChannelCategoryId
				|| (channels.FindById(parent) is { } category && CanUseMoveCategory(access, category, channels, managed)));

	private static bool CanUseMoveCategory(Access access, DiscordChannel category, GuildChannelInventory channels,
		IReadOnlyDictionary<ulong, ManagedTestingChannel> managed)
	{
		var id = DiscordSnowflake.Format(category.Id);
		if (!access.Settings.AllowAppChannelCategories || category.Type != ChannelType.Category || category.GuildId != access.Guild.Id
			|| id == access.Settings.AppChannelCategoryId || id == access.Settings.AppChannelBeforeCategoryId
			|| IsProtectedTarget(access, category, channels) || !CanSee(access, category) || !HasSimpleOverwrites(access, category)
			|| !managed.TryGetValue(category.Id, out var saved) || saved.ApplicationId is not null)
			return false;
		var children = channels.GetChildren(category.Id);
		return children.Count is 0 ? saved.CreatorId == DiscordSnowflake.Format(access.Member.Id)
			: children.All(child => CanList(access, child));
	}

	private static bool CanKeepAccessInCategory(Access access, DiscordChannel channel, DiscordChannel category)
		=> HasSimpleOverwrites(access, channel) && (!IsPrivate(category, access.Guild.Id) || IsPrivate(channel, access.Guild.Id));

	private static bool HasMatchingCategoryAccess(Access access, DiscordChannel channel, DiscordChannel category)
		=> channel.PermissionOverwrites.Where(overwrite => !IsStructural(access, channel, overwrite))
			.Select(overwrite => (overwrite.Id, overwrite.Type, overwrite.Allowed, overwrite.Denied)).ToHashSet()
			.SetEquals(category.PermissionOverwrites.Where(overwrite => !IsStructural(access, channel, overwrite))
				.Select(overwrite => (overwrite.Id, overwrite.Type, overwrite.Allowed, overwrite.Denied)));

	private static bool CanUseCategoryAccess(Access access, DiscordChannel channel, GuildChannelInventory channels)
		=> HasSimpleOverwrites(access, channel)
			&& (CanEdit(access, channel, channels)
				|| (channel.ParentId is { } parent && channels.FindById(parent) is { } category
					&& CanManageCategoryAccess(access, category, channels)));

	private static async Task<IResult> MoveAsync(TrackerDbContext db, DiscordClient discord, Access access, ChannelInput input,
		DiscordChannel target, GuildChannelInventory channels, string reason, CancellationToken token)
	{
		var guildId = DiscordSnowflake.Format(access.Guild.Id);
		var managed = await ReadManagedAsync(db, guildId, token);
		if (!CanMove(access, target, channels, managed))
			return Results.NotFound();
		var destination = FindCategory(channels, input.TargetCategoryId);
		var isDefault = input.TargetCategoryId == access.Settings.AppChannelCategoryId;
		if (destination is null || destination.GuildId != access.Guild.Id
			|| (!isDefault && !CanUseMoveCategory(access, destination, channels, managed)))
			return Results.NotFound();
		if (string.IsNullOrEmpty(input.Revision) || input.Revision != Revision(target, [])
			|| string.IsNullOrEmpty(input.CategoryRevision) || input.CategoryRevision != Revision(destination, channels.GetChildren(destination.Id)))
			return Error(409, "The channel or destination changed. Refresh before moving it.");
		if (target.ParentId == destination.Id)
			return Error(400, "The app channel is already in this category.");
		if (!isDefault && target.IsNsfw != destination.IsNsfw)
			return Error(409, "The channel and category have different age restrictions.");
		if (input.UseCategoryAccess && (isDefault || !CanUseCategoryAccess(access, target, channels)))
			return Error(403, "You cannot replace this channel’s access with the destination category’s access.");
		if (!isDefault && !input.UseCategoryAccess && !CanKeepAccessInCategory(access, target, destination))
			return Error(409, "A public channel cannot keep public access inside a private category. Use category access or make the channel private first.");
		var capacity = MeasureCapacity(channels.All.Select(channel => (channel.Type, channel.ParentId)));
		if (capacity.ChildSlots(destination.Id, selfService: !isDefault).Remaining is 0)
			return Error(409, "The destination category is full.");
		if (channels.GetChildren(destination.Id).Any(channel => string.Equals(channel.Name, target.Name, StringComparison.OrdinalIgnoreCase)))
			return Error(409, "That name is already in use at this location.");

		var plan = input.UseCategoryAccess
			? destination.PermissionOverwrites.Where(overwrite => !IsStructural(access, target, overwrite))
				.Select(overwrite => new DiscordOverwriteBuilder(overwrite)).Concat(StructuralOverwrites(access, target)).ToArray()
			: null;
		await MoveAndVerifyAsync(discord, access, target, destination, plan, reason, token);
		return Results.Json(new { updated = 1 });
	}

	private static async Task MoveAndVerifyAsync(DiscordClient discord, Access access, DiscordChannel channel,
		DiscordChannel destination, DiscordOverwriteBuilder[]? plan, string reason, CancellationToken token)
	{
		var expectedOverwrites = plan ?? ReadOverwrites(channel);
		await channel.ModifyAsync(edit =>
		{
			edit.Parent = destination;
			if (plan is not null)
				edit.PermissionOverwrites = plan;
			edit.AuditLogReason = reason;
		}, cancellationToken: token);
		var current = await discord.GetChannelAsync(channel.Id, fetch: true, cancellationToken: token);
		if (current.Type != ChannelType.Application || current.GuildId != access.Guild.Id || current.ApplicationId != channel.ApplicationId
			|| current.ParentId != destination.Id || current.IsNsfw != channel.IsNsfw
			|| current.PermissionOverwrites.Count != expectedOverwrites.Length
			|| !expectedOverwrites.All(expected => current.PermissionOverwrites.Any(actual => actual.Id == expected.Target && actual.Type == expected.Type
				&& actual.Allowed == expected.Allowed && actual.Denied == expected.Denied)))
			throw new HttpRequestException("Discord did not retain the requested App Channel parent and access.");
	}
}
