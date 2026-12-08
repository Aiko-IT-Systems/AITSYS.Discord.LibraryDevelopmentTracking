// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using DisCatSharp.Entities;
using DisCatSharp.Enums;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

internal static class TrackerAppChannelProtection
{
	// These two operational channels stay protected if Discord omits application_id.
	internal const ulong CapTrackingChannelId = 1549864449371021403;
	internal const ulong AppAlphaTrackingChannelId = 1556051284597936179;
	internal const ulong PreviewTrackerId = 900000000000000103;
	internal const string Message = "Tracker channels and categories containing them are protected.";

	internal static bool IsProtected(ulong channelId, ulong? applicationId, ulong? trackerId)
		=> IsKnownTrackerChannel(channelId) || (trackerId is > 0 && applicationId == trackerId);

	internal static bool IsProtected(DiscordChannel channel, ulong? trackerId)
		=> IsProtected(channel.Id, channel.Type == ChannelType.Application ? channel.ApplicationId : null, trackerId);

	internal static bool IsProtectedTarget(DiscordChannel channel, IReadOnlyList<DiscordChannel> channels, ulong trackerId)
		=> IsProtected(channel, trackerId)
			|| (channel.Type == ChannelType.Category && channels.Any(child => child.ParentId == channel.Id && IsProtected(child, trackerId)));

	internal static ulong? AssociatedApplicationId(DiscordChannel channel, ulong trackerId)
		=> channel.ApplicationId ?? (IsKnownTrackerChannel(channel.Id) ? trackerId : null);

	private static bool IsKnownTrackerChannel(ulong channelId)
		=> channelId is CapTrackingChannelId or AppAlphaTrackingChannelId;
}
