// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;
using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using DisCatSharp;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking;

public sealed partial class DiscordBot
{
	private void MapActivityImplementationRoutes()
	{
		this.WebApplication.MapGet(ApiV1.Activity + "/implementations/{implementationId:guid}/audit", async (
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
			if (!await tracker.IsImplementationVisibleAsync(implementationId, await CanViewUnpublishedActivityFeaturesAsync(context, auth), cancellationToken))
				return Results.NotFound(new { message = "The implementation was not found." });
			var library = await tracker.GetLibraryForImplementationAsync(implementationId, cancellationToken);
			if (library is null)
				return Results.NotFound(new { message = "The implementation was not found." });
			if (!localDev && !await auth.CanEditTrackerLibraryAsync(session!, library.Id, cancellationToken))
				return Results.Json(new { message = "You are not allowed to view this library's history." }, statusCode: StatusCodes.Status403Forbidden);

			var entries = await tracker.GetImplementationAuditAsync(implementationId, cancellationToken);
			return this._designPreview
				? Results.Json(entries)
				: Results.Json(entries.Select(entry => ulong.TryParse(entry.ActorDiscordUserId, out var actorId)
					&& discordClient.TryGetUser(actorId, out var actor, fetch: false)
					? (entry with { ActorAvatarUrl = actor.AvatarUrl })
					: entry));
		});

		this.WebApplication.MapPost(ApiV1.Activity + "/implementations/{implementationId:guid}/manual", async (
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
				if (!await tracker.IsImplementationVisibleAsync(implementationId, await CanViewUnpublishedActivityFeaturesAsync(context, auth), cancellationToken))
					return Results.NotFound(new { message = "The implementation was not found." });
				var library = await tracker.GetLibraryForImplementationAsync(implementationId, cancellationToken);
				if (library is null)
					return Results.NotFound(new { message = "The implementation was not found." });
				if (!localDev && !await auth.CanEditTrackerLibraryAsync(session!, library.Id, cancellationToken))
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

		this.WebApplication.MapPut(ApiV1.Activity + "/implementations/{implementationId:guid}", async (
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
				if (!await tracker.IsImplementationVisibleAsync(implementationId, await CanViewUnpublishedActivityFeaturesAsync(context, auth), cancellationToken))
					return Results.NotFound(new { message = "The implementation was not found." });
				var library = await tracker.GetLibraryForImplementationAsync(implementationId, cancellationToken);
				if (library is null)
					return Results.NotFound(new { message = "The implementation was not found." });
				if (!localDev && !await auth.CanEditTrackerLibraryAsync(session!, library.Id, cancellationToken))
					return Results.Json(new { message = "You are not allowed to edit this library." }, statusCode: StatusCodes.Status403Forbidden);

				await tracker.UpdateImplementationDetailsAsync(
					implementationId,
					payload.AutoTrack,
					status,
					payload.PullRequestUrl,
					payload.Version,
					payload.CommitUrl,
					payload.Notes,
					payload.ReleaseUrl,
					session is null ? null : checked((long)session.UserId),
					session?.Username ?? "Local Development",
					expectedImplementationVersion: payload.ImplementationRevision,
					expectedLibraryVersion: payload.LibraryRevision,
					cancellationToken: cancellationToken);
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

		this.WebApplication.MapPost(ApiV1.Activity + "/implementations/{implementationId:guid}/pull-request", async (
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
				if (!await tracker.IsImplementationVisibleAsync(implementationId, await CanViewUnpublishedActivityFeaturesAsync(context, auth), cancellationToken))
					return Results.NotFound(new { message = "The implementation was not found." });
				var library = await tracker.GetLibraryForImplementationAsync(implementationId, cancellationToken);
				if (library is null)
					return Results.NotFound(new { message = "The implementation was not found." });
				if (!localDev && !await auth.CanEditTrackerLibraryAsync(session!, library.Id, cancellationToken))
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

		this.WebApplication.MapPost(ApiV1.Activity + "/implementations/{implementationId:guid}/release", async (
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
				if (!await tracker.IsImplementationVisibleAsync(implementationId, await CanViewUnpublishedActivityFeaturesAsync(context, auth), cancellationToken))
					return Results.NotFound(new { message = "The implementation was not found." });
				var library = await tracker.GetLibraryForImplementationAsync(implementationId, cancellationToken);
				if (library is null)
					return Results.NotFound(new { message = "The implementation was not found." });
				if (!localDev && !await auth.CanEditTrackerLibraryAsync(session!, library.Id, cancellationToken))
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
	}

	private sealed record SetManualImplementationRequest(string Status, string? Version, string? CommitUrl);
	private sealed record UpdateImplementationDetailsRequest(bool AutoTrack, string? Status, string? PullRequestUrl, string? Version, string? CommitUrl, string? Notes, string? ReleaseUrl, uint? ImplementationRevision, uint? LibraryRevision);
	private sealed record AddPullRequestRequest(string Url);
	private sealed record RecordReleaseRequest(string Version, string? ReleaseUrl);
}
