// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;

using DisCatSharp.Entities.OAuth2;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Entities;

internal sealed record ActivityBootState(string BootId)
{
	internal const string CookieName = "lib_dev_tracking_dash_boot";
}

internal sealed record ActivitySession(
	string SessionId,
	ulong UserId,
	string Username,
	string? DisplayName,
	string? AvatarHash,
	AuthorizationSnapshot Authorization,
	ulong[] GuildIds,
	StoredDiscordAccessToken OAuthToken,
	ActivityLaunchContext? LaunchContext,
	DateTimeOffset CreatedAt,
	DateTimeOffset ExpiresAt,
	string Type,
	string[]? Libraries = null,
	Guid? ExchangeId = null)
{
	public SessionResponse ToResponse(bool localDev = false)
		=> this.BuildResponse(this.Authorization, this.Type, this.Libraries, localDev);

	public SessionResponse ToResponse(AuthorizationSnapshot authorization, bool localDev = false)
		=> this.BuildResponse(authorization, this.Type, this.Libraries, localDev);

	public SessionResponse ToResponse(AuthorizationSnapshot authorization, string type, string[]? libraries, bool localDev = false)
		=> this.BuildResponse(authorization, type, libraries, localDev);

	private SessionResponse BuildResponse(AuthorizationSnapshot authorization, string type, string[]? libraries, bool localDev)
		=> new(
			new ViewerIdentity(this.UserId.ToString(), this.Username, this.DisplayName, this.AvatarHash, type, libraries),
			authorization,
			localDev,
			this.LaunchContext?.GuildId?.ToString(),
			this.LaunchContext?.ChannelId?.ToString());
}

internal sealed record ActivityLaunchContext(
	string? InstanceId,
	ulong? LaunchId,
	string? LocationId,
	string? LocationKind,
	ulong? GuildId,
	ulong? ChannelId);

internal sealed record StoredDiscordAccessToken(
	string AccessToken,
	string TokenType,
	int ExpiresIn,
	string RefreshToken,
	string Scope,
	DateTimeOffset ExpiresAt)
{
	public static StoredDiscordAccessToken FromDiscordToken(DiscordAccessToken token)
	{
		var expiresIn = Math.Max(1, token.ExpiresIn);
		return new StoredDiscordAccessToken(
			token.AccessToken,
			token.TokenType,
			expiresIn,
			token.RefreshToken,
			token.Scope,
			DateTimeOffset.UtcNow.AddSeconds(expiresIn));
	}

	public bool ShouldRefresh(TimeSpan? earlyWindow = null)
	{
		var refreshWindow = earlyWindow ?? TimeSpan.FromMinutes(1);
		return this.ExpiresAt <= DateTimeOffset.UtcNow.Add(refreshWindow);
	}

	public DiscordAccessToken ToDiscordToken()
		=> new(
			this.AccessToken,
			this.TokenType,
			Math.Max(1, (int)Math.Ceiling((this.ExpiresAt - DateTimeOffset.UtcNow).TotalSeconds)),
			this.RefreshToken,
			this.Scope);
}
