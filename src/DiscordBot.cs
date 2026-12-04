// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.RateLimiting;

using AITSYS.Discord.LibraryDevelopmentTracking.Commands;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Rest;
using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using DisCatSharp;
using DisCatSharp.ApplicationCommands;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;
using DisCatSharp.Interactivity;
using DisCatSharp.Interactivity.Enums;
using DisCatSharp.Interactivity.Extensions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Npgsql;

using IPNetwork = System.Net.IPNetwork;

namespace AITSYS.Discord.LibraryDevelopmentTracking;

public sealed class DiscordBot
{
	private const long FeatureMediaRequestBodyLimit = 501L * 1024 * 1024;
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

	internal static Config Configuration { get; private set; }

	internal static NotionRestClient NotionRestClient { get; private set; }

	internal DiscordClient DiscordClient { get; private set; }

	internal ApplicationCommandsExtension ApplicationCommandsExtension { get; private set; }

	internal InteractivityExtension InteractivityExtension { get; private set; }

	private readonly bool _designPreview;

	internal static CancellationTokenSource Shutdown { get; } = new();
	internal static TimeSpan InteractivityTimeout { get; } = TimeSpan.FromMinutes(5);

	internal static IServiceScopeFactory? TrackerScopeFactory { get; private set; }

	internal WebApplication WebApplication { get; private set; }

	public DiscordBot(Config config, bool useProxy = false, bool designPreview = false)
	{
		ArgumentNullException.ThrowIfNull(config);
		this._designPreview = designPreview;
		Configuration = config;
		var proxy = useProxy ? new WebProxy("127.0.0.1", 8000) : null;
		NotionRestClient = new NotionRestClient(Configuration.NotionConfig, proxy);
		this.DiscordClient = new DiscordClient(new DiscordConfiguration()
		{
			Token = Configuration.DiscordConfig.DiscordToken,
			TokenType = TokenType.Bot,
			Intents = DiscordIntents.AllUnprivileged | DiscordIntents.GuildMembers,
			Api =
			{
				Channel = ApiChannel.Canary
			},
			Diagnostics =
			{
				UpdateChecks = new()
				{
					Disabled = true
				}
			},
			Gateway =
			{
				AutoReconnect = true,
				ReconnectIndefinitely = true
			},
			Logging =
			{
				MinimumLogLevel = LogLevel.Debug
			},
			Telemetry =
			{
				EnableSentry = false
			},
			Proxy = proxy,
			HasActivitiesEnabled = true
		});
		this.ApplicationCommandsExtension = this.DiscordClient.UseApplicationCommands(new()
		{
			EnableDefaultHelp = false,
			EnableDefaultUserAppsHelp = true,
			DebugStartup = true,
			CheckAllGuilds = false,
			EnableLocalization = false
		});
		this.InteractivityExtension = this.DiscordClient.UseInteractivity(new()
		{
			PaginationBehaviour = PaginationBehaviour.WrapAround,
			PaginationDeletion = PaginationDeletion.DeleteMessage,
			PollBehaviour = PollBehaviour.DeleteEmojis,
			AckPaginationButtons = true,
			Timeout = InteractivityTimeout
		});
		this.Setup(config);
	}

	public void Setup(Config config)
	{
		if (!this._designPreview)
		{
			this.DiscordClient.GuildAvailable += (client, args) => ActivityAdminCatalogRoutes.RecordCachedBotsAsync(args.Guild, TrackerScopeFactory,
				config.DiscordConfig, client.Logger, Shutdown.Token);
		}
		this.DiscordClient.Ready += async (client, args) =>
		{
			try
			{
				_ = await client.Guilds[Configuration.DiscordConfig.DiscordGuild].GetAllMembersAsync();
			}
			catch (Exception ex)
			{
				this.DiscordClient.Logger.LogWarning(ex, "Failed to fetch members for guild {GuildId}.", Configuration.DiscordConfig.DiscordGuild);
			}
			foreach (var guild in Configuration.DiscordConfig.DiscordGuilds)
			{
				try
				{
					_ = await client.Guilds[guild].GetAllMembersAsync();
				}
				catch (Exception ex)
				{
					this.DiscordClient.Logger.LogWarning(ex, "Failed to fetch members for guild {GuildId}.", guild);
				}
			}
		};
		this.DiscordClient.GuildMemberAdded += async (client, args) =>
		{
			if (!Configuration.DiscordConfig.GuildAppsMapping.TryGetValue(args.Guild.Id, out var appRoleId))
				return;

			var member = args.Member;
			if (member is null || !member.IsBot)
				return;

			if (!member.RoleIds.Contains(appRoleId))
				await member.GrantRoleAsync(args.Guild.GetRole(appRoleId)!, "Automatically granting app role to bot member.");
		};
		this.ApplicationCommandsExtension.RegisterGlobalCommands<LibraryTrackingCommands>();
		this.ApplicationCommandsExtension.RegisterGuildCommands<LibraryHouseKeepingCommands>(1317206872763404478);
		foreach (var guild in config.DiscordConfig.DiscordGuilds)
			this.ApplicationCommandsExtension.RegisterGuildCommands<LibraryHouseKeepingCommands>(guild);
		this.ApplicationCommandsExtension.RegisterEntryPointCommand("View Library Statuses", [InteractionContextType.BotDm, InteractionContextType.Guild, InteractionContextType.PrivateChannel], [ApplicationCommandIntegrationTypes.GuildInstall, ApplicationCommandIntegrationTypes.UserInstall]);
	}

	public async Task StartAsync()
	{
		if (this._designPreview)
			throw new InvalidOperationException("Design preview mode must use StartDesignPreviewAsync so it cannot connect to Discord.");

		await this.RunServerAsync(Configuration);
#if !DEBUG1
		await this.DiscordClient.ConnectAsync();
#endif
		while (!Shutdown.IsCancellationRequested)
		{
			await Task.Delay(1000);
		}
		await this.WebApplication.StopAsync();
		await this.DiscordClient.DisconnectAsync();
	}

	public async Task StartDesignPreviewAsync()
	{
		if (!this._designPreview)
			throw new InvalidOperationException("StartDesignPreviewAsync is only available in design preview mode.");

		await this.RunServerAsync(Configuration);
		await this.WebApplication.WaitForShutdownAsync();
		await this.WebApplication.StopAsync();
	}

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
		builder.Services.AddSingleton(NotionRestClient);
		builder.Services.AddMemoryCache();
		builder.Services.AddHttpClient();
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
		builder.Services.AddStackExchangeRedisCache(options => options.Configuration = config.TrackerConfig.RedisConnectionString);
		builder.Services.AddSingleton(serviceProvider =>
		{
			var githubClient = new Octokit.GitHubClient(new Octokit.ProductHeaderValue("AITSYS-LibraryDevelopmentTracking"));
			if (!string.IsNullOrWhiteSpace(config.TrackerConfig.GitHubToken))
				githubClient.Credentials = new Octokit.Credentials(config.TrackerConfig.GitHubToken);
			return githubClient;
		});
		builder.Services.AddSingleton<GitHubPullRequestClient>();
		builder.Services.AddSingleton<TrackerReadCache>();
		builder.Services.AddSingleton<TrackerUpdates>();
		builder.Services.AddHostedService(services => services.GetRequiredService<TrackerUpdates>());
		builder.Services.AddScoped<TrackerService>();
		builder.Services.AddScoped<TestBotRegistryService>();
		builder.Services.AddScoped<NotionImportService>();
		if (!this._designPreview)
			builder.Services.AddHostedService<GitHubPullRequestPollingService>();
		builder.Services.AddSingleton(new ActivityBootState(Guid.NewGuid().ToString("N")));
		builder.Services.AddSingleton(this.DiscordClient);
		builder.Services.AddSingleton<ActivitySessionStore>();
		builder.Services.AddSingleton<ActivityAuthService>();
		builder.Services.AddSingleton<ActivityTrackingService>();
		builder.Services.AddSingleton<NotionManagementService>();
		builder.Services.AddSingleton<ActivityShareService>();
		builder.Services.AddSingleton(services => new ActivitySystemHealth(services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<ILogger<ActivitySystemHealth>>(), this.DiscordClient, this._designPreview));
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

			Console.WriteLine("Checking paths and request");

			if (!anonymousPath && shouldValidate && !DiscordProxyAuthentication.ValidateProxyRequest(context.Request, config, out var failureReason, out proxyAuthSuccess))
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
			if (!context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) || IsAnonymousApiPath(context.Request))
			{
				await next();
				return;
			}

			if (authService.IsLocalDevAllowed(context.Request))
			{
				context.Items[typeof(SessionResponse)] = BuildLocalDevSession();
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
				html = html.Replace("__ASSET_VERSION__", assetVersion, StringComparison.Ordinal);
				context.Response.ContentType = "text/html; charset=utf-8";
				context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
				context.Response.Headers.Pragma = "no-cache";
				context.Response.Headers.Expires = "0";
				await context.Response.WriteAsync(html);
				return;
			}

			await next();
		});

		this.WebApplication.MapGet("/api/auth/config", async (HttpContext context, ActivityAuthService auth) =>
			Results.Json(await auth.GetAuthConfigAsync(context.Request)));

		this.WebApplication.MapGet("/api/auth/session", async (HttpContext context, ActivityAuthService auth, ActivitySessionStore sessions, CancellationToken cancellationToken) =>
		{
			context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, max-age=0";
			context.Response.Headers.Pragma = "no-cache";
			context.Response.Headers.Expires = "0";

			if (auth.IsLocalDevAllowed(context.Request))
				return Results.Json(BuildLocalDevSession());

			var requestedChannelId = context.Request.Query["channel_id"].ToString();
			var sessionCookie = context.Request.Cookies[ActivityAuthService.SessionCookieName];
			var session = sessions.GetSession(sessionCookie);
			if (session is null)
				ExpireSessionCookieIfPresent(context, sessionCookie);

			if (session is not null)
			{
				var instanceId = context.Request.Query["instance_id"].ToString();
				if (!auth.IsDesignModeActive
					&& (instanceId is ActivityAuthService.ApplicationChannelInstanceId
						|| !string.Equals(session.LaunchContext?.InstanceId ?? string.Empty, instanceId, StringComparison.Ordinal)))
				{
					try
					{
						var refreshedLaunchContext = await auth.ResolveLaunchContextAsync(requestedChannelId, instanceId, session.UserId);
						session = sessions.UpdateLaunchContext(session.SessionId, refreshedLaunchContext) ?? session;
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
				var updatedSession = sessions.UpdateLibraryRoles(session.SessionId, refreshedRoles.Type, refreshedRoles.Libraries);
				return Results.Json(updatedSession?.ToResponse(refreshedAuthorization)
					?? session.ToResponse(refreshedAuthorization, refreshedRoles.Type, refreshedRoles.Libraries));
			}

			return session is null
				? Results.Json(new { message = "No active session." }, statusCode: StatusCodes.Status401Unauthorized)
				: Results.Json(session.ToResponse());
		});

		this.WebApplication.MapPost("/api/auth/access-token", async (HttpContext context, ActivityAuthService auth, ActivitySessionStore sessions) =>
		{
			if (auth.IsLocalDevAllowed(context.Request))
				return Results.BadRequest(new { message = "Discord access tokens are unavailable in local development mode." });

			var sessionCookie = context.Request.Cookies[ActivityAuthService.SessionCookieName];
			var session = sessions.GetSession(sessionCookie);
			if (session is null)
			{
				ExpireSessionCookieIfPresent(context, sessionCookie);
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
			}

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
				this.WebApplication.Logger.LogWarning(ex, "Failed to obtain Discord access token for activity user {UserId}.", session.UserId);
				sessions.RemoveSession(session.SessionId);
				ExpireSessionCookieIfPresent(context, sessionCookie);
				return Results.Json(new { message = "Discord authentication expired. Please authenticate again." }, statusCode: StatusCodes.Status401Unauthorized);
			}
		});

		this.WebApplication.MapPost("/api/auth/exchange", async (HttpContext context, AuthExchangeRequest payload, ActivityAuthService auth, ActivitySessionStore sessions) =>
		{
			if (auth.IsLocalDevAllowed(context.Request))
				return Results.Json(new AuthExchangeResponse(BuildLocalDevSession()));

			if (payload is null || string.IsNullOrWhiteSpace(payload.Code))
				return Results.BadRequest(new { message = "OAuth code is required." });
			if (string.IsNullOrWhiteSpace(config.DiscordConfig.DiscordClientSecret))
				return Results.Problem("activity.discord_client_secret is not configured.", statusCode: StatusCodes.Status500InternalServerError);

			try
			{
				var exchange = await auth.ExchangeCodeAsync(payload.Code, payload.InstanceId, payload.ChannelId);
				var ttl = TimeSpan.FromMinutes(Math.Max(5, config.DiscordConfig.SessionTtlMinutes));
				var session = sessions.CreateSession(exchange.User, exchange.Authorization, exchange.Guilds.Select(g => g.Id), exchange.Token, ttl, exchange.LaunchContext, exchange.Type, exchange.Libraries);
				var sessionResponse = session.ToResponse();
				context.Response.Cookies.Append(
					ActivityAuthService.SessionCookieName,
					session.SessionId,
					CreateSessionCookieOptions(ttl, ShouldPartitionCookies(context.Request)));
				return Results.Json(new AuthExchangeResponse(sessionResponse));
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
		});

		this.WebApplication.MapGet("/api/tracking/notions", (ActivityTrackingService tracking) =>
			Results.Json(tracking.GetTrackedNotions()));

		MapTrackerLifecycleRoutes(this.WebApplication);

		this.WebApplication.MapGet("/api/tracking/updates", (HttpContext context, ActivityAuthService auth, ActivitySessionStore sessions, TrackerUpdates updates, CancellationToken cancellationToken) =>
		{
			var localDev = auth.IsLocalDevAllowed(context.Request);
			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			if (!localDev && session is null)
				return Results.Unauthorized();

			context.Response.Headers["X-Accel-Buffering"] = "no";
			return Results.ServerSentEvents(updates.ReadAsync(() => localDev || sessions.GetSession(session?.SessionId) is not null, cancellationToken));
		});

		this.WebApplication.MapGet("/api/tracking/pending-work", async (HttpContext context, ActivityAuthService auth, TrackerService tracker, CancellationToken cancellationToken) =>
		{
			if (auth.IsLocalDevAllowed(context.Request))
				return Results.Json(new Dictionary<string, string[]>());
			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);

			var authorization = await auth.RefreshLibraryRolesAsync(session, cancellationToken);
			return !string.Equals(authorization.Type, "Library Developer", StringComparison.Ordinal)
				|| authorization.Libraries is not { Length: > 0 } libraries
				? Results.Json(new Dictionary<string, string[]>())
				: Results.Json(await tracker.GetPendingWorkAsync(libraries, CanViewUnpublishedActivityFeatures(context, auth), cancellationToken));
		});

		this.WebApplication.MapPost("/api/admin/tracker/import-notions", async (
			HttpContext context,
			ActivityAuthService auth,
			NotionImportService importer,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Tracker migration is limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);

			try
			{
				return Results.Json(await importer.ImportOnceAsync(cancellationToken), statusCode: StatusCodes.Status201Created);
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Failed to import configured Notion trackers into PostgreSQL.");
				return Results.Problem("The tracker import could not be completed. No partial import was committed.", statusCode: StatusCodes.Status502BadGateway);
			}
		});

		this.WebApplication.MapPost("/api/admin/tracker/features", async (
			HttpContext context,
			CreateFeatureRequest payload,
			ActivityAuthService auth,
			TrackerService tracker,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Feature creation is limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);

			try
			{
				return Results.Json(await tracker.CreateFeatureAsync(payload.Title, payload.Description, payload.DiscordReleaseDate, payload.IsActive, payload.IsPublic, payload.References, cancellationToken), statusCode: StatusCodes.Status201Created);
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (Exception ex) when (ex is not DbUpdateException dbException || !IsTrackerWriteConflict(dbException))
			{
				logger.LogError(ex, "Failed to create tracker feature.");
				return Results.Problem("The feature could not be created right now.", statusCode: StatusCodes.Status500InternalServerError);
			}
		});

		ActivityAdminCatalogRoutes.Map(this.WebApplication, this.DiscordClient, config.DiscordConfig, this._designPreview, CanManageNotionsAsync);

		this.WebApplication.MapGet("/api/admin/tracker/github-sync", async (
			HttpContext context,
			ActivityAuthService auth,
			TrackerDbContext db,
			GitHubPullRequestClient gitHub,
			string? search,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(await GitHubSyncOverview.ReadAsync(db, this._designPreview, gitHub.IsConfigured, Configuration.TrackerConfig.GitHubPollIntervalSeconds, search, cancellationToken));
		});

		this.WebApplication.MapGet("/api/admin/tracker/system-health", async (
			HttpContext context,
			ActivityAuthService auth,
			ActivitySystemHealth health,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(await health.SampleAsync(cancellationToken));
		});

		this.WebApplication.MapGet("/api/admin/tracker/features/publication", async (
			HttpContext context,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) => !await CanManageNotionsAsync(context, auth)
				? Results.Json(new { message = "Feature access settings are limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden)
				: Results.Json(await tracker.GetFeatureVisibilityAsync(cancellationToken)));

		this.WebApplication.MapPut("/api/admin/tracker/features/{featureId:guid}", async (
			HttpContext context,
			Guid featureId,
			UpdateFeatureMetadataRequest payload,
			ActivityAuthService auth,
			TrackerService tracker,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Feature access settings are limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);
			try
			{
				var revision = await tracker.UpdateFeatureMetadataAsync(featureId, payload.Title, payload.Description, payload.DiscordReleaseDate, payload.IsActive, payload.IsPublic, payload.References, cancellationToken, payload.Revision);
				return Results.Json(new { revision });
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (DbUpdateConcurrencyException ex)
			{
				var entryKeys = string.Join("; ", ex.Entries.Select(entry =>
				{
					var primaryKey = entry.Metadata.FindPrimaryKey();
					var values = primaryKey is null
						? "unknown key"
						: string.Join(", ", primaryKey.Properties.Select(property => $"{property.Name}={entry.Property(property.Name).CurrentValue}"));
					return $"{entry.Metadata.ClrType.Name} ({values})";
				}));
				logger.LogError(ex, "Concurrency conflict saving tracker feature {FeatureId}; affected entities: {EntryKeys}", featureId, entryKeys);
				return Results.Conflict(new { message = "This save conflicted with another update. Refresh the tracker and try again." });
			}
		});

		this.WebApplication.MapPost("/api/admin/tracker/features/{featureId:guid}/media", async (
			HttpContext context,
			Guid featureId,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Tracker attachments are limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);

			IFormFile? file;
			string? description;
			bool isPublic;
			try
			{
				var form = await context.Request.ReadFormAsync(cancellationToken);
				file = form.Files.GetFile("file");
				description = form["description"].ToString();
				var isPublicValue = form["isPublic"].ToString();
				if (!bool.TryParse(isPublicValue, out isPublic) && !string.IsNullOrEmpty(isPublicValue))
					return Results.BadRequest(new { message = "Attachment visibility must be public or private." });
			}
			catch (InvalidDataException)
			{
				return Results.BadRequest(new { message = "The upload form is invalid or exceeds its size limit." });
			}

			if (file is null || file.Length < 1)
				return Results.BadRequest(new { message = "Select a supported media file within the upload size limit." });

			try
			{
				await using var source = file.OpenReadStream();
				var media = await tracker.AddFeatureMediaAsync(featureId, description ?? string.Empty, file.ContentType, file.Length, source, isPublic, cancellationToken);
				return Results.Json(media, statusCode: StatusCodes.Status201Created);
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
		})
			.WithMetadata(new RequestSizeLimitAttribute(FeatureMediaRequestBodyLimit))
			.WithFormOptions(multipartBodyLengthLimit: FeatureMediaRequestBodyLimit)
			.DisableAntiforgery();
		this.WebApplication.MapDelete("/api/admin/tracker/features/{featureId:guid}/media/{mediaId:guid}", async (
			HttpContext context,
			Guid featureId,
			Guid mediaId,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Tracker attachments are limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);
			try
			{
				await tracker.DeleteFeatureMediaAsync(featureId, mediaId, cancellationToken);
				return Results.NoContent();
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
		});
		this.WebApplication.MapPut("/api/admin/tracker/features/{featureId:guid}/media/{mediaId:guid}/publication", async (
			HttpContext context,
			Guid featureId,
			Guid mediaId,
			SetFeatureMediaPublicRequest payload,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Tracker attachments are limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);
			try
			{
				await tracker.SetFeatureMediaPublicAsync(featureId, mediaId, payload.IsPublic, cancellationToken);
				return Results.NoContent();
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
		});
		this.WebApplication.MapGet("/api/tracking/features/{featureId:guid}/media/{mediaId:guid}", async (
			HttpContext context,
			Guid featureId,
			Guid mediaId,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) =>
		{
			var media = await tracker.GetFeatureMediaAsync(featureId, mediaId, CanViewUnpublishedActivityFeatures(context, auth), cancellationToken);
			if (media is null && await CanViewDisabledTrackersAsync(context, auth))
			{
				context.Response.Headers.CacheControl = "no-store";
				media = await tracker.GetFeatureMediaAsync(featureId, mediaId, includeUnpublished: true, cancellationToken, disabledOnly: true);
			}
			return media is null
				? Results.NotFound()
				: Results.File(media.Path, media.ContentType, enableRangeProcessing: media.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase));
		});
		this.WebApplication.MapPost("/api/tracking/features/{featureId:guid}/media/{mediaId:guid}/discord-attachment", async (
			HttpContext context,
			Guid featureId,
			Guid mediaId,
			ActivityAuthService auth,
			ActivitySessionStore sessions,
			TrackerService tracker,
			ActivityShareService sharing,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			if (auth.IsLocalDevAllowed(context.Request))
				return Results.BadRequest(new { message = "Discord media uploads require an authenticated Activity session." });
			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);

			var media = await tracker.GetFeatureMediaAsync(featureId, mediaId, CanViewUnpublishedActivityFeatures(context, auth), cancellationToken);
			if (media is null)
				return Results.NotFound(new { message = "The tracker media item was not found." });

			try
			{
				var url = await sharing.GetOrCreateDiscordMediaAttachmentAsync(featureId, mediaId, async uploadCancellationToken =>
				{
					var token = await auth.GetValidAccessTokenAsync(sessions, session);
					await using var stream = File.OpenRead(media.Path);
					var fileName = Path.GetFileName(media.Path);
					return await sharing.CreateActivityAttachmentAsync(token.AccessToken, stream, fileName, media.ContentType, uploadCancellationToken);
				}, cancellationToken);
				context.Response.Headers.CacheControl = "no-store";
				return Results.Json(new ActivityMediaViewerResponse(url));
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				logger.LogWarning(ex, "Failed to create a Discord media viewer attachment for feature {FeatureId}, media {MediaId}, and activity user {UserId}.", featureId, mediaId, session.UserId);
				return Results.Problem("Discord could not prepare this media for the viewer.", statusCode: StatusCodes.Status502BadGateway);
			}
		});

		this.WebApplication.MapPut("/api/admin/tracker/features/{featureId:guid}/publication", async (
			HttpContext context,
			Guid featureId,
			SetFeaturePublicRequest payload,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Feature access settings are limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);
			try
			{
				await tracker.SetFeaturePublicAsync(featureId, payload.IsPublic, cancellationToken);
				return Results.NoContent();
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
		});

		this.WebApplication.MapPut("/api/admin/tracker/features/{featureId:guid}/active", async (
			HttpContext context,
			Guid featureId,
			SetFeatureActiveRequest payload,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Feature access settings are limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);
			try
			{
				await tracker.SetFeatureActiveAsync(featureId, payload.IsActive, cancellationToken);
				return Results.NoContent();
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
		});

		this.WebApplication.MapGet("/api/tracking/implementations/{implementationId:guid}/audit", async (
			HttpContext context,
			Guid implementationId,
			TrackerService tracker,
			DiscordClient discordClient,
			ActivityAuthService auth,
			CancellationToken cancellationToken) =>
		{
			var localDev = auth.IsLocalDevAllowed(context.Request);
			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			if (!localDev && session is null)
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
			if (!await tracker.IsImplementationVisibleAsync(implementationId, CanViewUnpublishedActivityFeatures(context, auth), cancellationToken))
				return Results.NotFound(new { message = "The implementation was not found." });
			var library = await tracker.GetLibraryForImplementationAsync(implementationId, cancellationToken);
			if (library is null)
				return Results.NotFound(new { message = "The implementation was not found." });
			if (!localDev && !await auth.CanEditLibraryAsync(session!, library.Name))
				return Results.Json(new { message = "You are not allowed to view this library's history." }, statusCode: StatusCodes.Status403Forbidden);

			var entries = await tracker.GetImplementationAuditAsync(implementationId, cancellationToken);
			return this._designPreview
				? Results.Json(entries)
				: Results.Json(entries.Select(entry => ulong.TryParse(entry.ActorDiscordUserId, out var actorId)
					&& discordClient.TryGetUser(actorId, out var actor, fetch: false)
					? (entry with { ActorAvatarUrl = actor.AvatarUrl })
					: entry));
		});

		this.WebApplication.MapPost("/api/tracking/implementations/{implementationId:guid}/manual", async (
			HttpContext context,
			Guid implementationId,
			SetManualImplementationRequest payload,
			TrackerService tracker,
			ActivityAuthService auth,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			var localDev = auth.IsLocalDevAllowed(context.Request);
			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			if (!localDev && session is null)
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
			if (!Enum.TryParse<ImplementationStatus>(payload.Status, true, out var status) || !Enum.IsDefined(status))
				return Results.BadRequest(new { message = "Select a valid implementation status." });
			try
			{
				if (!await tracker.IsImplementationVisibleAsync(implementationId, CanViewUnpublishedActivityFeatures(context, auth), cancellationToken))
					return Results.NotFound(new { message = "The implementation was not found." });
				var library = await tracker.GetLibraryForImplementationAsync(implementationId, cancellationToken);
				if (library is null)
					return Results.NotFound(new { message = "The implementation was not found." });
				if (!localDev && !await auth.CanEditLibraryAsync(session!, library.Name))
					return Results.Json(new { message = "You are not allowed to edit this library." }, statusCode: StatusCodes.Status403Forbidden);
				await tracker.SetManualImplementationAsync(implementationId, status, payload.Version, payload.CommitUrl, session is null ? null : checked((long)session.UserId), session?.Username ?? "Local Development", cancellationToken: cancellationToken);
				return Results.NoContent();
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (Exception ex) when (ex is not DbUpdateException dbException || !IsTrackerWriteConflict(dbException))
			{
				logger.LogError(ex, "Failed to update manual tracking for implementation {ImplementationId}.", implementationId);
				return Results.Problem("The manual update could not be saved right now.", statusCode: StatusCodes.Status500InternalServerError);
			}
		});

		this.WebApplication.MapPost("/api/tracking/implementations/{implementationId:guid}/edit", async (
			HttpContext context,
			Guid implementationId,
			UpdateImplementationDetailsRequest payload,
			TrackerService tracker,
			ActivityAuthService auth,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			var localDev = auth.IsLocalDevAllowed(context.Request);
			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			if (!localDev && session is null)
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
			if (payload is null)
				return Results.BadRequest(new { message = "An implementation update is required." });
			var status = ImplementationStatus.NotStarted;
			if (!payload.AutoTrack
				&& (!Enum.TryParse<ImplementationStatus>(payload.Status?.Replace(" ", string.Empty), true, out status)
					|| !Enum.IsDefined(status)))
				return Results.BadRequest(new { message = "Select a valid implementation status." });

			try
			{
				if (!await tracker.IsImplementationVisibleAsync(implementationId, CanViewUnpublishedActivityFeatures(context, auth), cancellationToken))
					return Results.NotFound(new { message = "The implementation was not found." });
				var library = await tracker.GetLibraryForImplementationAsync(implementationId, cancellationToken);
				if (library is null)
					return Results.NotFound(new { message = "The implementation was not found." });
				if (!localDev && !await auth.CanEditLibraryAsync(session!, library.Name))
					return Results.Json(new { message = "You are not allowed to edit this library." }, statusCode: StatusCodes.Status403Forbidden);

				await tracker.UpdateImplementationDetailsAsync(
					implementationId,
					payload.AutoTrack,
					status,
					payload.PullRequestUrl,
					payload.Version,
					payload.CommitUrl,
					payload.RepositoryUrl,
					payload.Notes,
					payload.ReleaseUrl,
					session is null ? null : checked((long)session.UserId),
					session?.Username ?? "Local Development",
					cancellationToken: cancellationToken,
					expectedImplementationVersion: payload.ImplementationRevision,
					expectedLibraryVersion: payload.LibraryRevision);
				return Results.NoContent();
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
			catch (Exception ex) when (ex is not DbUpdateException dbException || !IsTrackerWriteConflict(dbException))
			{
				logger.LogError(ex, "Failed to update implementation {ImplementationId}.", implementationId);
				return Results.Problem("The implementation could not be updated right now.", statusCode: StatusCodes.Status500InternalServerError);
			}
		});

		this.WebApplication.MapPost("/api/tracking/implementations/{implementationId:guid}/pull-request", async (
			HttpContext context,
			Guid implementationId,
			AddPullRequestRequest payload,
			TrackerService tracker,
			ActivityAuthService auth,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			var localDev = auth.IsLocalDevAllowed(context.Request);
			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			if (!localDev && session is null)
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
			if (payload is null || string.IsNullOrWhiteSpace(payload.Url))
				return Results.BadRequest(new { message = "A GitHub pull request URL is required." });

			try
			{
				if (!await tracker.IsImplementationVisibleAsync(implementationId, CanViewUnpublishedActivityFeatures(context, auth), cancellationToken))
					return Results.NotFound(new { message = "The implementation was not found." });
				var library = await tracker.GetLibraryForImplementationAsync(implementationId, cancellationToken);
				if (library is null)
					return Results.NotFound(new { message = "The implementation was not found." });
				if (!localDev && !await auth.CanEditLibraryAsync(session!, library.Name))
					return Results.Json(new { message = "You are not allowed to edit this library." }, statusCode: StatusCodes.Status403Forbidden);
				await tracker.AddPullRequestAsync(implementationId, payload.Url, session is null ? null : checked((long)session.UserId), session?.Username ?? "Local Development", cancellationToken: cancellationToken);
				return Results.NoContent();
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
			catch (Exception ex) when (ex is not DbUpdateException dbException || !IsTrackerWriteConflict(dbException))
			{
				logger.LogError(ex, "Failed to attach GitHub PR to implementation {ImplementationId}.", implementationId);
				return Results.Problem("The pull request could not be attached right now.", statusCode: StatusCodes.Status502BadGateway);
			}
		});

		this.WebApplication.MapPost("/api/tracking/implementations/{implementationId:guid}/release", async (
			HttpContext context,
			Guid implementationId,
			RecordReleaseRequest payload,
			TrackerService tracker,
			ActivityAuthService auth,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			var localDev = auth.IsLocalDevAllowed(context.Request);
			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			if (!localDev && session is null)
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
			if (payload is null || string.IsNullOrWhiteSpace(payload.Version))
				return Results.BadRequest(new { message = "A release version is required." });

			try
			{
				if (!await tracker.IsImplementationVisibleAsync(implementationId, CanViewUnpublishedActivityFeatures(context, auth), cancellationToken))
					return Results.NotFound(new { message = "The implementation was not found." });
				var library = await tracker.GetLibraryForImplementationAsync(implementationId, cancellationToken);
				if (library is null)
					return Results.NotFound(new { message = "The implementation was not found." });
				if (!localDev && !await auth.CanEditLibraryAsync(session!, library.Name))
					return Results.Json(new { message = "You are not allowed to edit this library." }, statusCode: StatusCodes.Status403Forbidden);
				await tracker.RecordReleaseAsync(implementationId, payload.Version, payload.ReleaseUrl, session is null ? null : checked((long)session.UserId), session?.Username ?? "Local Development", cancellationToken: cancellationToken);
				return Results.NoContent();
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
			catch (Exception ex) when (ex is not DbUpdateException dbException || !IsTrackerWriteConflict(dbException))
			{
				logger.LogError(ex, "Failed to record release for implementation {ImplementationId}.", implementationId);
				return Results.Problem("The release could not be recorded right now.", statusCode: StatusCodes.Status500InternalServerError);
			}
		});

		this.WebApplication.MapPost("/api/tracking/implementations/{implementationId:guid}/repository", async (
			HttpContext context,
			Guid implementationId,
			SetLibraryRepositoryRequest payload,
			TrackerService tracker,
			ActivityAuthService auth,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			var localDev = auth.IsLocalDevAllowed(context.Request);
			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			if (!localDev && session is null)
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
			if (payload is null)
				return Results.BadRequest(new { message = "A repository URL is required." });

			try
			{
				if (!await tracker.IsImplementationVisibleAsync(implementationId, CanViewUnpublishedActivityFeatures(context, auth), cancellationToken))
					return Results.NotFound(new { message = "The implementation was not found." });
				var library = await tracker.GetLibraryForImplementationAsync(implementationId, cancellationToken);
				if (library is null)
					return Results.NotFound(new { message = "The implementation was not found." });
				if (!localDev && !await auth.CanEditLibraryAsync(session!, library.Name))
					return Results.Json(new { message = "You are not allowed to edit this library." }, statusCode: StatusCodes.Status403Forbidden);

				var result = await tracker.UpdateLibraryRepositoryUrlAsync(library.Key, payload.RepositoryUrl, session is null ? null : checked((long)session.UserId), session?.Username ?? "Local Development", cancellationToken);
				return Results.Json(result);
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
			catch (Exception ex) when (ex is not DbUpdateException dbException || !IsTrackerWriteConflict(dbException))
			{
				logger.LogError(ex, "Failed to update repository URL for implementation {ImplementationId}.", implementationId);
				return Results.Problem("The library repository URL could not be updated right now.", statusCode: StatusCodes.Status500InternalServerError);
			}
		});

		this.WebApplication.MapGet("/api/admin/notions", async (
			HttpContext context,
			ActivityAuthService auth,
			NotionManagementService management,
			ILogger<DiscordBot> logger) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Notion management is limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);

			try
			{
				return Results.Json(await management.GetNotionsAsync());
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Failed to discover Notion trackers for Activity administration.");
				return Results.Problem("Notion trackers could not be discovered right now.", statusCode: StatusCodes.Status502BadGateway);
			}
		});

		this.WebApplication.MapPost("/api/admin/notions", async (
			HttpContext context,
			CreateNotionRequest payload,
			ActivityAuthService auth,
			NotionManagementService management,
			ILogger<DiscordBot> logger) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Notion management is limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);

			if (payload is null)
				return Results.BadRequest(new { message = "A title and description are required." });

			var title = payload.Title?.Trim();
			var description = payload.Description?.Trim();
			if (string.IsNullOrWhiteSpace(title) || title.Length > 100
				|| string.IsNullOrWhiteSpace(description) || description.Length > 500)
				return Results.BadRequest(new { message = "A title of 1–100 characters and description of 1–500 characters are required." });

			try
			{
				var created = await management.CreateAsync(title, description, payload.AutoEnable);
				return Results.Json(created, statusCode: StatusCodes.Status201Created);
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Failed to create a Notion tracker from the configured template.");
				return Results.Problem("The Notion tracker could not be created. Check the bot host logs for details.", statusCode: StatusCodes.Status502BadGateway);
			}
		});

		this.WebApplication.MapPost("/api/admin/notions/{pageId}/enable", async (
			HttpContext context,
			string pageId,
			ActivityAuthService auth,
			NotionManagementService management,
			ILogger<DiscordBot> logger) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Notion management is limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);

			try
			{
				await management.EnableAsync(pageId);
				return Results.NoContent();
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Failed to enable Notion tracker {PageId}.", pageId);
				return Results.Problem("The Notion tracker could not be enabled.", statusCode: StatusCodes.Status502BadGateway);
			}
		});

		this.WebApplication.MapPost("/api/admin/notions/{pageId}/disable", async (
			HttpContext context,
			string pageId,
			ActivityAuthService auth,
			NotionManagementService management,
			ILogger<DiscordBot> logger) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Notion management is limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);

			try
			{
				await management.DisableAsync(pageId);
				return Results.NoContent();
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Failed to disable Notion tracker {PageId}.", pageId);
				return Results.Problem("The Notion tracker could not be disabled.", statusCode: StatusCodes.Status500InternalServerError);
			}
		});

		this.WebApplication.MapGet("/api/admin/notions/{pageId}/metadata", async (
			HttpContext context,
			string pageId,
			ActivityAuthService auth,
			NotionManagementService management,
			ILogger<DiscordBot> logger) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Notion management is limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);

			try
			{
				return Results.Json(await management.GetMetadataAsync(pageId));
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Failed to retrieve metadata for Notion tracker {PageId}.", pageId);
				return Results.Problem("Notion metadata could not be loaded.", statusCode: StatusCodes.Status502BadGateway);
			}
		});

		this.WebApplication.MapPut("/api/admin/notions/{pageId}/metadata", async (
			HttpContext context,
			string pageId,
			UpdateNotionMetadataRequest payload,
			ActivityAuthService auth,
			NotionManagementService management,
			ILogger<DiscordBot> logger) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.Json(new { message = "Notion management is limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden);

			var title = payload?.Title?.Trim();
			var description = payload?.Description?.Trim();
			if (string.IsNullOrWhiteSpace(title) || title.Length > 2000
				|| string.IsNullOrWhiteSpace(description) || description.Length > 2000)
				return Results.BadRequest(new { message = "A title and description of 1–2,000 characters are required." });

			try
			{
				var result = await management.UpdateMetadataAsync(pageId, title, description);
				return Results.Json(result);
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (Exception ex)
			{
				logger.LogWarning(ex, "Failed to update title or description for Notion tracker {PageId}.", pageId);
				return Results.Problem("The Notion tracker could not be updated. Check the bot host logs for details.", statusCode: StatusCodes.Status502BadGateway);
			}
		});

		this.WebApplication.MapGet("/api/tracking/notions/{pageId}", async (string pageId, ActivityTrackingService tracking, ILogger<DiscordBot> logger, bool refresh = false) =>
		{
			try
			{
				var notion = await tracking.GetTrackedNotionAsync(pageId, refresh);
				return notion is null
					? Results.NotFound(new { message = "The requested notion is not configured for tracking." })
					: Results.Json(notion);
			}
			catch (Exception ex)
			{
				logger.LogError("Failed to build read-only Activity statistics for configured notion {PageId}. Exception: {Exception}", pageId.Replace("\r", string.Empty).Replace("\n", string.Empty), ex.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty));
				return Results.Problem("The tracking data could not be loaded right now.", statusCode: StatusCodes.Status502BadGateway);
			}
		});

		this.WebApplication.MapPost("/api/tracking/notions/{pageId}/libraries/update", async (
			HttpContext context,
			string pageId,
			UpdateLibraryRequest payload,
			ActivityTrackingService tracking,
			ActivityAuthService auth,
			ILogger<DiscordBot> logger) =>
		{
			var localDev = auth.IsLocalDevAllowed(context.Request);
			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			if (!localDev && session is null)
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);

			if (payload is null || string.IsNullOrWhiteSpace(payload.LibraryName) || string.IsNullOrWhiteSpace(payload.Status))
				return Results.BadRequest(new { message = "Library name and status are required." });

			if (!localDev && !await auth.CanEditLibraryAsync(session!, payload.LibraryName))
				return Results.Json(new { message = "You are not allowed to edit this library." }, statusCode: StatusCodes.Status403Forbidden);

			try
			{
				await tracking.UpdateLibraryAsync(pageId, session?.UserId ?? 0, payload.LibraryName, payload.Status, payload.PrCommit, payload.Version, payload.Notes);
				return Results.NoContent();
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (Exception ex)
			{
				logger.LogError("Failed to update library {LibraryName} in notion {PageId} for activity user {UserId}. Exception: {Exception}", payload.LibraryName.Replace("\r", string.Empty).Replace("\n", string.Empty), pageId.Replace("\r", string.Empty).Replace("\n", string.Empty), session?.UserId ?? 0, ex.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty));
				return Results.Problem("The library could not be updated right now.", statusCode: StatusCodes.Status502BadGateway);
			}
		});

		this.WebApplication.MapPost("/api/tracking/notions/{pageId}/quick-link", async (
			HttpContext context,
			string pageId,
			ActivityTrackingService tracking,
			ActivityShareService sharing,
			ActivityAuthService auth,
			ActivitySessionStore sessions,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			if (auth.IsLocalDevAllowed(context.Request))
				return Results.NoContent();

			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);

			try
			{
				var notion = await tracking.GetTrackedNotionAsync(pageId);
				if (notion is null)
					return Results.NotFound(new { message = "The requested notion is not configured for tracking." });

				var token = await auth.GetValidAccessTokenAsync(sessions, session);
				await sharing.TryProvisionQuickLinkAsync(notion, token.AccessToken, cancellationToken);
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				// Custom links still route by custom_id without their optional Discord preview.
				logger.LogDebug("Best-effort quick-link provisioning failed for notion {PageId}. Exception: {Exception}", pageId.Replace("\r", string.Empty).Replace("\n", string.Empty), ex.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty));
			}

			return Results.NoContent();
		});

		this.WebApplication.MapPost("/api/tracking/features/{featureId}/share-image", async (
			HttpContext context,
			string featureId,
			IFormFile? image,
			TrackerService tracker,
			ActivityShareService sharing,
			ActivityAuthService auth,
			ActivitySessionStore sessions,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			if (auth.IsLocalDevAllowed(context.Request))
				return Results.BadRequest(new { message = "Chart sharing is only available inside Discord." });

			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);

			if (await tracker.GetFeatureAsync(featureId, CanViewUnpublishedActivityFeatures(context, auth), cancellationToken) is null)
				return Results.NotFound(new { message = "The requested feature was not found." });

			if (image is null || image.Length == 0)
				return Results.BadRequest(new { message = "A PNG chart image is required." });
			if (image.Length > 8 * 1024 * 1024)
				return Results.BadRequest(new { message = "The chart image must be 8 MB or smaller." });
			if (!string.Equals(image.ContentType, "image/png", StringComparison.OrdinalIgnoreCase))
				return Results.BadRequest(new { message = "Only PNG chart images can be shared." });

			try
			{
				var token = await auth.GetValidAccessTokenAsync(sessions, session);
				await using var stream = image.OpenReadStream();
				var fileName = $"{SanitizeActivityFileName(featureId)}-statistics.png";
				var mediaUrl = await sharing.CreateActivityAttachmentAsync(token.AccessToken, stream, fileName, image.ContentType, cancellationToken);
				return Results.Json(new ActivityShareImageResponse(mediaUrl));
			}
			catch (Exception ex)
			{
				logger.LogWarning("Failed to upload shared chart image for feature {FeatureId} and activity user {UserId}. Exception: {Exception}", featureId.Replace("\r", string.Empty).Replace("\n", string.Empty), session.UserId, ex.ToString().Replace("\r", string.Empty).Replace("\n", string.Empty));
				return Results.Problem("Discord could not prepare this chart for sharing.", statusCode: StatusCodes.Status502BadGateway);
			}
		}).DisableAntiforgery();

		this.WebApplication.MapPost("/api/auth/logout", (HttpContext context, ActivitySessionStore sessions) =>
		{
			sessions.RemoveSession(context.Request.Cookies[ActivityAuthService.SessionCookieName]);
			context.Response.Cookies.Delete(
				ActivityAuthService.SessionCookieName,
				CreateSessionCookieOptions(TimeSpan.Zero, ShouldPartitionCookies(context.Request)));
			return Results.Ok();
		});

		PublicSiteRoutes.MapEndpoints(this.WebApplication);

		Console.WriteLine($"Serving activity UI at http://localhost:{config.DiscordConfig.Port}\nCtrl+C to stop.");
		await this.WebApplication.StartAsync();
	}

	private static bool IsAnonymousApiPath(HttpRequest request)
		=> request.Path.StartsWithSegments("/api/auth/config", StringComparison.OrdinalIgnoreCase)
			|| request.Path.StartsWithSegments("/api/auth/exchange", StringComparison.OrdinalIgnoreCase)
			|| request.Path.StartsWithSegments("/api/auth/session", StringComparison.OrdinalIgnoreCase)
			|| request.Path.StartsWithSegments("/api/auth/logout", StringComparison.OrdinalIgnoreCase)
			|| (request.Path.StartsWithSegments("/api/v1/trackers", StringComparison.OrdinalIgnoreCase)
				&& HttpMethods.IsGet(request.Method));

	private static async Task<bool> CanManageNotionsAsync(HttpContext context, ActivityAuthService auth)
		=> auth.IsLocalDevAllowed(context.Request) || (context.Items[typeof(ActivitySession)] is ActivitySession session && await auth.CanManageNotionsAsync(session));

	internal static void MapTrackerLifecycleRoutes(WebApplication app)
	{
		app.MapGet("/api/tracking/features", async (HttpContext context, ActivityAuthService auth, TrackerService tracker, CancellationToken cancellationToken) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(await tracker.GetFeaturesAsync(CanViewUnpublishedActivityFeatures(context, auth), cancellationToken,
				includeDisabled: await CanViewDisabledTrackersAsync(context, auth)));
		});

		app.MapGet("/api/tracking/features/{featureKey}", async (HttpContext context, ActivityAuthService auth, string featureKey, TrackerService tracker, CancellationToken cancellationToken) =>
		{
			var feature = await tracker.GetFeatureAsync(featureKey, CanViewUnpublishedActivityFeatures(context, auth), cancellationToken);
			if (feature is null && await CanViewDisabledTrackersAsync(context, auth))
			{
				context.Response.Headers.CacheControl = "no-store";
				feature = await tracker.GetDisabledFeatureAsync(featureKey, cancellationToken);
			}
			return feature is null ? Results.NotFound(new { message = "The requested feature was not found." }) : Results.Json(feature);
		});

		app.MapDelete("/api/admin/tracker/features/{featureId:guid}", async (
			HttpContext context, Guid featureId, uint? revision, ActivityAuthService auth, TrackerService tracker, CancellationToken cancellationToken) =>
		{
			if (!await CanManageNotionsAsync(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);
			if (revision is null or 0)
				return Results.BadRequest(new { message = "Open a fresh confirmation before deleting this tracker." });

			try
			{
				var attachmentCleanupFailures = await tracker.DeleteFeatureAsync(featureId, revision.Value, cancellationToken);
				return Results.Json(new { attachmentCleanupFailures });
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (DbUpdateConcurrencyException)
			{
				return Results.Conflict(new { message = "This tracker changed. Refresh the list and confirm the deletion again." });
			}
		});
	}

	private static Task<bool> CanViewDisabledTrackersAsync(HttpContext context, ActivityAuthService auth)
		=> auth.IsLocalDevAllowed(context.Request)
			|| auth.IsDesignModeAdmin
			|| context.Items[typeof(ActivitySession)] is ActivitySession { Type: "Admin" or "Employee" }
			? CanManageNotionsAsync(context, auth)
			: Task.FromResult(false);

	private static bool CanViewUnpublishedActivityFeatures(HttpContext context, ActivityAuthService auth)
	{
		return auth.IsLocalDevAllowed(context.Request) || auth.IsDesignModeAdmin || context.Items[typeof(ActivitySession)] is ActivitySession { Type: "Bot Developer" } || (context.Items[typeof(ActivitySession)] is ActivitySession
		{ LaunchContext.GuildId: { } guildId }
			&& Configuration.DiscordConfig.AllowedGuildIds.Contains(guildId));
	}

	private static bool IsAlwaysAnonymousStaticPath(PathString path)
		=> path.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase)
			|| path.Equals("/discord.png", StringComparison.OrdinalIgnoreCase)
			|| path.Equals("/style.css")
			|| path.Equals("/health");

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

	private static SessionResponse BuildLocalDevSession()
		=> new(
			new ViewerIdentity("856780995629154305", "Lulalaby", "Lala", null, "Admin", [.. Configuration.DiscordConfig.LibraryRoleMapping.Values]),
			new AuthorizationSnapshot(true, false, true, false, false),
			true,
			null,
			null);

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

	private static string SanitizeActivityFileName(string value)
		=> new([.. value.Where(character => char.IsLetterOrDigit(character) || character is '-' or '_')]);

	internal static async Task HandleTrackerWriteConflictsAsync(HttpContext context, RequestDelegate next)
	{
		try
		{
			await next(context);
		}
		catch (DbUpdateException ex) when (IsTrackerWriteConflict(ex) && !context.Response.HasStarted)
		{
			context.Response.StatusCode = StatusCodes.Status409Conflict;
			await context.Response.WriteAsJsonAsync(new { message = "Another update changed this tracker while you were editing. Refresh and try again." }, context.RequestAborted);
		}
	}

	internal static bool IsTrackerWriteConflict(DbUpdateException exception)
		=> exception is DbUpdateConcurrencyException
			|| exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Libraries_NormalizedRepositoryUrl" or "IX_PullRequests_ImplementationId" or "IX_FeatureReferences_FeatureId_Kind" };

	private sealed record UpdateLibraryRequest(string LibraryName, string Status, string? PrCommit, string? Version, string? Notes);
	private sealed record CreateNotionRequest(string Title, string Description, bool AutoEnable = true);
	private sealed record UpdateNotionMetadataRequest(string Title, string Description);
	private sealed record CreateFeatureRequest(string Title, string? Description, DateOnly? DiscordReleaseDate = null, bool IsActive = false, bool IsPublic = false, FeatureReferenceInput[]? References = null);
	private sealed record UpdateFeatureMetadataRequest(string Title, string? Description, DateOnly? DiscordReleaseDate, bool IsActive, bool IsPublic, FeatureReferenceInput[]? References = null, uint? Revision = null);
	private sealed record SetFeaturePublicRequest(bool IsPublic);
	private sealed record SetFeatureActiveRequest(bool IsActive);
	private sealed record SetManualImplementationRequest(string Status, string? Version, string? CommitUrl);
	private sealed record UpdateImplementationDetailsRequest(bool AutoTrack, string? Status, string? PullRequestUrl, string? Version, string? CommitUrl, string? RepositoryUrl, string? Notes, string? ReleaseUrl, uint? ImplementationRevision, uint? LibraryRevision);
	private sealed record AddPullRequestRequest(string Url);
	private sealed record SetLibraryRepositoryRequest(string? RepositoryUrl);
	private sealed record RecordReleaseRequest(string Version, string? ReleaseUrl);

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
