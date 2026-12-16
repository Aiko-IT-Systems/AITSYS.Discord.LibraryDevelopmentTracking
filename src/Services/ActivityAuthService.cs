// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Data.Common;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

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
		if (this.TryGetAuthConfig(request) is { } config)
			return config;

		var application = await this.GetApplicationInfoAsync();
		return this.BuildDiscordAuthConfig(application.Id);
	}

	// HTML startup can reuse known public config, but must not wait on Discord REST.
	internal AuthConfigResponse? TryGetAuthConfig(HttpRequest request)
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

		lock (this._gate)
			return this._cachedApplicationInfo is { } cached && cached.ExpiresAt > DateTimeOffset.UtcNow
				? this.BuildDiscordAuthConfig(cached.Application.Id)
				: null;
	}

	private AuthConfigResponse BuildDiscordAuthConfig(ulong applicationId)
		=> new(applicationId.ToString(), true, this._config.DiscordConfig.AllowLocalDev, false, false, false);

	public async Task<string> GetDiscordActivityHostAsync()
	{
		var application = await this.GetApplicationInfoAsync();
		return HostAllowlist.GetDiscordActivityHost(application.Id);
	}

	public async Task<AuthExchangeResult> ExchangeCodeAsync(string code, string? instanceId, string? requestedChannelId, DiscordProxyLaunch? proxyLaunch)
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
			: await this.ResolveLaunchContextAsync(requestedChannelId, instanceId, user.Id, BindProxyLaunch(proxyLaunch, application.Id, user.Id));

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

	internal DiscordProxyLaunch? BindProxyLaunch(DiscordProxyLaunch? launch, ulong userId)
		=> BindProxyLaunch(launch, this.GetKnownProxyApplicationId(), userId);

	internal static DiscordProxyLaunch? BindProxyLaunch(DiscordProxyLaunch? launch, ulong? applicationId, ulong userId)
	{
		if (launch?.Surface is null)
			return null;
		if (launch.ApplicationId != applicationId || launch.UserId != userId)
			throw new UnauthorizedAccessException("The signed Discord launch does not match this session.");
		return launch;
	}

	internal static (ulong ChannelId, ulong? GuildId)? ResolveApplicationChannelTarget(DiscordProxyLaunch? launch, string? channelId, string? instanceId)
	{
		if (launch is { Surface: DiscordProxySurface.AppChannel })
		{
			if (launch.ChannelId is not { } signedChannel || launch.GuildId is not { } signedGuild)
				throw new UnauthorizedAccessException("The signed App Channel launch has no channel or server.");
			if (!string.IsNullOrEmpty(channelId) && !string.Equals(channelId, DiscordSnowflake.Format(signedChannel), StringComparison.Ordinal))
				throw new UnauthorizedAccessException("The requested App Channel does not match the signed Discord launch.");
			return (signedChannel, signedGuild);
		}

		if (launch?.Surface is not null || instanceId is not ApplicationChannelInstanceId || channelId is null)
			return null;
		if (!DiscordSnowflake.TryParse(channelId, out var legacyChannelId))
			throw new UnauthorizedAccessException("The Discord application channel could not be verified.");
		return (legacyChannelId, null);
	}

	public async Task<ActivityLaunchContext?> ResolveLaunchContextAsync(string? channelId, string? instanceId, ulong userId, DiscordProxyLaunch? launch)
	{
		if (ResolveApplicationChannelTarget(launch, channelId, instanceId) is { } target)
		{
			try
			{
				var channel = await this._discordClient.GetChannelAsync(target.ChannelId, fetch: true);
				if (channel.Type is not ChannelType.Application)
					throw new UnauthorizedAccessException("The Discord activity instance is not in an application channel.");

				if (channel.GuildId is not { } guildId
					|| target.GuildId is { } signedGuild && guildId != signedGuild
					|| !this._discordClient.Guilds.TryGetValue(guildId, out var guild))
					throw new UnauthorizedAccessException("The Discord application channel's guild could not be verified.");

				var member = await guild.TryGetMemberAsync(userId, fetch: true);
				return member is null || (channel.PermissionsFor(member) & Permissions.AccessChannels) != Permissions.AccessChannels
					? throw new UnauthorizedAccessException("You do not have access to this Discord application channel.")
					: new ActivityLaunchContext(
					string.IsNullOrWhiteSpace(instanceId) ? ApplicationChannelInstanceId : instanceId,
					null,
					channel.Id.ToString(),
					channel.Type.ToString(),
					guildId,
					channel.Id);
			}
			catch (Exception ex)
			{
				this._logger.LogWarning("Failed to resolve channel {ChannelId} for user {UserId}. Exception: {Exception}", target.ChannelId, userId, ex.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty));
				throw new UnauthorizedAccessException("The Discord activity instance could not be validated.");
			}
		}

		if (string.IsNullOrWhiteSpace(instanceId))
			return null;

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

	private static AuthorizationSnapshot Authorize(DiscordConfig config, ulong userId, IEnumerable<ulong> guildIds, bool viaTeam)
	{
		var viaWhitelistDisabled = !config.EnableWhitelist && !config.UserAllowlistOnly;
		var viaUserAllowlist = config.AllowedUserIds.Contains(userId);
		var viaGuildAllowlist = guildIds.Any(config.AllowedGuildIds.Contains);
		var isAuthorized = config.UserAllowlistOnly
			? viaUserAllowlist
			: viaWhitelistDisabled || viaTeam || viaUserAllowlist || viaGuildAllowlist;

		return new AuthorizationSnapshot(isAuthorized, viaTeam, viaUserAllowlist, viaGuildAllowlist, viaWhitelistDisabled);
	}

	public AuthorizationSnapshot Authorize(DiscordApplication application, ulong userId, IEnumerable<ulong> guildIds)
		=> Authorize(this._config.DiscordConfig, userId, guildIds, application.Members?.Any(member => member.Id == userId) is true);

	public Task<AuthorizationSnapshot> ReauthorizeAsync(ActivitySession session)
	{
		if (this.IsDesignModeAdmin)
			return Task.FromResult(new AuthorizationSnapshot(true, false, false, false, false));

		return ReauthorizeAsync(this._config.DiscordConfig, session.UserId, session.GuildIds, async () =>
		{
			var application = await this.GetApplicationInfoAsync(forceRefresh: true);
			return application.Members?.Any(member => member.Id == session.UserId) is true;
		});
	}

	internal static async Task<AuthorizationSnapshot> ReauthorizeAsync(DiscordConfig config, ulong userId, IEnumerable<ulong> guildIds, Func<Task<bool>> checkTeamMembership)
	{
		// Current local rules are sufficient for these decisions. Do not retain a stale team grant.
		var access = Authorize(config, userId, guildIds, viaTeam: false);
		if (access.IsAuthorized || config.UserAllowlistOnly)
			return access;

		var viaTeam = await checkTeamMembership();
		return access with { IsAuthorized = viaTeam, ViaTeam = viaTeam };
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
			if (!settings.TryGetValue(DiscordSnowflake.Format(guildId), out var row)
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
		if (this.HasFullAdminOverride(session))
			return true;

		if (session.Type is "Employee")
			return await this.CanManageTrackersAsync(session, cancellationToken);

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
		if (this.HasFullAdminOverride(session) || await this.IsVerifiedStaffAsync(session, token))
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

	private bool HasFullAdminOverride(ActivitySession session)
		=> this.IsDesignModeAdmin || session.UserId is 856780995629154305;

	private async Task<bool> IsVerifiedStaffAsync(ActivitySession session, CancellationToken token)
	{
		if (session.Type is not "Employee")
			return false;
		try
		{
			return (await this._discordClient.GetUserAsync(session.UserId, cancellationToken: token)).IsStaff;
		}
		catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException)
		{
			this._logger.LogWarning(ex, "Unable to verify Discord staff status for Activity user {UserId}.", session.UserId);
			return false;
		}
	}

	internal async Task<bool> CanReadTrackerAdminAsync(ActivitySession session, CancellationToken token)
		=> this.HasFullAdminOverride(session) || await this.IsVerifiedStaffAsync(session, token)
			|| await this.HasAdminViewerRoleAsync(session, token);

	public async Task<bool> CanManageTrackersAsync(ActivitySession session, CancellationToken token)
		=> this.HasFullAdminOverride(session) || (await this.IsVerifiedStaffAsync(session, token)
			&& await this.HasManagedServerMembershipAsync(session.UserId, token));

	internal async Task<bool> HidesDocsForLaunchAsync(ActivitySession session, CancellationToken token)
	{
		var candidate = this.IsDesignModeAdmin && session.Type is "Admin" ? this._config.DiscordConfig.DiscordGuild : session.LaunchContext?.GuildId;
		if (candidate is not { } guildId || !BotRegistryRoutes.GetRegistryGuilds(this._config.DiscordConfig).Contains(guildId))
			return false;

		await using var scope = trackerScopeFactory.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
		return await GuildRoleSettings.FindAsync(db, guildId, token) is { HideDocsTab: true };
	}

	internal ulong? GetDocsSettingsGuild(ActivitySession session, DiscordProxyLaunch? launch)
	{
		if (this.IsDesignModeAdmin && session.Type is "Admin")
			return this._config.DiscordConfig.DiscordGuild;

		return session.LaunchContext?.GuildId is { } guildId
			&& launch?.UserId == session.UserId
			&& this.GetStartupGuild(launch) == guildId
			&& launch.ChannelId == session.LaunchContext.ChannelId
			&& BotRegistryRoutes.GetRegistryGuilds(this._config.DiscordConfig).Contains(guildId)
			? guildId
			: null;
	}

	internal async Task<bool> CanReadDocsCollectionAsync(ActivitySession session, GuildRoleSettings settings, CancellationToken token)
	{
		if (settings.HideDocsTab)
			return false;
		if (this.IsDesignModeAdmin && session.Type is "Admin")
			return true;
		if (!DiscordSnowflake.TryParseCanonical(settings.GuildId, out var guildId)
			|| !DiscordSnowflake.TryParseCanonical(settings.UserRoleId, out var roleId)
			|| roleId == guildId
			|| !this._discordClient.Guilds.TryGetValue(guildId, out var guild) || guild.IsUnavailable)
			return false;

		try
		{
			return await guild.TryGetMemberAsync(session.UserId, fetch: true, cancellationToken: token) is { IsBot: false } member
				&& member.RoleIds.Contains(roleId);
		}
		catch (Exception error) when (error is DisCatSharpException or HttpRequestException)
		{
			return false;
		}
	}

	internal ulong? GetStartupGuild(DiscordProxyLaunch? launch)
		=> launch?.GuildForApplication(this.GetKnownProxyApplicationId());

	private ulong? GetKnownProxyApplicationId()
	{
		lock (this._gate)
			return this._cachedApplicationInfo?.Application.Id ?? this._discordClient.CurrentApplication?.Id;
	}

	// A signed guild can choose the initial layout, not grant access to data or actions.
	internal async Task<string> GetGuildStartupPageAsync(ulong guildId, CancellationToken token)
	{
		if (!BotRegistryRoutes.GetRegistryGuilds(this._config.DiscordConfig).Contains(guildId))
			return GuildRoleSettings.TrackerStartingPage;

		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
		timeout.CancelAfter(TimeSpan.FromMilliseconds(150));
		try
		{
			await using var scope = trackerScopeFactory.CreateAsyncScope();
			var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
			var settings = await GuildRoleSettings.FindAsync(db, guildId, timeout.Token);
			return GuildRoleSettings.ResolveStartingPage(settings?.StartingPage, settings?.HideTrackerTab is true, settings?.HideDocsTab is true);
		}
		catch (Exception ex) when (ex is DbException or TimeoutException || ex is OperationCanceledException && !token.IsCancellationRequested)
		{
			// A layout lookup failure must not block opening or authenticating the Activity.
			return "pending";
		}
	}

	internal async Task<SessionResponse> CompleteSessionResponseAsync(ActivitySession session, SessionResponse response, CancellationToken token)
	{
		if (session.LaunchContext?.GuildId is { } guildId && BotRegistryRoutes.GetRegistryGuilds(this._config.DiscordConfig).Contains(guildId))
		{
			await using var scope = trackerScopeFactory.CreateAsyncScope();
			var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
			var settings = await GuildRoleSettings.FindAsync(db, guildId, token);
			if (settings is not null)
				response = response with
				{
					StartingPage = GuildRoleSettings.ResolveStartingPage(settings.StartingPage, settings.HideTrackerTab, settings.HideDocsTab),
					HideTrackerTab = settings.HideTrackerTab
				};
		}

		if (this.HasFullAdminOverride(session))
			return response with { CanViewAdmin = true, CanManageTrackers = true };
		if (await this.IsVerifiedStaffAsync(session, token))
			return response with { CanViewAdmin = true, CanManageTrackers = await this.HasManagedServerMembershipAsync(session.UserId, token) };
		return response with { CanViewAdmin = await this.HasAdminViewerRoleAsync(session, token), CanManageTrackers = false };
	}

	private Task<bool> HasManagedServerMembershipAsync(ulong userId, CancellationToken token)
		=> HasManagedServerMembershipAsync(this._config.DiscordConfig, async (guildId, cancellationToken) =>
		{
			if (!this._discordClient.Guilds.TryGetValue(guildId, out var guild) || guild.IsUnavailable)
				return false;
			try
			{
				return await guild.TryGetMemberAsync(userId, fetch: true, cancellationToken: cancellationToken) is { IsBot: false };
			}
			catch (Exception ex) when (ex is DisCatSharpException or HttpRequestException)
			{
				this._logger.LogWarning(ex, "Unable to verify Activity membership for user {UserId} in server {GuildId}.", userId, guildId);
				return false;
			}
		}, token);

	internal static async Task<bool> HasManagedServerMembershipAsync(DiscordConfig config,
		Func<ulong, CancellationToken, Task<bool>> verifyMembership, CancellationToken token)
	{
		foreach (var guildId in BotRegistryRoutes.GetRegistryGuilds(config))
		{
			token.ThrowIfCancellationRequested();
			if (await verifyMembership(guildId, token))
				return true;
		}
		return false;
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
