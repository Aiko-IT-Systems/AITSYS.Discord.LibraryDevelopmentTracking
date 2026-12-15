// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using DisCatSharp.Entities;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Contracts;

internal sealed record AuthConfigResponse(
	string AppId,
	bool ActivityRequired,
	bool LocalDevAllowed,
	bool LocalDevActive,
	bool DesignModeActive,
	bool PreviewPendingWork);

internal sealed record AuthExchangeRequest(string Code, string? InstanceId, string? GuildId, string? ChannelId);

internal sealed record AuthExchangeResponse(SessionResponse Session, Guid? ExchangeId = null);

internal sealed record AccessTokenResponse(string AccessToken, DateTimeOffset ExpiresAt);

internal sealed record SessionResponse(
	ViewerIdentity User,
	AuthorizationSnapshot Authorization,
	bool LocalDev,
	string? ActiveGuildId,
	string? ActiveChannelId,
	bool CanViewAdmin = false,
	bool CanManageTrackers = false,
	string StartingPage = GuildRoleSettings.TrackerStartingPage,
	bool HideTrackerTab = false);

internal sealed record ViewerIdentity(string Id, string Username, string? DisplayName, string? AvatarHash, string Type, string[]? Libraries);

internal sealed record AuthorizationSnapshot(bool IsAuthorized, bool ViaTeam, bool ViaUserAllowlist, bool ViaGuildAllowlist, bool ViaWhitelistDisabled);

internal sealed record AuthExchangeResult(
	StoredDiscordAccessToken Token,
	DiscordUser User,
	AuthorizationSnapshot Authorization,
	IReadOnlyList<DiscordGuild> Guilds,
	ActivityLaunchContext? LaunchContext,
	string Type,
	string[]? Libraries);

internal sealed record ActivityShareImageResponse(string MediaUrl);

internal sealed record ActivityMediaViewerResponse(string Url);
