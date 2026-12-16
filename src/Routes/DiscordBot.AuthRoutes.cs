// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp.Enums;
using DisCatSharp.Exceptions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking;

public sealed partial class DiscordBot
{
	private void MapActivityAuthRoutes(Config config)
	{
		this.WebApplication.MapGet(ApiV1.Auth + "/config", async (HttpContext context, ActivityAuthService auth) =>
			Results.Json(await auth.GetAuthConfigAsync(context.Request))).AllowAnonymous();

		this.WebApplication.MapGet(ApiV1.Auth + "/session", async (HttpContext context, ActivityAuthService auth, ActivitySessionStore sessions, CancellationToken cancellationToken) =>
		{
			context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
			context.Response.Headers.Pragma = "no-cache";
			context.Response.Headers.Expires = "0";

			if (auth.IsLocalDevAllowed(context.Request))
				return Results.Json(await BuildLocalDevSessionAsync(auth, context.RequestAborted));

			var requestedChannelId = context.Request.Query["channel_id"].ToString();
			var sessionCookie = context.Request.Cookies[ActivityAuthService.SessionCookieName];
			var session = sessions.GetSession(sessionCookie);
			if (session is null)
				ExpireSessionCookieIfPresent(context, sessionCookie);

			if (session is not null)
			{
				var instanceId = context.Request.Query["instance_id"].ToString();
				if (!auth.IsDesignModeActive)
				{
					try
					{
						var proxyLaunch = auth.BindProxyLaunch(context.Features.Get<DiscordProxyLaunch>(), session.UserId);
						if (proxyLaunch?.Surface is DiscordProxySurface.AppChannel
							|| instanceId is ActivityAuthService.ApplicationChannelInstanceId
							|| !string.Equals(session.LaunchContext?.InstanceId ?? string.Empty, instanceId, StringComparison.Ordinal)
							|| proxyLaunch?.Surface is DiscordProxySurface.Activity && session.LaunchContext?.LocationKind == nameof(ChannelType.Application))
						{
							var refreshedLaunchContext = await auth.ResolveLaunchContextAsync(requestedChannelId, instanceId, session.UserId, proxyLaunch);
							session = sessions.UpdateLaunchContext(session.SessionId, refreshedLaunchContext) ?? session;
						}
					}
					catch (UnauthorizedAccessException ex)
					{
						sessions.UpdateLaunchContext(session.SessionId, null);
						this.WebApplication.Logger.LogWarning("Failed to rebind activity session {SessionId} for user {UserId} to instance {InstanceId}: {Exception}", session.SessionId.Replace("\r", string.Empty).Replace("\n", string.Empty), session.UserId, instanceId.Replace("\r", string.Empty).Replace("\n", string.Empty), ex.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty));
						return Results.Json(new { message = ex.Message }, statusCode: StatusCodes.Status403Forbidden);
					}
				}

				var refreshedAuthorization = await auth.ReauthorizeAsync(session);
				if (!refreshedAuthorization.IsAuthorized)
				{
					sessions.RemoveSession(session.SessionId);
					ExpireSessionCookieIfPresent(context, sessionCookie);
					return Results.Json(new { message = "Your activity access has been revoked." }, statusCode: StatusCodes.Status403Forbidden);
				}

				var refreshedRoles = await auth.RefreshLibraryRolesAsync(session, cancellationToken);
				var updatedSession = sessions.UpdateLibraryRoles(session.SessionId, refreshedRoles.Type, refreshedRoles.Libraries) ?? session;
				var libraryNames = await auth.ResolveLibraryNamesAsync(refreshedRoles.Libraries, cancellationToken);
				var response = updatedSession.ToResponse(refreshedAuthorization, refreshedRoles.Type, libraryNames);
				return Results.Json(await auth.CompleteSessionResponseAsync(updatedSession, response, context.RequestAborted));
			}

			return session is null
				? Results.Json(new { message = "No active session." }, statusCode: StatusCodes.Status401Unauthorized)
				: Results.Json(session.ToResponse());
		}).AllowAnonymous();

		MapActivityTokenRoute(this.WebApplication);

		this.WebApplication.MapPost(ApiV1.Auth + "/exchange", async (HttpContext context, AuthExchangeRequest payload, ActivityAuthService auth, ActivitySessionStore sessions) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			if (auth.IsLocalDevAllowed(context.Request))
				return Results.Json(new AuthExchangeResponse(await BuildLocalDevSessionAsync(auth, context.RequestAborted)));

			if (payload is null || string.IsNullOrWhiteSpace(payload.Code))
				return Results.BadRequest(new { message = "OAuth code is required." });
			if (string.IsNullOrWhiteSpace(config.DiscordConfig.DiscordClientSecret))
				return Results.Problem("activity.discord_client_secret is not configured.", statusCode: StatusCodes.Status500InternalServerError);

			try
			{
				var exchange = await auth.ExchangeCodeAsync(payload.Code, payload.InstanceId, payload.ChannelId, context.Features.Get<DiscordProxyLaunch>());
				var ttl = TimeSpan.FromMinutes(Math.Max(5, config.DiscordConfig.SessionTtlMinutes));
				var session = sessions.CreateSession(exchange.User, exchange.Authorization, exchange.Guilds.Select(g => g.Id), exchange.Token, ttl, exchange.LaunchContext, exchange.Type, exchange.Libraries);
				var libraryNames = await auth.ResolveLibraryNamesAsync(session.Libraries, context.RequestAborted);
				var sessionResponse = await auth.CompleteSessionResponseAsync(session,
					session.ToResponse(session.Authorization, session.Type, libraryNames), context.RequestAborted);
				context.Response.Cookies.Append(
					ActivityAuthService.SessionCookieName,
					session.SessionId,
					CreateSessionCookieOptions(ttl, ShouldPartitionCookies(context.Request)));
				return Results.Json(new AuthExchangeResponse(sessionResponse, session.ExchangeId));
			}
			catch (UnauthorizedAccessException ex)
			{
				return Results.Json(new { message = ex.Message }, statusCode: StatusCodes.Status403Forbidden);
			}
			catch (BadRequestException ex)
			{
				this.WebApplication.Logger.LogWarning("Failed to exchange Discord OAuth code for instance {InstanceId}: {response}. Exception: {Exception}", payload.InstanceId?.Replace("\r", string.Empty).Replace("\n", string.Empty), ex.JsonMessage?.Replace("\r", string.Empty).Replace("\n", string.Empty), ex.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty));
				return Results.Json(new { message = "Discord authentication failed." }, statusCode: StatusCodes.Status400BadRequest);
			}
			catch (Exception ex)
			{
				this.WebApplication.Logger.LogError(ex, "Failed to exchange Discord activity auth code.");
				return Results.Json(new { message = "Discord authentication failed." }, statusCode: StatusCodes.Status401Unauthorized);
			}
		}).AllowAnonymous();
	}

	internal static void MapActivityTokenRoute(WebApplication app)
	{
		app.MapPost(ApiV1.Auth + "/token", async (HttpContext context, ActivityAuthService auth, ActivitySessionStore sessions) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			if (auth.IsLocalDevAllowed(context.Request))
				return Results.BadRequest(new { message = "Discord access tokens are unavailable in local development mode." });

			var sessionCookie = context.Request.Cookies[ActivityAuthService.SessionCookieName];
			var session = sessions.GetSession(sessionCookie);
			if (session is null)
			{
				ExpireSessionCookieIfPresent(context, sessionCookie);
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
			}

			// Bind the exchange response to the cookie that arrived, not to whichever session a different frame last set.
			if (context.Request.Headers.TryGetValue("X-Activity-Exchange", out var exchange)
				&& (!Guid.TryParseExact(exchange.ToString(), "D", out var exchangeId) || exchangeId != session.ExchangeId))
				return Results.Json(new { message = "The new Activity session cookie did not match. Reopen the Activity and try again." },
					statusCode: StatusCodes.Status401Unauthorized);

			var forceRefresh = string.Equals(
				context.Request.Query["forceRefresh"],
				bool.TrueString,
				StringComparison.OrdinalIgnoreCase);

			try
			{
				var token = await auth.GetValidAccessTokenAsync(sessions, session, forceRefresh);
				return Results.Json(new AccessTokenResponse(token.AccessToken, token.ExpiresAt));
			}
			catch (Exception ex)
			{
				app.Logger.LogWarning(ex, "Failed to obtain Discord access token for activity user {UserId}.", session.UserId);
				sessions.RemoveSession(session.SessionId);
				ExpireSessionCookieIfPresent(context, sessionCookie);
				return Results.Json(new { message = "Discord authentication expired. Please authenticate again." }, statusCode: StatusCodes.Status401Unauthorized);
			}
		});
	}

	private void MapActivityLogoutRoute()
	{
		this.WebApplication.MapPost(ApiV1.Auth + "/logout", (HttpContext context, ActivitySessionStore sessions) =>
		{
			sessions.RemoveSession(context.Request.Cookies[ActivityAuthService.SessionCookieName]);
			context.Response.Cookies.Delete(
				ActivityAuthService.SessionCookieName,
				CreateSessionCookieOptions(TimeSpan.Zero, ShouldPartitionCookies(context.Request)));
			return Results.Ok();
		}).AllowAnonymous();
	}


	private static async Task<bool> CanManageTrackersAsync(HttpContext context, ActivityAuthService auth)
		=> auth.IsLocalDevAllowed(context.Request) || (context.Items[typeof(ActivitySession)] is ActivitySession session && await auth.CanManageTrackersAsync(session, context.RequestAborted));

	private static async Task<bool> CanReadTrackerAdminAsync(HttpContext context, ActivityAuthService auth)
		=> auth.IsLocalDevAllowed(context.Request) || (context.Items[typeof(ActivitySession)] is ActivitySession session && await auth.CanReadTrackerAdminAsync(session, context.RequestAborted));

	private static Task<bool> CanViewDisabledTrackersAsync(HttpContext context, ActivityAuthService auth)
		=> auth.IsLocalDevAllowed(context.Request)
			|| auth.IsDesignModeAdmin
			|| context.Items[typeof(ActivitySession)] is ActivitySession { Type: "Admin" or "Employee" }
			? CanManageTrackersAsync(context, auth)
			: Task.FromResult(false);

	internal static async Task<bool> CanReadActivityDocsAsync(HttpContext context, ActivityAuthService auth)
	{
		if (context.Items[typeof(ActivitySession)] is ActivitySession session
			&& await auth.HidesDocsForLaunchAsync(session, context.RequestAborted))
			return false;
		return await CanViewUnpublishedActivityFeaturesAsync(context, auth);
	}

	internal static Task<bool> CanViewUnpublishedActivityFeaturesAsync(HttpContext context, ActivityAuthService auth)
	{
		if (auth.IsLocalDevAllowed(context.Request) || auth.IsDesignModeAdmin)
			return Task.FromResult(true);
		if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
			return Task.FromResult(false);

		if (context.Items[typeof(UnpublishedTrackerAccess)] is not Task<bool> access)
		{
			access = auth.CanViewUnpublishedTrackersAsync(session, context.RequestAborted);
			context.Items[typeof(UnpublishedTrackerAccess)] = access;
		}
		return access;
	}

	private sealed class UnpublishedTrackerAccess;

	private static bool ShouldPartitionCookies(HttpRequest request)
		=> HostAllowlist.IsDiscordWorkerRequest(request)
			|| HostAllowlist.IsLocalHost(request.Host.Host);

	private static CookieOptions CreateSessionCookieOptions(TimeSpan ttl, bool partitioned = false)
	{
		var options = new CookieOptions
		{
			HttpOnly = true,
			Secure = true,
			SameSite = SameSiteMode.None,
			Path = "/",
			Expires = ttl <= TimeSpan.Zero ? DateTimeOffset.UtcNow.AddDays(-1) : DateTimeOffset.UtcNow.Add(ttl)
		};

		if (partitioned)
			options.Extensions.Add("Partitioned");

		return options;
	}

	private static async Task<SessionResponse> BuildLocalDevSessionAsync(ActivityAuthService auth, CancellationToken token)
		=> new(
			new ViewerIdentity("856780995629154305", "Lulalaby", "Lala", null, "Admin", await auth.ResolveLibraryNamesAsync(await auth.GetDesignLibraryIdsAsync(token), token)),
			new AuthorizationSnapshot(true, false, true, false, false),
			true,
			null,
			null,
			CanViewAdmin: true,
			CanManageTrackers: true);

	private static void ExpireSessionCookieIfPresent(HttpContext context, string? sessionCookie, bool? partitioned = null)
	{
		if (string.IsNullOrWhiteSpace(sessionCookie))
			return;

		if (partitioned.HasValue)
		{
			context.Response.Cookies.Delete(
				ActivityAuthService.SessionCookieName,
				CreateSessionCookieOptions(TimeSpan.Zero, partitioned.Value));
			return;
		}

		ExpireCookieVariants(context, ActivityAuthService.SessionCookieName);
	}

	private static void EnsureBootMarker(HttpContext context, ActivityBootState bootState, bool partitioned)
	{
		var cookiePrefix = $"{ActivityBootState.CookieName}=";
		var markers = context.Request.Headers.Cookie
			.SelectMany(header => (header ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			.Where(cookie => cookie.StartsWith(cookiePrefix, StringComparison.Ordinal))
			.Select(cookie => cookie[cookiePrefix.Length..])
			.ToArray();
		var hasCurrentMarker = markers.Any(marker => string.Equals(marker, bootState.BootId, StringComparison.Ordinal));
		var hasStaleMarker = markers.Any(marker => !string.Equals(marker, bootState.BootId, StringComparison.Ordinal));
		var hasDuplicateMarkers = markers.Length > 1;

		if (!hasCurrentMarker || hasStaleMarker)
		{
			ExpireSessionCookieIfPresent(
				context,
				context.Request.Cookies[ActivityAuthService.SessionCookieName],
				partitioned: null);
		}

		if (hasDuplicateMarkers || !hasCurrentMarker)
		{
			ExpireCookieVariants(context, ActivityBootState.CookieName);
			context.Response.Cookies.Append(
				ActivityBootState.CookieName,
				bootState.BootId,
				CreateSessionCookieOptions(TimeSpan.FromDays(30), partitioned));
		}
	}

	private static void ExpireCookieVariants(HttpContext context, string cookieName)
	{
		var expired = $"{cookieName}=; Expires={DateTimeOffset.UnixEpoch.ToString("R", CultureInfo.InvariantCulture)}; Max-Age=0; Path=/; Secure; HttpOnly; SameSite=None";
		context.Response.Headers.Append("Set-Cookie", expired);
		context.Response.Headers.Append("Set-Cookie", $"{expired}; Partitioned");
	}
}
