// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using DisCatSharp.Entities;
using DisCatSharp.Enums;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

internal static class TestingChannelAccessOverwrites
{
	private const Permissions View = Permissions.AccessChannels;
	internal const Permissions GuestPermissions = View | Permissions.ReadMessageHistory;

	internal static bool IsGuest(DiscordOverwriteBuilder overwrite)
		=> IsGuest(overwrite.Type, overwrite.Allowed, overwrite.Denied);

	internal static bool IsGuest(OverwriteType type, Permissions allowed, Permissions denied)
		=> type == OverwriteType.Member && denied is 0 && (allowed & View) != 0 && (allowed & ~GuestPermissions) == 0;

	internal static bool CanView(DiscordChannel channel, DiscordMember member)
		=> (channel.Flags & ChannelFlags.Obfuscated) == 0
			&& (channel.PermissionsFor(member) & (View | Permissions.Administrator)) != 0;

	internal static bool EveryoneDeniesView(DiscordChannel channel, ulong guild)
		=> channel.PermissionOverwrites.Any(overwrite => overwrite.Type == OverwriteType.Role && overwrite.Id == guild && (overwrite.Denied & View) != 0);

	internal static bool LocksVisibility(ulong guild, IEnumerable<DiscordOverwriteBuilder> overwrites, Func<ulong, bool> structuralMember)
		=> overwrites.Any(overwrite => overwrite.Type == OverwriteType.Role
			? overwrite.Target == guild ? (overwrite.Allowed & View) != 0 : ((overwrite.Allowed | overwrite.Denied) & View) != 0
			: !structuralMember(overwrite.Target) && !IsGuest(overwrite) && ((overwrite.Allowed | overwrite.Denied) & View) != 0);

	// Only the Activity's simple guest grants and the @everyone View Channel bit are editable.
	// Role overwrites and advanced member overrides stay byte-for-byte identical.
	internal static DiscordOverwriteBuilder[]? PlanEdit(ulong guild, bool currentPrivate, bool targetPrivate, IEnumerable<ulong> guests,
		IReadOnlyList<DiscordOverwriteBuilder> overwrites, Func<ulong, bool> structuralMember)
	{
		if (currentPrivate != targetPrivate && LocksVisibility(guild, overwrites, structuralMember))
			return null;

		var desired = targetPrivate ? guests.Where(id => id != guild && !structuralMember(id)).ToHashSet() : [];
		List<DiscordOverwriteBuilder> plan = [];
		var hadEveryone = false;
		foreach (var overwrite in overwrites)
		{
			if (overwrite.Type == OverwriteType.Role && overwrite.Target == guild)
			{
				hadEveryone = true;
				var everyone = new DiscordOverwriteBuilder(guild, OverwriteType.Role) { Allowed = overwrite.Allowed, Denied = overwrite.Denied };
				if (currentPrivate != targetPrivate)
				{
					if (targetPrivate)
						everyone.Deny(View);
					else
						everyone.Remove(View);
				}
				if ((everyone.Allowed | everyone.Denied) != 0 || currentPrivate == targetPrivate)
					plan.Add(everyone);
			}
			else if (overwrite.Type == OverwriteType.Member && !structuralMember(overwrite.Target))
			{
				if (IsGuest(overwrite))
				{
					if (desired.Remove(overwrite.Target))
						plan.Add(overwrite);
				}
				else
				{
					if (desired.Remove(overwrite.Target))
						return null;
					plan.Add(overwrite);
				}
			}
			else
				plan.Add(overwrite);
		}
		if (targetPrivate && !hadEveryone)
			plan.Add(new DiscordOverwriteBuilder(guild, OverwriteType.Role).Deny(View));
		plan.AddRange(desired.Order().Select(id => new DiscordOverwriteBuilder(id).Allow(GuestPermissions)));
		return [.. plan];
	}
}
