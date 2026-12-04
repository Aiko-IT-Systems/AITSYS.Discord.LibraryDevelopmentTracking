// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Entities.OAuth2;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Entities;

internal sealed record ActivityBootState(string BootId)
{
	internal const string CookieName = "lib_dev_tracking_dash_boot";
}

internal sealed class ActivityAuthService(DiscordClient discordClient, Config config, ILogger<ActivityAuthService> logger, ILoggerFactory loggerFactory, IServiceScopeFactory trackerScopeFactory)
{
	internal const string SessionCookieName = "lib_dev_tracking_dash_session";
	internal const string ApplicationChannelInstanceId = "example-cl-instance";

	private const string ActivityRedirectUri = "https://127.0.0.1";

	private static readonly TimeSpan s_applicationCacheLifetime = TimeSpan.FromMinutes(10);

	private readonly DiscordClient _discordClient = discordClient;

	private readonly Config _config = config;

	private readonly ILogger<ActivityAuthService> _logger = logger;

	private readonly ILoggerFactory _loggerFactory = loggerFactory;

	private readonly Lock _gate = new();

	private CachedApplicationInfo? _cachedApplicationInfo;

	private DiscordOAuth2Client? _oauthClient;

	public bool IsLocalDevAllowed(HttpRequest request)
		=> this._config.DiscordConfig.AllowLocalDev
			&& !this._config.DesignMode.IsActive
			&& HostAllowlist.IsLocalHost(request.Host.Host);

	public bool IsDesignModeAdmin
		=> this._config.DesignMode.IsActive && this._config.DesignMode.GrantAdmin;

	public bool IsDesignModeActive => this._config.DesignMode.IsActive;

	public async Task<AuthConfigResponse> GetAuthConfigAsync(HttpRequest request)
	{
		if (this.IsLocalDevAllowed(request))
			return new AuthConfigResponse(this._config.DiscordConfig.EmulatedAppId?.ToString() ?? "0", false, true, true, false, false);

		if (this._config.DesignMode.IsActive && HostAllowlist.IsLocalHost(request.Host.Host))
			return new AuthConfigResponse(
				this._config.DiscordConfig.EmulatedAppId!.Value.ToString(),
				true,
				true,
				false,
				true,
				this._config.DesignMode.PreviewPendingWork);

		var application = await this.GetApplicationInfoAsync();
		return new AuthConfigResponse(
			application.Id.ToString(),
			!this.IsLocalDevAllowed(request),
			this._config.DiscordConfig.AllowLocalDev,
			this.IsLocalDevAllowed(request),
			false,
			false);
	}

	public async Task<string> GetDiscordActivityHostAsync()
	{
		var application = await this.GetApplicationInfoAsync();
		return HostAllowlist.GetDiscordActivityHost(application.Id);
	}

	public async Task<AuthExchangeResult> ExchangeCodeAsync(string code, string? instanceId, string? requestedChannelId)
	{
		var application = await this.GetApplicationInfoAsync(forceRefresh: false);
		var oauthApplicationId = this._config.DesignMode.IsActive
			? this._config.DiscordConfig.EmulatedAppId!.Value
			: application.Id;
		if (this._config.DesignMode.IsActive && application.Id != oauthApplicationId)
			throw new InvalidOperationException("discord_config.emulated_app_id must match the configured bot application ID in design mode.");
		var oauthClient = this.GetOrCreateOAuthClient(oauthApplicationId);
		var token = await oauthClient.ExchangeAccessTokenAsync(code);
		var user = await oauthClient.GetCurrentUserAsync(token);
		var type = "External";
		List<string>? libraries = null;

		IReadOnlyList<DiscordGuild> guilds;
		try
		{
			guilds = [.. await oauthClient.GetCurrentUserGuildsAsync(token)];
		}
		catch (Exception ex)
		{
			this._logger.LogWarning(ex, "Failed to fetch OAuth2 guild list for user {UserId}; continuing with user/team checks only.", user.Id);
			guilds = [];
		}

		if (!this._config.DesignMode.IsActive)
		{
			var access = await this.ResolveMemberRolesAsync(user.Id, guilds.Select(guild => guild.Id), default);
			type = access.Type;
			libraries = access.Libraries?.ToList();
		}

		if (user.IsStaff)
			type = "Employee";
		else if (user.Id is 856780995629154305)
			type = "Admin";

		// Local Discord Test Mode can provide a synthetic instance ID. It cannot
		// be verified through the bot REST client, and design mode has no gateway
		// cache. Keep this bypass scoped to the guarded local preview process.
		var launchContext = this._config.DesignMode.IsActive
			? null
			: await this.ResolveLaunchContextAsync(requestedChannelId, instanceId, user.Id);

		var authorization = this.IsDesignModeAdmin
			? new AuthorizationSnapshot(true, false, false, false, false)
			: this.Authorize(application, user.Id, guilds.Select(g => g.Id));
		if (this.IsDesignModeAdmin)
		{
			type = "Admin";
			libraries = [.. await this.GetDesignLibraryIdsAsync(default)];
		}
		if (!authorization.IsAuthorized)
		{
			this._logger.LogWarning("Denied activity access for user {UserId}.", user.Id);
			throw new UnauthorizedAccessException("This maze isn't meant for you");
		}

		return new AuthExchangeResult(StoredDiscordAccessToken.FromDiscordToken(token), user, authorization, guilds, launchContext, type, libraries?.ToArray());
	}

	public async Task<ActivityLaunchContext?> ResolveLaunchContextAsync(string? channelId, string? instanceId, ulong userId)
	{
		if (string.IsNullOrWhiteSpace(instanceId))
			return null;

		if (instanceId is ApplicationChannelInstanceId && channelId is not null)
		{
			try
			{
				var channel = await this._discordClient.GetChannelAsync(ulong.Parse(channelId), fetch: true);
				if (channel.Type is not ChannelType.Application)
					throw new UnauthorizedAccessException("The Discord activity instance is not in an application channel.");

				if (channel.GuildId is not { } guildId || !this._discordClient.Guilds.TryGetValue(guildId, out var guild))
					throw new UnauthorizedAccessException("The Discord application channel's guild could not be verified.");

				var member = await guild.TryGetMemberAsync(userId, fetch: true);
				return member is null || (channel.PermissionsFor(member) & Permissions.AccessChannels) != Permissions.AccessChannels
					? throw new UnauthorizedAccessException("You do not have access to this Discord application channel.")
					: new ActivityLaunchContext(
					instanceId,
					null,
					channel.Id.ToString(),
					channel.Type.ToString(),
					guildId,
					channel.Id);
			}
			catch (Exception ex)
			{
				this._logger.LogWarning("Failed to resolve channel {ChannelId} for user {UserId}. Exception: {Exception}", channelId.Replace("\r", string.Empty).Replace("\n", string.Empty), userId, ex.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty));
				throw new UnauthorizedAccessException("The Discord activity instance could not be validated.");
			}
		}

		var instance = await this.GetActivityInstanceAsync(instanceId);
		if (instance is null)
		{
			this._logger.LogWarning("Denied activity access for user {UserId}: activity instance {InstanceId} was not found.", userId, instanceId.Replace("\r", string.Empty).Replace("\n", string.Empty));
			throw new UnauthorizedAccessException("The Discord activity instance is no longer valid.");
		}

		var instanceUserIds = instance.Users.Select(x => x.ToString()).ToArray();
		this._logger.LogInformation(
			"Fetched Discord activity instance {InstanceId} for user {UserId}: application={ApplicationId}, launch={LaunchId}, locationId={LocationId}, locationKind={LocationKind}, guildId={GuildId}, channelId={ChannelId}, users=[{Users}], raw={RawInstance}",
			instance.InstanceId,
			userId,
			instance.ApplicationId,
			instance.LaunchId,
			instance.Location?.Id,
			instance.Location?.Kind,
			instance.Location?.GuildId,
			instance.Location?.ChannelId,
			string.Join(", ", instanceUserIds),
			JsonSerializer.Serialize(instance));

		if (!instance.Users.Contains(userId))
		{
			this._logger.LogWarning(
				"Denied activity access for user {UserId}: activity instance {InstanceId} does not include the user. Instance users were [{Users}].",
				userId,
				instanceId.Replace("\r", string.Empty).Replace("\n", string.Empty),
				string.Join(", ", instanceUserIds).Replace("\r", string.Empty).Replace("\n", string.Empty));
			throw new UnauthorizedAccessException("You are not part of the active Discord activity instance.");
		}

		return new ActivityLaunchContext(
			instance.InstanceId?.ToString() ?? instanceId,
			instance.LaunchId,
			instance.Location?.Id?.ToString(),
			instance.Location?.Kind?.ToString(),
			instance.Location?.GuildId,
			instance.Location?.ChannelId);
	}

	public AuthorizationSnapshot Authorize(DiscordApplication application, ulong userId, IEnumerable<ulong> guildIds)
	{
		var allowedUsers = new HashSet<ulong>(this._config.DiscordConfig.AllowedUserIds);
		var allowedGuilds = new HashSet<ulong>(this._config.DiscordConfig.AllowedGuildIds);
		var teamUserIds = application.Members?.Select(x => x.Id).ToHashSet() ?? [];
		var providedGuilds = guildIds.ToHashSet();

		var viaWhitelistDisabled = !this._config.DiscordConfig.EnableWhitelist && !this._config.DiscordConfig.UserAllowlistOnly;
		var viaTeam = teamUserIds.Contains(userId);
		var viaUserAllowlist = allowedUsers.Contains(userId);
		var viaGuildAllowlist = providedGuilds.Any(allowedGuilds.Contains);
		var isAuthorized = this._config.DiscordConfig.UserAllowlistOnly
			? viaUserAllowlist
			: viaWhitelistDisabled || viaTeam || viaUserAllowlist || viaGuildAllowlist;

		return new AuthorizationSnapshot(isAuthorized, viaTeam, viaUserAllowlist, viaGuildAllowlist, viaWhitelistDisabled);
	}

	public async Task<AuthorizationSnapshot> ReauthorizeAsync(ActivitySession session)
	{
		if (this.IsDesignModeAdmin)
			return new AuthorizationSnapshot(true, false, false, false, false);

		var application = await this.GetApplicationInfoAsync(forceRefresh: true);
		return this.Authorize(application, session.UserId, session.GuildIds);
	}

	public async Task<(string Type, string[]? Libraries)> RefreshLibraryRolesAsync(ActivitySession session, CancellationToken cancellationToken)
	{
		if (this.IsDesignModeAdmin)
			return ("Admin", await this.GetDesignLibraryIdsAsync(cancellationToken));

		var access = await this.ResolveMemberRolesAsync(session.UserId, session.GuildIds, cancellationToken);
		return (session.Type is "Admin" or "Employee" ? session.Type : access.Type, access.Libraries);
	}

	internal async Task<string[]> GetDesignLibraryIdsAsync(CancellationToken token)
	{
		await using var scope = trackerScopeFactory.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
		var mapping = await GuildRoleSettings.ReadLibraryRolesAsync(db, this._config.DiscordConfig, token);
		var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
		return [.. (await tracker.ResolveLibrariesAsync(mapping, mapping.Keys, token)).Select(library => library.Id.ToString("D"))];
	}

	private async Task<(string Type, string[]? Libraries)> ResolveMemberRolesAsync(ulong userId, IEnumerable<ulong> guildIds, CancellationToken token)
	{
		await using var scope = trackerScopeFactory.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
		var settings = (await GuildRoleSettings.ListAsync(db, this._config.DiscordConfig, token))
			.ToDictionary(row => row.GuildId, StringComparer.Ordinal);
		var roles = await Task.WhenAll(guildIds.Distinct().Select(async guildId =>
		{
			if (!settings.TryGetValue(GuildRoleSettings.Format(guildId), out var row)
				|| (row.LibraryDeveloperRoleId is null && !row.TestBotsEnabled)
				|| !this._discordClient.Guilds.TryGetValue(guildId, out var guild) || guild.IsUnavailable)
				return (Row: row, Member: (DiscordMember?)null);

			try
			{
				return (Row: row, Member: await guild.TryGetMemberAsync(userId, fetch: true, cancellationToken: token));
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				this._logger.LogWarning(ex, "Unable to verify Activity roles for user {UserId} in server {GuildId}.", userId, guildId);
				return (Row: row, Member: (DiscordMember?)null);
			}
		}));
		var libraryDeveloper = false;
		var botDeveloper = false;
		var mapping = new Dictionary<ulong, string>();
		foreach (var (row, member) in roles)
		{
			if (row is null || member is not { IsBot: false })
				continue;
			botDeveloper |= row.AllowsTestBots(member.RoleIds);
			if (!GuildRoleSettings.HasRole(row.LibraryDeveloperRoleId, member.RoleIds))
				continue;

			libraryDeveloper = true;
			foreach (var (roleId, target) in row.LibraryRoles())
				if (member.RoleIds.Contains(roleId))
					mapping[roleId] = target;
		}

		var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
		var libraries = await tracker.ResolveLibrariesAsync(mapping, mapping.Keys, token);
		return (libraryDeveloper ? "Library Developer" : botDeveloper ? "Bot Developer" : "External",
			libraryDeveloper ? [.. libraries.Select(library => library.Id.ToString("D"))] : null);
	}

	public async Task<StoredDiscordAccessToken> GetValidAccessTokenAsync(ActivitySessionStore sessions, ActivitySession session, bool forceRefresh = false)
	{
		if (!forceRefresh && !session.OAuthToken.ShouldRefresh())
			return session.OAuthToken;

		var application = await this.GetApplicationInfoAsync(forceRefresh: false);
		var oauthClient = this.GetOrCreateOAuthClient(application.Id);
		var refreshedToken = await oauthClient.RefreshAccessTokenAsync(session.OAuthToken.ToDiscordToken());
		var storedToken = StoredDiscordAccessToken.FromDiscordToken(refreshedToken);
		sessions.UpdateOAuthToken(session.SessionId, storedToken);
		this._logger.LogInformation("Refreshed Discord OAuth token for activity user {UserId}.", session.UserId);
		return storedToken;
	}

	internal async Task<string[]?> ResolveLibraryNamesAsync(string[]? configuredNames, CancellationToken cancellationToken = default)
		=> configuredNames is null ? null : [.. (await this.ResolveTrackerLibrariesAsync(configuredNames, cancellationToken)).Select(item => item.Name)];

	internal async Task<bool> CanEditTrackerLibraryAsync(ActivitySession session, Guid libraryId, CancellationToken cancellationToken = default)
	{
		if (this.IsDesignModeAdmin)
			return true;

		var user = await this._discordClient.GetUserAsync(session.UserId, cancellationToken: cancellationToken);
		if (user.IsStaff || session.UserId is 856780995629154305)
			return true;
		var access = await this.ResolveMemberRolesAsync(session.UserId, session.GuildIds, cancellationToken);
		return access.Type is "Library Developer" && access.Libraries?.Contains(libraryId.ToString("D")) == true;
	}

	internal async Task<(Guid Id, string Name)[]> ResolveTrackerLibrariesAsync(string[]? configuredNames, CancellationToken cancellationToken)
	{
		if (configuredNames is not { Length: > 0 })
			return [];

		var ids = configuredNames.Select(value => Guid.TryParse(value, out var id) ? id : Guid.Empty)
			.Where(id => id != Guid.Empty).Distinct().ToArray();
		if (ids.Length is 0)
			return [];

		await using var scope = trackerScopeFactory.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
		var libraries = await db.Libraries.AsNoTracking().Where(library => ids.Contains(library.Id))
			.Select(library => new { library.Id, library.Name }).ToArrayAsync(cancellationToken);
		return [.. libraries.Select(library => (library.Id, library.Name))];
	}

	internal async Task<bool> CanViewUnpublishedTrackersAsync(ActivitySession session, CancellationToken token)
	{
		if (this.IsDesignModeAdmin || session.UserId is 856780995629154305
			|| session.Type is "Employee" && await this.CanManageTrackersAsync(session))
			return true;

		await using var scope = trackerScopeFactory.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
		return await GuildRoleSettings.CanViewUnpublishedTrackersAsync(db, this._config.DiscordConfig, this._discordClient,
			session.UserId, session.GuildIds, token);
	}

	internal async Task<bool> HasAdminViewerRoleAsync(ActivitySession session, CancellationToken token)
	{
		var config = this._config.DiscordConfig;
		if (config.AdminViewerRoleId is 0 || config.AdminViewerRoleId == config.DiscordGuild
			|| !session.GuildIds.Contains(config.DiscordGuild)
			|| !this._discordClient.Guilds.TryGetValue(config.DiscordGuild, out var guild) || guild.IsUnavailable)
			return false;

		try
		{
			return await guild.TryGetMemberAsync(session.UserId, fetch: true, cancellationToken: token) is { IsBot: false } member
				&& member.RoleIds.Contains(config.AdminViewerRoleId);
		}
		catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException)
		{
			return false;
		}
	}

	public async Task<bool> CanManageTrackersAsync(ActivitySession session)
	{
		if (this.IsDesignModeAdmin)
			return true;

		if (session.UserId is 856780995629154305)
			return true;

		var user = await this._discordClient.GetUserAsync(session.UserId);
		return user.IsStaff;
	}

	private DiscordOAuth2Client GetOrCreateOAuthClient(ulong applicationId)
	{
		lock (this._gate)
		{
			if (this._oauthClient is not null && this._oauthClient.ClientId == applicationId)
				return this._oauthClient;

			var rsaKeyPath = Environment.GetEnvironmentVariable("DCS_OAUTH_RSA_KEY_PATH");
			if (string.IsNullOrWhiteSpace(rsaKeyPath))
				rsaKeyPath = Path.Combine(AppContext.BaseDirectory, "dcs_oauth_rsa.sdcs");

			this._oauthClient = new DiscordOAuth2Client(new DiscordOAuth2ClientConfiguration
			{
				ClientId = applicationId,
				ClientSecret = this._config.DiscordConfig.DiscordClientSecret,
				RedirectUri = ActivityRedirectUri,
				Timeout = TimeSpan.FromMinutes(4),
				UseRelativeRateLimit = false,
				LoggerFactory = this._loggerFactory,
				MinimumLogLevel = LogLevel.Error,
				LogTimestampFormat = "yyyy-MM-dd HH:mm:ss zzz",
				RsaKeyFilePath = Path.GetFullPath(rsaKeyPath)
			});
			return this._oauthClient;
		}
	}

	private async Task<DiscordApplication> GetApplicationInfoAsync(bool forceRefresh = false)
	{
		CachedApplicationInfo? cached;
		lock (this._gate)
		{
			cached = this._cachedApplicationInfo;
			if (!forceRefresh && cached is not null && cached.ExpiresAt > DateTimeOffset.UtcNow)
				return cached.Application;
		}

		var application = await this._discordClient.GetCurrentApplicationInfoAsync();
		lock (this._gate)
		{
			this._cachedApplicationInfo = new CachedApplicationInfo(application, DateTimeOffset.UtcNow.Add(s_applicationCacheLifetime));
		}

		return application;
	}

	private async Task<DiscordActivityInstance?> GetActivityInstanceAsync(string instanceId)
	{
		try
		{
			return await this._discordClient.GetActivityInstanceAsync(instanceId);
		}
		catch (NotFoundException)
		{
			this._logger.LogWarning("Discord activity instance lookup returned 404 for {InstanceId}.", instanceId.Replace("\r", string.Empty).Replace("\n", string.Empty));
			return null;
		}
		catch (Exception ex)
		{
			this._logger.LogError("Discord activity instance lookup failed for {InstanceId}. Exception: {Exception}", instanceId.Replace("\r", string.Empty).Replace("\n", string.Empty), ex.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty));
			throw;
		}
	}

	private sealed record CachedApplicationInfo(DiscordApplication Application, DateTimeOffset ExpiresAt);
}

internal sealed record AuthConfigResponse(
	string AppId,
	bool ActivityRequired,
	bool LocalDevAllowed,
	bool LocalDevActive,
	bool DesignModeActive,
	bool PreviewPendingWork);

internal sealed record AuthExchangeRequest(string Code, string? InstanceId, string? GuildId, string? ChannelId);

internal sealed record AuthExchangeResponse(SessionResponse Session);

internal sealed record AccessTokenResponse(string AccessToken, DateTimeOffset ExpiresAt);

internal sealed record SessionResponse(
	ViewerIdentity User,
	AuthorizationSnapshot Authorization,
	bool LocalDev,
	string? ActiveGuildId,
	string? ActiveChannelId,
	bool CanViewAdmin = false);


internal sealed record ViewerIdentity(string Id, string Username, string? DisplayName, string? AvatarHash, string Type, string[]? Libraries);

internal sealed record AuthorizationSnapshot(bool IsAuthorized, bool ViaTeam, bool ViaUserAllowlist, bool ViaGuildAllowlist, bool ViaWhitelistDisabled);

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
	string[]? Libraries = null)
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

internal sealed record AuthExchangeResult(
	StoredDiscordAccessToken Token,
	DiscordUser User,
	AuthorizationSnapshot Authorization,
	IReadOnlyList<DiscordGuild> Guilds,
	ActivityLaunchContext? LaunchContext,
	string Type,
	string[]? Libraries);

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
