// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking;

public sealed partial class DiscordBot
{
	private void MapActivityNotionRoutes()
	{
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
	}

private sealed record UpdateLibraryRequest(string LibraryName, string Status, string? PrCommit, string? Version, string? Notes);
	private sealed record CreateNotionRequest(string Title, string Description, bool AutoEnable = true);
	private sealed record UpdateNotionMetadataRequest(string Title, string Description);
}
