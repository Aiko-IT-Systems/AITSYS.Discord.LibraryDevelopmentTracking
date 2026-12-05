// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

using DisCatSharp;
using Npgsql;
using StackExchange.Redis;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public static class PublicSiteRoutes
{
	private const string PublicContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: https://cdn.discordapp.com; connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";

	public static async Task WriteIndexAsync(HttpContext context)
	{
		var indexPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "public", "index.html");
		if (!File.Exists(indexPath))
		{
			context.Response.StatusCode = StatusCodes.Status404NotFound;
			return;
		}

		context.Response.Headers.XContentTypeOptions = "nosniff";
		context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
		context.Response.Headers.ContentSecurityPolicy = PublicContentSecurityPolicy;
		context.Response.Headers.CacheControl = "no-store";
		context.Response.ContentType = "text/html; charset=utf-8";
		await context.Response.SendFileAsync(indexPath, context.RequestAborted);
	}

	public static void AddServices(IServiceCollection services)
	{
		var connectionString = Environment.GetEnvironmentVariable("PUBLIC_TRACKER_DATABASE_CONNECTION_STRING");
		if (string.IsNullOrWhiteSpace(connectionString))
			throw new InvalidOperationException("PUBLIC_TRACKER_DATABASE_CONNECTION_STRING must use the dedicated read-only tracker_public database role.");

		var database = new NpgsqlConnectionStringBuilder(connectionString);
		if (!string.Equals(database.Username, "tracker_public", StringComparison.Ordinal)
			|| string.IsNullOrWhiteSpace(database.Password))
			throw new InvalidOperationException("The public site requires a password-authenticated tracker_public database account.");

		services.AddDbContext<PublicTrackerDbContext>(options => options.UseNpgsql(connectionString));
		services.AddScoped<PublicTrackerService>();
	}

	public static bool IsPublicPath(PathString path)
		=> path.Equals("/public", StringComparison.OrdinalIgnoreCase)
			|| path.StartsWithSegments("/public", StringComparison.OrdinalIgnoreCase)
			|| path.Equals("/features", StringComparison.OrdinalIgnoreCase)
			|| path.StartsWithSegments("/features", StringComparison.OrdinalIgnoreCase)
			|| path.StartsWithSegments("/api/v1/trackers", StringComparison.OrdinalIgnoreCase);

	public static bool IsPublicRequest(HttpRequest request)
		=> IsPublicPath(request.Path)
			&& (!IsRateLimitedApiPath(request.Path) || HttpMethods.IsGet(request.Method));

	public static bool IsRateLimitedApiPath(PathString path)
		=> path.StartsWithSegments("/public/api", StringComparison.OrdinalIgnoreCase)
			|| path.StartsWithSegments("/api/v1/trackers", StringComparison.OrdinalIgnoreCase);

	public static void UseStaticFiles(WebApplication app)
	{
		var publicRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot", "public");
		var fileProvider = new PhysicalFileProvider(publicRoot);
		app.Lifetime.ApplicationStopped.Register(fileProvider.Dispose);

		app.Use(async (context, next) =>
		{
			if (context.Request.Path.Equals("/public", StringComparison.OrdinalIgnoreCase)
				|| context.Request.Path.Equals("/public/", StringComparison.OrdinalIgnoreCase)
				|| context.Request.Path.Equals("/public/index.html", StringComparison.OrdinalIgnoreCase))
			{
				context.Response.Redirect("/features");
				return;
			}

			if (IsPublicPath(context.Request.Path))
			{
				context.Response.Headers.XContentTypeOptions = "nosniff";
				context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
				context.Response.Headers.ContentSecurityPolicy = PublicContentSecurityPolicy;
				context.Response.Headers.CacheControl = "no-store";
			}
			await next();
		});

		app.UseDefaultFiles(new DefaultFilesOptions
		{
			FileProvider = fileProvider,
			RequestPath = "/public"
		});
		app.UseStaticFiles(new StaticFileOptions
		{
			FileProvider = fileProvider,
			RequestPath = "/public"
		});
	}

	public static void MapEndpoints(WebApplication app)
	{
		app.MapGet("/public", () => Results.Redirect("/features"));
		app.MapGet("/features", async context => await WriteIndexAsync(context));
		app.MapFallback("/features/{**path}", async (HttpContext context, string? path) =>
		{
			if (path?.Contains('/') == true)
			{
				context.Response.StatusCode = StatusCodes.Status404NotFound;
				return;
			}

			await WriteIndexAsync(context);
		});
		MapPublicAsset(app, "/public/index.html", "index.html", "text/html; charset=utf-8");
		MapPublicAsset(app, "/public/site.js", "site.js", "text/javascript; charset=utf-8");
		MapPublicAsset(app, "/public/site.js.map", "site.js.map", "application/json; charset=utf-8");
		MapPublicAsset(app, "/public/site.css", "site.css", "text/css; charset=utf-8");
		MapPublicAsset(app, "/public/site.css.map", "site.css.map", "application/json; charset=utf-8");
		var publicApi = app.MapGroup(string.Empty).AddEndpointFilter(async (context, next) =>
		{
			try
			{
				return await next(context);
			}
			catch (Exception ex) when (ex is RedisException or TimeoutException or PublicTrackerCacheUnavailableException)
			{
				context.HttpContext.RequestServices.GetRequiredService<ILogger<PublicTrackerService>>()
					.LogDebug(ex, "Public tracker cache unavailable.");
				return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
			}
		});

		publicApi.MapGet("/public/api/summary", async (PublicTrackerService tracker, CancellationToken token) =>
			await GetSummaryAsync(tracker, token));
		app.MapGet("/public/api/branding", (DiscordClient discordClient) =>
			Results.Json(new { avatarUrl = discordClient.CurrentUser?.AvatarUrl }));
		publicApi.MapGet("/public/api/stats", async (PublicTrackerService tracker, CancellationToken token) =>
			await GetStatsAsync(tracker, token));
		publicApi.MapGet("/public/api/features/{key}", async (string key, PublicTrackerService tracker, CancellationToken token) =>
		{
			var feature = await tracker.GetFeatureDetailsAsync(key, token);
			return feature is null ? Results.NotFound() : Results.Json(feature);
		});
		publicApi.MapGet("/api/v1/trackers", async (PublicTrackerService tracker, CancellationToken token) =>
			await GetSummaryAsync(tracker, token));
		publicApi.MapGet("/api/v1/trackers/stats", async (PublicTrackerService tracker, CancellationToken token) =>
			await GetStatsAsync(tracker, token));
		publicApi.MapGet("/api/v1/trackers/{id}", async (string id, PublicTrackerService tracker, CancellationToken token) =>
		{
			var feature = await tracker.GetFeatureDetailsAsync(id, token);
			return feature is null ? Results.NotFound() : Results.Json(feature);
		});
		publicApi.MapGet("/api/v1/trackers/{id}/media/{mediaId:guid}", async (string id, Guid mediaId, PublicTrackerService tracker, CancellationToken token) =>
		{
			var media = await tracker.GetPublicMediaAsync(id, mediaId, token);
			return media is null
				? Results.NotFound()
				: Results.File(media.Path, media.ContentType, enableRangeProcessing: media.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase));
		});
		app.MapFallback("/public/{**path}", async (HttpContext context, string? path) =>
		{
			if (string.Equals(path, "api", StringComparison.OrdinalIgnoreCase)
				|| path?.StartsWith("api/", StringComparison.OrdinalIgnoreCase) == true)
			{
				context.Response.StatusCode = StatusCodes.Status404NotFound;
				return;
			}

			// Missing assets must not be redirected to a feature page.
			if (path?.Contains('/') == true)
			{
				context.Response.StatusCode = StatusCodes.Status404NotFound;
				return;
			}

			var indexPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "public", "index.html");
			if (!File.Exists(indexPath))
			{
				context.Response.StatusCode = StatusCodes.Status404NotFound;
				return;
			}

			var featurePath = string.IsNullOrWhiteSpace(path)
				? "/features"
				: "/features/" + string.Join("/", path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
			context.Response.Redirect(featurePath + context.Request.QueryString);
		});
	}

	private static async Task<IResult> GetSummaryAsync(PublicTrackerService tracker, CancellationToken token)
	{
		var overview = await tracker.GetOverviewAsync(token);
		return Results.Json(new { overview.Features, overview.FeatureCount, overview.LibraryCount, overview.ImplementationCount });
	}

	private static async Task<IResult> GetStatsAsync(PublicTrackerService tracker, CancellationToken token)
		=> Results.Json((await tracker.GetOverviewAsync(token)).Stats);

	private static void MapPublicAsset(WebApplication app, string route, string fileName, string contentType)
	{
		app.MapGet(route, () =>
		{
			var filePath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "public", fileName);
			return File.Exists(filePath)
				? Results.File(filePath, contentType)
				: Results.NotFound();
		});
	}
}
