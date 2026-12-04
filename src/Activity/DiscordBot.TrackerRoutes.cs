// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace AITSYS.Discord.LibraryDevelopmentTracking;

public sealed partial class DiscordBot
{
	private void MapActivityTrackerRoutes(Config config)
	{
		this.WebApplication.MapGet("/api/tracking/notions", (ActivityTrackingService tracking) =>
			Results.Json(tracking.GetTrackedNotions()));

		MapTrackerLifecycleRoutes(this.WebApplication);
		ActivityEditPresenceRoutes.Map(this.WebApplication, CanViewUnpublishedActivityFeatures);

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
				|| await auth.ResolveLibraryNamesAsync(authorization.Libraries, cancellationToken) is not { Length: > 0 } libraries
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
				var revision = await tracker.UpdateFeatureMetadataAsync(featureId, payload.Title, payload.Description, payload.DiscordReleaseDate, payload.IsActive, payload.IsPublic, payload.References, payload.Revision, cancellationToken);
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
	}

	private void MapActivityFeatureStateRoutes()
	{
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
	}

	internal static void MapTrackerLifecycleRoutes(WebApplication app)
	{
		app.MapGet("/api/tracking/features", async (HttpContext context, ActivityAuthService auth, TrackerService tracker, CancellationToken cancellationToken) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(await tracker.GetFeaturesAsync(CanViewUnpublishedActivityFeatures(context, auth), includeDisabled: await CanViewDisabledTrackersAsync(context, auth),
				cancellationToken: cancellationToken));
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

	private sealed record CreateFeatureRequest(string Title, string? Description, DateOnly? DiscordReleaseDate = null, bool IsActive = false, bool IsPublic = false, FeatureReferenceInput[]? References = null);
	private sealed record UpdateFeatureMetadataRequest(string Title, string? Description, DateOnly? DiscordReleaseDate, bool IsActive, bool IsPublic, FeatureReferenceInput[]? References = null, uint? Revision = null);
	private sealed record SetFeaturePublicRequest(bool IsPublic);
	private sealed record SetFeatureActiveRequest(bool IsActive);
}
