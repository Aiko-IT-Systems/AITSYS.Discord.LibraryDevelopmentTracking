// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.RateLimiting;

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using StackExchange.Redis;

using IPNetwork = System.Net.IPNetwork;

namespace AITSYS.Discord.LibraryDevelopmentTracking;

public sealed partial class DiscordBot
{
	// Official Cloudflare proxy networks: https://www.cloudflare.com/ips-v4 and https://www.cloudflare.com/ips-v6.
	private static readonly IPNetwork[] s_cloudflareProxyNetworks =
	[
		IPNetwork.Parse("173.245.48.0/20"), IPNetwork.Parse("103.21.244.0/22"), IPNetwork.Parse("103.22.200.0/22"),
		IPNetwork.Parse("103.31.4.0/22"), IPNetwork.Parse("141.101.64.0/18"), IPNetwork.Parse("108.162.192.0/18"),
		IPNetwork.Parse("190.93.240.0/20"), IPNetwork.Parse("188.114.96.0/20"), IPNetwork.Parse("197.234.240.0/22"),
		IPNetwork.Parse("198.41.128.0/17"), IPNetwork.Parse("162.158.0.0/15"), IPNetwork.Parse("104.16.0.0/13"),
		IPNetwork.Parse("104.24.0.0/14"), IPNetwork.Parse("172.64.0.0/13"), IPNetwork.Parse("131.0.72.0/22"),
		IPNetwork.Parse("2400:cb00::/32"), IPNetwork.Parse("2606:4700::/32"), IPNetwork.Parse("2803:f800::/32"),
		IPNetwork.Parse("2405:b500::/32"), IPNetwork.Parse("2405:8100::/32"), IPNetwork.Parse("2a06:98c0::/29"),
		IPNetwork.Parse("2c0f:f248::/32")
	];

	private async Task RunServerAsync(Config config)
	{
		var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
		var assetVersion = GetAssetVersion(webRoot);

		var builder = WebApplication.CreateBuilder(new WebApplicationOptions
		{
			ContentRootPath = AppContext.BaseDirectory,
			WebRootPath = webRoot
		});
		builder.WebHost.UseUrls($"http://0.0.0.0:{config.DiscordConfig.Port}");
		builder.Services.AddSingleton(config);
		builder.Services.AddMemoryCache();
		var publicApiGlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
			PublicSiteRoutes.IsRateLimitedApiPath(context.Request.Path)
				? RateLimitPartition.GetSlidingWindowLimiter("public-api-global", _ => new SlidingWindowRateLimiterOptions
				{
					PermitLimit = 6000,
					Window = TimeSpan.FromMinutes(1),
					SegmentsPerWindow = 6,
					QueueLimit = 0,
					AutoReplenishment = true
				})
				: RateLimitPartition.GetNoLimiter("not-public-api"));
		var publicApiClientLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
			PublicSiteRoutes.IsRateLimitedApiPath(context.Request.Path)
				? RateLimitPartition.GetSlidingWindowLimiter(
					partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
					factory: _ => new SlidingWindowRateLimiterOptions
					{
						PermitLimit = 120,
						Window = TimeSpan.FromMinutes(1),
						SegmentsPerWindow = 6,
						QueueLimit = 0,
						AutoReplenishment = true
					})
				: RateLimitPartition.GetNoLimiter("not-public-api"));
		var publicApiLimiter = PartitionedRateLimiter.CreateChained(publicApiGlobalLimiter, publicApiClientLimiter);
		builder.Services.AddRateLimiter(options =>
		{
			options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
			options.GlobalLimiter = publicApiLimiter;
			options.OnRejected = (context, _) =>
			{
				AddPublicApiRateLimitHeaders(context.HttpContext, publicApiClientLimiter);
				if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
					context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
				return ValueTask.CompletedTask;
			};
		});
		if (string.IsNullOrWhiteSpace(config.TrackerConfig?.DatabaseConnectionString))
			throw new InvalidOperationException("TRACKER_DATABASE_CONNECTION_STRING must be configured.");
		builder.Services.AddDbContext<TrackerDbContext>(options => options.UseNpgsql(config.TrackerConfig.DatabaseConnectionString));
		builder.Services.AddSingleton<FeatureMediaStore>();
		PublicSiteRoutes.AddServices(builder.Services);
		if (string.IsNullOrWhiteSpace(config.TrackerConfig.RedisConnectionString))
			throw new InvalidOperationException("tracker_config.redis_connection_string or TRACKER_REDIS_CONNECTION_STRING must be configured.");
		// The cache owns the connection; System health can reuse it without opening another connection.
		IConnectionMultiplexer? redisConnection = null;
		builder.Services.AddStackExchangeRedisCache(options =>
		{
			options.Configuration = config.TrackerConfig.RedisConnectionString;
			options.ConnectionMultiplexerFactory = async () =>
			{
				var settings = ConfigurationOptions.Parse(options.Configuration);
				settings.AbortOnConnectFail = false;
				var connection = await ConnectionMultiplexer.ConnectAsync(settings);
				Volatile.Write(ref redisConnection, connection);
				return connection;
			};
		});
		builder.Services.AddSingleton(serviceProvider =>
		{
			var githubClient = new Octokit.GitHubClient(new Octokit.ProductHeaderValue("AITSYS-LibraryDevelopmentTracking"));
			if (!string.IsNullOrWhiteSpace(config.TrackerConfig.GitHubToken))
				githubClient.Credentials = new Octokit.Credentials(config.TrackerConfig.GitHubToken);
			return githubClient;
		});
		builder.Services.AddSingleton<GitHubPullRequestClient>();
		builder.Services.AddSingleton<TrackerReadCache>();
		builder.Services.AddSingleton(services => new TrackerEditPresence(config.TrackerConfig.RedisConnectionString,
			services.GetRequiredService<ILogger<TrackerEditPresence>>()));
		builder.Services.AddSingleton<TrackerUpdates>();
		builder.Services.AddHostedService(services => services.GetRequiredService<TrackerUpdates>());
		builder.Services.AddScoped<TrackerService>();
		builder.Services.AddScoped<BotRegistryService>();
		builder.Services.AddSingleton<GuildAppIntegrations>();
		builder.Services.AddSingleton<GuildEmbeddedApps>();
		if (!this._designPreview)
			builder.Services.AddHostedService<GitHubPullRequestPollingService>();
		builder.Services.AddSingleton(new ActivityBootState(Guid.NewGuid().ToString("N")));
		builder.Services.AddSingleton(this.DiscordClient);
		builder.Services.AddSingleton<ActivitySessionStore>();
		builder.Services.AddSingleton<ActivityAuthService>();
		builder.Services.AddSingleton<ActivityShareService>();
		builder.Services.AddSingleton(services => new ActivitySystemHealth(services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<ILogger<ActivitySystemHealth>>(), this.DiscordClient, this._designPreview,
			() => Volatile.Read(ref redisConnection)));
		builder.Services.AddHealthChecks();
		builder.Services.ConfigureHttpJsonOptions(o =>
		{
			o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
			o.SerializerOptions.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
			o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
		});
		builder.Services.Configure<ForwardedHeadersOptions>(o =>
		{
			o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
			o.ForwardedForHeaderName = "CF-Connecting-IP";
			o.ForwardLimit = 1;
			o.KnownIPNetworks.Clear();
			o.KnownProxies.Clear();
			foreach (var network in s_cloudflareProxyNetworks)
				o.KnownIPNetworks.Add(network);

			var additionalProxyNetworks = Environment.GetEnvironmentVariable("TRACKER_TRUSTED_PROXY_NETWORKS");
			if (!string.IsNullOrWhiteSpace(additionalProxyNetworks))
			{
				foreach (var network in additionalProxyNetworks.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
					o.KnownIPNetworks.Add(IPNetwork.Parse(network));
			}
		});

		this.WebApplication = builder.Build();
		_ = this.WebApplication.Services.GetRequiredService<ActivitySystemHealth>();
		await this.WebApplication.Services.GetRequiredService<Microsoft.Extensions.Caching.Distributed.IDistributedCache>()
			.GetStringAsync("tracker:startup-check");
		await using (var scope = this.WebApplication.Services.CreateAsyncScope())
		{
			var trackerDb = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
			await trackerDb.Database.MigrateAsync();
			await GuildRoleSettings.SeedLegacyAsync(trackerDb, config.DiscordConfig);
		}
		TrackerScopeFactory = this.WebApplication.Services.GetRequiredService<IServiceScopeFactory>();
		_ = this.WebApplication.Services.GetRequiredService<DiscordClient>();
		var authService = this.WebApplication.Services.GetRequiredService<ActivityAuthService>();
		var bootState = this.WebApplication.Services.GetRequiredService<ActivityBootState>();
		this.WebApplication.Logger.LogInformation("Initialized activity services.");

		this.WebApplication.UseForwardedHeaders();
		this.WebApplication.UseRouting();
		this.WebApplication.UseRateLimiter();
		this.WebApplication.Use(HandleTrackerWriteConflictsAsync);
		this.WebApplication.Use(async (context, next) =>
		{
			if (PublicSiteRoutes.IsRateLimitedApiPath(context.Request.Path))
				AddPublicApiRateLimitHeaders(context, publicApiClientLimiter);
			await next();
		});
		PublicSiteRoutes.UseStaticFiles(this.WebApplication);
		this.WebApplication.Use(async (context, next) =>
		{
			if (!PublicSiteRoutes.IsPublicPath(context.Request.Path))
				EnsureBootMarker(context, bootState, ShouldPartitionCookies(context.Request));
			await next();
		});
		this.WebApplication.MapHealthChecks("/health");
		this.WebApplication.Use(async (context, next) =>
		{
			if (PublicSiteRoutes.IsPublicRequest(context.Request))
			{
				await next();
				return;
			}

			var anonymousPath = IsAlwaysAnonymousStaticPath(context.Request.Path);
			var shouldValidate = DiscordProxyAuthentication.ShouldValidate(context.Request, config);
			var proxyAuthSuccess = false;
			DiscordProxyLaunch? proxyLaunch = null;

			Console.WriteLine("Checking paths and request");

			if (!anonymousPath && shouldValidate && !DiscordProxyAuthentication.ValidateProxyRequest(context.Request, config, out var failureReason, out proxyAuthSuccess, out proxyLaunch))
			{
				if (context.Request.Method == HttpMethods.Get
					&& (context.Request.Path == "/"
						|| string.Equals(context.Request.Path.Value, "/index.html", StringComparison.OrdinalIgnoreCase)))
				{
					context.Response.Redirect("/features");
					return;
				}

				this.WebApplication.Logger.LogWarning("Rejected Discord proxy request for {Path}: {Reason}", context.Request.Path.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty), failureReason.Replace("\r", string.Empty).Replace("\n", string.Empty));
				context.Response.StatusCode = StatusCodes.Status401Unauthorized;
				if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
				{
					await context.Response.WriteAsJsonAsync(new { message = "Invalid Discord proxy authentication." });
				}
				else
				{
					await WriteErrorPageAsync(context, StatusCodes.Status401Unauthorized, "Access denied", "This maze isn't meant for you");
				}
				return;
			}
			else
			{
				if (!anonymousPath && shouldValidate)
					this.WebApplication.Logger.LogInformation("Validated Discord proxy request for {Path}", context.Request.Path.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty));
				else if (anonymousPath)
					this.WebApplication.Logger.LogInformation("Allowing anonymous static path for {Path}", context.Request.Path.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty));
				else
					this.WebApplication.Logger.LogInformation("Allowing non-anonymous path for {Path} without validation. This should not happen!", context.Request.Path.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty));
			}

			var (isAllowed, hostFailureReason) = await HostAllowlist.IsAllowedAsync(context.Request, config, authService, proxyAuthSuccess);
			Console.WriteLine($"Attempted auth for activity. Result: {isAllowed} ({hostFailureReason})");
			if (!anonymousPath && !isAllowed)
			{
				this.WebApplication.Logger.LogWarning("Rejected host for {Path}: {Reason}", context.Request.Path.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty), hostFailureReason.Replace("\r", string.Empty).Replace("\n", string.Empty));
				context.Response.StatusCode = StatusCodes.Status403Forbidden;
				if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
				{
					await context.Response.WriteAsJsonAsync(new { message = "This maze isn't meant for you" });
				}
				else
				{
					await WriteErrorPageAsync(context, StatusCodes.Status403Forbidden, "Access denied", "This maze isn't meant for you");
				}
				return;
			}

			if (proxyLaunch is not null)
				context.Features.Set(proxyLaunch);
			await next();
		});
		this.WebApplication.Use(async (context, next) =>
		{
			if (context.Request.Method == HttpMethods.Get
				&& (context.Request.Path == "/"
					|| string.Equals(context.Request.Path.Value, "/index.html", StringComparison.OrdinalIgnoreCase)))
			{
				var indexPath = Path.Combine(webRoot, "index.html");
				if (!File.Exists(indexPath))
				{
					context.Response.StatusCode = StatusCodes.Status404NotFound;
					return;
				}

				var html = await File.ReadAllTextAsync(indexPath);
				var authConfig = authService.TryGetAuthConfig(context.Request);
				var startupGuild = authService.GetStartupGuild(context.Features.Get<DiscordProxyLaunch>());
				var startupPage = startupGuild is { } guildId
					? await authService.GetGuildStartupPageAsync(guildId, context.RequestAborted)
					: GuildRoleSettings.TrackerStartingPage;
				var inlineConfig = authConfig is null
					? string.Empty
					: HtmlEncoder.Default.Encode(JsonSerializer.Serialize(authConfig, JsonSerializerOptions.Web));
				html = html.Replace("__ASSET_VERSION__", assetVersion, StringComparison.Ordinal)
					.Replace("__TRACKER_AUTH_CONFIG__", inlineConfig, StringComparison.Ordinal)
					.Replace("__TRACKER_STARTUP_PAGE__", startupPage, StringComparison.Ordinal)
					.Replace("__TRACKER_STARTUP_GUILD__", startupGuild is { } id ? DiscordSnowflake.Format(id) : string.Empty, StringComparison.Ordinal);
				context.Response.ContentType = "text/html; charset=utf-8";
				context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
				context.Response.Headers.Pragma = "no-cache";
				context.Response.Headers.Expires = "0";
				await context.Response.WriteAsync(html);
				return;
			}

			await next();
		});

		this.WebApplication.UseStaticFiles(new StaticFileOptions
		{
			OnPrepareResponse = context =>
			{
				var headers = context.Context.Response.Headers;
				headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
				headers.Pragma = "no-cache";
				headers.Expires = "0";
			}
		});
		this.WebApplication.Use(async (context, next) =>
		{
			if (!context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) || context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
			{
				await next();
				return;
			}

			if (authService.IsLocalDevAllowed(context.Request))
			{
				context.Items[typeof(SessionResponse)] = await BuildLocalDevSessionAsync(authService, context.RequestAborted);
				await next();
				return;
			}

			var sessionStore = context.RequestServices.GetRequiredService<ActivitySessionStore>();
			var sessionCookie = context.Request.Cookies[ActivityAuthService.SessionCookieName];
			var session = sessionStore.GetSession(sessionCookie);
			if (session is null)
			{
				ExpireSessionCookieIfPresent(context, sessionCookie);
				context.Response.StatusCode = StatusCodes.Status401Unauthorized;
				await context.Response.WriteAsJsonAsync(new { message = "Authentication required." });
				return;
			}

			var refreshedAuthorization = await authService.ReauthorizeAsync(session);
			if (!refreshedAuthorization.IsAuthorized)
			{
				sessionStore.RemoveSession(session.SessionId);
				ExpireSessionCookieIfPresent(context, sessionCookie);
				context.Response.StatusCode = StatusCodes.Status403Forbidden;
				await context.Response.WriteAsJsonAsync(new { message = "Your activity access has been revoked." });
				return;
			}

			context.Items[typeof(ActivitySession)] = session;
			context.Items[typeof(SessionResponse)] = session.ToResponse(refreshedAuthorization);
			await next();
		});
		this.MapActivityAuthRoutes(config);
		this.MapActivityTrackerRoutes(config);
		this.MapActivityMediaRoutes();
		this.MapActivityFeatureStateRoutes();
		this.MapActivityImplementationRoutes();
		this.MapActivityShareRoutes();
		this.MapActivityLogoutRoute();

		PublicSiteRoutes.MapEndpoints(this.WebApplication);

		Console.WriteLine($"Serving activity UI at http://localhost:{config.DiscordConfig.Port}\nCtrl+C to stop.");
		await this.WebApplication.StartAsync();
	}

	private static bool IsAlwaysAnonymousStaticPath(PathString path)
		=> path.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase)
			|| path.Equals("/discord.png", StringComparison.OrdinalIgnoreCase)
			|| path.Equals("/style.css")
			|| path.Equals("/health");

	private static void AddPublicApiRateLimitHeaders(HttpContext context, PartitionedRateLimiter<HttpContext> clientLimiter)
	{
		var availablePermits = clientLimiter.GetStatistics(context)?.CurrentAvailablePermits;
		context.Response.Headers["RateLimit-Limit"] = "120;w=60";
		context.Response.Headers["RateLimit-Remaining"] = Math.Max(0, availablePermits ?? 120).ToString(CultureInfo.InvariantCulture);
	}

	private static string GetAssetVersion(string webRoot)
	{
		var appJsPath = Path.Combine(webRoot, "WebApplication.js");
		return File.Exists(appJsPath) ? File.GetLastWriteTimeUtc(appJsPath).Ticks.ToString() : DateTimeOffset.UtcNow.Ticks.ToString();
	}

	private static Task WriteErrorPageAsync(HttpContext context, int statusCode, string title, string message)
	{
		context.Response.StatusCode = statusCode;
		context.Response.ContentType = "text/html; charset=utf-8";
		context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
		context.Response.Headers.Pragma = "no-cache";
		context.Response.Headers.Expires = "0";

		var encodedTitle = System.Text.Encodings.Web.HtmlEncoder.Default.Encode(title);
		var encodedMessage = System.Text.Encodings.Web.HtmlEncoder.Default.Encode(message);
		var html = $$"""
			<!DOCTYPE html>
			<html lang="en">
			<head>
				<meta charset="UTF-8" />
				<meta name="viewport" content="width=device-width, initial-scale=1.0" />
				<title>{{encodedTitle}} · Library Tracking</title>
				<style>
					:root {
						color-scheme: dark;
						font-family: Inter, "Segoe UI", system-ui, sans-serif;
					}
					* { box-sizing: border-box; }
					body {
						margin: 0;
						min-height: 100vh;
						display: flex;
						align-items: center;
						justify-content: center;
						padding: 24px;
						background: #2b2d31;
						color: #f2f3f5;
					}
					.card {
						width: min(500px, 100%);
						padding: 32px;
						background: #313338;
						border: 1px solid #3f4147;
						border-radius: 12px;
						box-shadow: 0 12px 40px rgba(0, 0, 0, 0.28);
					}
					.brand {
						display: flex;
						align-items: center;
						gap: 12px;
						margin-bottom: 28px;
					}
					.brand img {
						width: 40px;
						height: 40px;
						border-radius: 10px;
					}
					.brand-copy {
						display: grid;
						gap: 2px;
					}
					.brand strong { font-size: 15px; }
					.brand span {
						color: #949ba4;
						font-size: 13px;
					}
					.status {
						display: inline-flex;
						align-items: center;
						padding: 5px 9px;
						border-radius: 999px;
						color: #f0b232;
						background: rgba(240, 178, 50, 0.12);
						font-size: 12px;
						font-weight: 700;
						letter-spacing: 0.04em;
						text-transform: uppercase;
					}
					h1 {
						margin: 14px 0 10px;
						font-size: clamp(26px, 7vw, 32px);
						line-height: 1.15;
					}
					p {
						margin: 0;
						color: #b5bac1;
						font-size: 16px;
						line-height: 1.6;
					}
				</style>
			</head>
			<body>
				<div class="card">
					<div class="brand">
						<img src="/discord.png" alt="" />
						<div class="brand-copy">
							<strong>Library Tracking</strong>
							<span>Discord Developer Libraries</span>
						</div>
					</div>
					<div class="status">{{statusCode}}</div>
					<h1>{{encodedTitle}}</h1>
					<p>{{encodedMessage}}</p>
				</div>
			</body>
			</html>
			""";

		return context.Response.WriteAsync(html);
	}
}
