// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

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
		MapTrackerLifecycleRoutes(this.WebApplication);
		MapLibraryMetadataRoutes(this.WebApplication, config.DiscordConfig, CanEditLibraryMetadataAsync);
		ActivityLibraryTeamRoutes.Map(this.WebApplication, this.DiscordClient, config.DiscordConfig);
		ActivityEditPresenceRoutes.Map(this.WebApplication, CanViewUnpublishedActivityFeaturesAsync);
		ActivityDocsRoutes.Map(this.WebApplication, CanReadActivityDocsAsync, CanReadTrackerAdminAsync, CanManageTrackersAsync);

		this.WebApplication.MapGet(ApiV1.Activity + "/tracker-events", (HttpContext context, ActivityAuthService auth, ActivitySessionStore sessions, TrackerUpdates updates, CancellationToken cancellationToken) =>
		{
			var localDev = auth.IsLocalDevAllowed(context.Request);
			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			if (!localDev && session is null)
				return Results.Unauthorized();

			context.Response.Headers["X-Accel-Buffering"] = "no";
			return Results.ServerSentEvents(updates.ReadAsync(() => localDev || sessions.GetSession(session?.SessionId) is not null, cancellationToken));
		});

		this.WebApplication.MapGet(ApiV1.Activity + "/pending-work", async (HttpContext context, ActivityAuthService auth, TrackerService tracker, CancellationToken cancellationToken) =>
		{
			if (auth.IsLocalDevAllowed(context.Request))
				return Results.Json(new Dictionary<string, string[]>());
			if (context.Items[typeof(ActivitySession)] is not ActivitySession session)
				return Results.Json(new { message = "Authentication required." }, statusCode: StatusCodes.Status401Unauthorized);

			var authorization = await auth.RefreshLibraryRolesAsync(session, cancellationToken);
			return !string.Equals(authorization.Type, "Library Developer", StringComparison.Ordinal)
				|| await auth.ResolveLibraryNamesAsync(authorization.Libraries, cancellationToken) is not { Length: > 0 } libraries
				? Results.Json(new Dictionary<string, string[]>())
				: Results.Json(await tracker.GetPendingWorkAsync(libraries, await CanViewUnpublishedActivityFeaturesAsync(context, auth), cancellationToken));
		});

		this.WebApplication.MapPost(ApiV1.Admin + "/trackers", async (
			HttpContext context,
			CreateFeatureRequest payload,
			ActivityAuthService auth,
			TrackerService tracker,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageTrackersAsync(context, auth))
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

		ActivityGuildSettingsRoutes.Map(this.WebApplication, this.DiscordClient, config.DiscordConfig, this._designPreview, CanManageTrackersAsync, CanReadTrackerAdminAsync);
		ActivityAdminCatalogRoutes.Map(this.WebApplication, this.DiscordClient, config.DiscordConfig, this._designPreview, CanManageTrackersAsync, CanReadTrackerAdminAsync);
		ActivityTestBotSelfService.Map(this.WebApplication, this.DiscordClient, config.DiscordConfig, this._designPreview, CanManageTrackersAsync, CanReadTrackerAdminAsync);
		TestingAppChannelRoutes.Map(this.WebApplication, this.DiscordClient, config.DiscordConfig, this._designPreview);

		this.WebApplication.MapGet(ApiV1.Admin + "/system/github-sync", async (
			HttpContext context,
			ActivityAuthService auth,
			TrackerDbContext db,
			GitHubPullRequestClient gitHub,
			string? search,
			CancellationToken cancellationToken) =>
		{
			if (!await CanReadTrackerAdminAsync(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(await GitHubSyncOverview.ReadAsync(db, this._designPreview, gitHub.IsConfigured, Configuration.TrackerConfig.GitHubPollIntervalSeconds, search, cancellationToken));
		});

		this.WebApplication.MapGet(ApiV1.Admin + "/system/health", async (
			HttpContext context,
			ActivityAuthService auth,
			ActivitySystemHealth health,
			CancellationToken cancellationToken) =>
		{
			if (!await CanReadTrackerAdminAsync(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(await health.SampleAsync(cancellationToken));
		});

		this.WebApplication.MapGet(ApiV1.Admin + "/trackers", async (
			HttpContext context,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) => !await CanReadTrackerAdminAsync(context, auth)
				? Results.Json(new { message = "Feature access settings are limited to the bot administrator and Discord staff." }, statusCode: StatusCodes.Status403Forbidden)
				: Results.Json(await tracker.GetFeatureVisibilityAsync(cancellationToken)));

		this.WebApplication.MapPut(ApiV1.Admin + "/trackers/{featureId:guid}", async (
			HttpContext context,
			Guid featureId,
			UpdateFeatureMetadataRequest payload,
			ActivityAuthService auth,
			TrackerService tracker,
			ILogger<DiscordBot> logger,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageTrackersAsync(context, auth))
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
		this.WebApplication.MapPut(ApiV1.Admin + "/trackers/{featureId:guid}/visibility", async (
			HttpContext context,
			Guid featureId,
			SetFeaturePublicRequest payload,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageTrackersAsync(context, auth))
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

		this.WebApplication.MapPut(ApiV1.Admin + "/trackers/{featureId:guid}/availability", async (
			HttpContext context,
			Guid featureId,
			SetFeatureActiveRequest payload,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageTrackersAsync(context, auth))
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

	private static async Task<bool> CanEditLibraryMetadataAsync(HttpContext context, ActivityAuthService auth, Guid id, CancellationToken token)
		=> auth.IsLocalDevAllowed(context.Request)
			|| (context.Items[typeof(ActivitySession)] is ActivitySession session
				&& await auth.CanEditTrackerLibraryAsync(session, id, token));

	internal static void MapLibraryMetadataRoutes(WebApplication app, DiscordConfig config,
		Func<HttpContext, ActivityAuthService, Guid, CancellationToken, Task<bool>> authorize)
	{
		app.MapPut(ApiV1.Activity + "/libraries/{id:guid}/metadata", async (HttpContext context, ActivityAuthService auth,
			TrackerService tracker, TrackerDbContext db, Guid id, ActivityLibraryManagement.EditRequest request, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "private, no-store";
			if (!await authorize(context, auth, id, token))
				return Results.Json(new { message = "You can only edit a library assigned to you." }, statusCode: StatusCodes.Status403Forbidden);

			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			try
			{
				if (request.Name?.Any(char.IsControl) == true || request.Language?.Any(char.IsControl) == true)
					return Results.BadRequest(new { message = "Library name and language must be single-line text." });
				var roleMapping = await GuildRoleSettings.ReadLibraryRolesAsync(db, config, token);
				return Results.Json(await ActivityLibraryManagement.EditAsync(tracker, id, request, roleMapping,
					checked((long)(session?.UserId ?? 0)), session?.Username ?? "Local development", token, requireActive: true));
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
			catch (DbUpdateConcurrencyException)
			{
				return Results.Conflict(new { message = "Library settings changed. Close this dialog and reopen it before editing." });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
		});
	}

	internal static void MapTrackerLifecycleRoutes(WebApplication app)
	{
		app.MapGet(ApiV1.Activity + "/trackers", async (HttpContext context, ActivityAuthService auth, TrackerService tracker, CancellationToken cancellationToken) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(await tracker.GetFeaturesAsync(await CanViewUnpublishedActivityFeaturesAsync(context, auth), includeDisabled: await CanViewDisabledTrackersAsync(context, auth),
				cancellationToken: cancellationToken));
		});

		app.MapGet(ApiV1.Activity + "/library-feature-listings", async (HttpContext context, ActivityAuthService auth, TrackerService tracker, CancellationToken cancellationToken) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(await tracker.GetLibraryFeatureListingsAsync(await CanViewUnpublishedActivityFeaturesAsync(context, auth), cancellationToken));
		});

		app.MapGet(ApiV1.Activity + "/trackers/{featureKey}", async (HttpContext context, ActivityAuthService auth, string featureKey, TrackerService tracker, CancellationToken cancellationToken) =>
		{
			var feature = await tracker.GetFeatureAsync(featureKey, await CanViewUnpublishedActivityFeaturesAsync(context, auth), cancellationToken);
			if (feature is null && await CanViewDisabledTrackersAsync(context, auth))
			{
				context.Response.Headers.CacheControl = "no-store";
				feature = await tracker.GetDisabledFeatureAsync(featureKey, cancellationToken);
			}
			return feature is null ? Results.NotFound(new { message = "The requested feature was not found." }) : Results.Json(feature);
		});

		app.MapDelete(ApiV1.Admin + "/trackers/{featureId:guid}", async (
			HttpContext context, Guid featureId, uint? revision, ActivityAuthService auth, TrackerService tracker, CancellationToken cancellationToken) =>
		{
			if (!await CanManageTrackersAsync(context, auth))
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
