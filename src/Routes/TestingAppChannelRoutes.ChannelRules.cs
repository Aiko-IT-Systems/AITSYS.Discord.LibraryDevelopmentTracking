// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using DisCatSharp.Entities;
using DisCatSharp.Enums;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

internal static partial class TestingAppChannelRoutes
{
	private static bool IsProtectedTarget(Access access, DiscordChannel channel, GuildChannelInventory channels)
		=> TrackerAppChannelProtection.IsProtectedTarget(channel, channels.GetChildren(channel.Id), access.TrackerId);

	private static bool CanAddAppChannel(Access access, DiscordChannel category, GuildChannelInventory channels,
		IReadOnlyDictionary<ulong, ManagedTestingChannel> managed)
		=> category.Type == ChannelType.Category && CanDelete(access, category, channels, managed);

	private static bool CanDelete(Access access, DiscordChannel channel, GuildChannelInventory channels,
		IReadOnlyDictionary<ulong, ManagedTestingChannel> managed)
	{
		if (IsProtectedTarget(access, channel, channels) || !IsDeletionTargetInScope(access.Guild.Id, channel, managed, requireActivityManagement: false))
			return false;
		if (channel.Type == ChannelType.Application)
			return CanList(access, channel) && HasSimpleOverwrites(access, channel)
				&& (CanEdit(access, channel, channels) || (channel.ParentId is { } parent && channels.FindById(parent) is { } category && CanManageCategoryAccess(access, category, channels)));
		if (!access.Settings.AllowAppChannelCategories || !CanSee(access, channel) || !HasSimpleOverwrites(access, channel)
			|| DiscordSnowflake.Format(channel.Id) == access.Settings.AppChannelCategoryId || DiscordSnowflake.Format(channel.Id) == access.Settings.AppChannelBeforeCategoryId)
			return false;
		var children = channels.GetChildren(channel.Id);
		return children.Count is 0
			? managed[channel.Id].CreatorId == DiscordSnowflake.Format(access.Member.Id)
			: CanManageCategoryAccess(access, channel, channels) && children.All(child => IsDeletionTargetInScope(access.Guild.Id, child, managed, requireActivityManagement: true));
	}

	private static bool CanList(Access access, DiscordChannel channel)
		=> channel.GuildId == access.Guild.Id && channel.Type == ChannelType.Application
			&& TrackerAppChannelProtection.AssociatedApplicationId(channel, access.TrackerId) is { } app
			&& access.Apps.ContainsKey(app) && CanSee(access, channel);

	private static bool CanSee(Access access, DiscordChannel channel)
		=> TestingChannelAccessOverwrites.CanView(channel, access.Member);

	private static bool CanEdit(Access access, DiscordChannel channel, GuildChannelInventory channels,
		IReadOnlyDictionary<ulong, ManagedTestingChannel>? managed = null)
		=> !IsProtectedTarget(access, channel, channels)
			&& (channel.Type == ChannelType.Category ? CanManageCategoryAccess(access, channel, channels)
				|| (managed is not null && CanDelete(access, channel, channels, managed) && channels.GetChildren(channel.Id).Count is 0)
				: CanList(access, channel)
					&& channel.ParentId is { } parent && DiscordSnowflake.Format(parent) == access.Settings.AppChannelCategoryId
					&& (IsPrivate(channel, access.Guild.Id) || !LocksVisibility(access, channel)));

	private static bool CanManageCategoryAccess(Access access, DiscordChannel channel, GuildChannelInventory channels)
	{
		if (!access.Settings.AllowAppChannelCategories || channel.GuildId != access.Guild.Id || channel.Type != ChannelType.Category
			|| DiscordSnowflake.Format(channel.Id) == access.Settings.AppChannelCategoryId || DiscordSnowflake.Format(channel.Id) == access.Settings.AppChannelBeforeCategoryId
			|| !CanSee(access, channel) || !HasSimpleOverwrites(access, channel))
			return false;
		var children = channels.GetChildren(channel.Id);
		if (children.Count is 0)
			return false;

		var isPrivate = IsPrivate(channel, access.Guild.Id);
		var guests = GuestIds(access, channel);
		return children.All(child => CanList(access, child) && HasSimpleOverwrites(access, child)
			&& IsPrivate(child, access.Guild.Id) == isPrivate && GuestIds(access, child).SequenceEqual(guests));
	}

	private static bool IsStructural(Access access, DiscordChannel channel, DiscordOverwrite overwrite)
		=> overwrite.Type == OverwriteType.Member && IsStructuralMember(access, channel, overwrite.Id);

	private static bool IsStructuralMember(Access access, DiscordChannel channel, ulong id)
		=> id == channel.ApplicationId || id == access.TrackerId;

	private static DiscordOverwriteBuilder[] ReadOverwrites(DiscordChannel channel)
		=> [.. channel.PermissionOverwrites.Select(overwrite => new DiscordOverwriteBuilder(overwrite))];

	private static bool LocksVisibility(Access access, DiscordChannel channel)
		=> TestingChannelAccessOverwrites.LocksVisibility(access.Guild.Id, ReadOverwrites(channel), person => IsStructuralMember(access, channel, person));

	private static bool IsGuestOverwrite(DiscordOverwrite overwrite)
		=> TestingChannelAccessOverwrites.IsGuest(overwrite.Type, overwrite.Allowed, overwrite.Denied);

	private static IEnumerable<DiscordOverwriteBuilder> StructuralOverwrites(Access access, DiscordChannel channel)
		=> channel.PermissionOverwrites.Where(overwrite => IsStructural(access, channel, overwrite)).Select(overwrite => new DiscordOverwriteBuilder(overwrite));

	private static bool HasSimpleOverwrites(Access access, DiscordChannel channel)
		=> channel.PermissionOverwrites.All(overwrite => IsStructural(access, channel, overwrite)
			|| (overwrite.Type == OverwriteType.Role && overwrite.Id == access.Guild.Id && overwrite.Allowed == 0 && (overwrite.Denied & ~View) == 0)
			|| IsGuestOverwrite(overwrite));

	private static bool IsPrivate(DiscordChannel channel, ulong guild)
		=> TestingChannelAccessOverwrites.EveryoneDeniesView(channel, guild);

	private static string[] GuestIds(Access access, DiscordChannel channel)
		=> [.. channel.PermissionOverwrites.Where(overwrite => IsGuestOverwrite(overwrite) && !IsStructural(access, channel, overwrite))
			.Select(overwrite => DiscordSnowflake.Format(overwrite.Id)).Order(StringComparer.Ordinal)];
}
