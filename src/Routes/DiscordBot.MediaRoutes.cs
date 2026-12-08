// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;
using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking;

public sealed partial class DiscordBot
{
	private const long FeatureMediaRequestBodyLimit = 501L * 1024 * 1024;

	private void MapActivityMediaRoutes()
	{
		this.WebApplication.MapPost(ApiV1.Admin + "/trackers/{featureId:guid}/media", async (
			HttpContext context,
			Guid featureId,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageTrackersAsync(context, auth))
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
		this.WebApplication.MapDelete(ApiV1.Admin + "/trackers/{featureId:guid}/media/{mediaId:guid}", async (
			HttpContext context,
			Guid featureId,
			Guid mediaId,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageTrackersAsync(context, auth))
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
		this.WebApplication.MapPut(ApiV1.Admin + "/trackers/{featureId:guid}/media/{mediaId:guid}/visibility", async (
			HttpContext context,
			Guid featureId,
			Guid mediaId,
			SetFeatureMediaPublicRequest payload,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) =>
		{
			if (!await CanManageTrackersAsync(context, auth))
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
		this.WebApplication.MapGet(ApiV1.Activity + "/trackers/{featureId:guid}/media/{mediaId:guid}", async (
			HttpContext context,
			Guid featureId,
			Guid mediaId,
			ActivityAuthService auth,
			TrackerService tracker,
			CancellationToken cancellationToken) =>
		{
			var media = await tracker.GetFeatureMediaAsync(featureId, mediaId, await CanViewUnpublishedActivityFeaturesAsync(context, auth), cancellationToken: cancellationToken);
			if (media is null && await CanViewDisabledTrackersAsync(context, auth))
			{
				context.Response.Headers.CacheControl = "no-store";
				media = await tracker.GetFeatureMediaAsync(featureId, mediaId, includeUnpublished: true, disabledOnly: true, cancellationToken: cancellationToken);
			}
			return media is null
				? Results.NotFound()
				: Results.File(media.Path, media.ContentType, enableRangeProcessing: media.ContentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase));
		});
		this.WebApplication.MapPost(ApiV1.Activity + "/trackers/{featureId:guid}/media/{mediaId:guid}/discord-attachment", async (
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

			var media = await tracker.GetFeatureMediaAsync(featureId, mediaId, await CanViewUnpublishedActivityFeaturesAsync(context, auth), cancellationToken: cancellationToken);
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
	}

	private void MapActivityShareRoutes()
	{
		this.WebApplication.MapPost(ApiV1.Activity + "/trackers/{featureId}/share-image", async (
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

			if (await tracker.GetFeatureAsync(featureId, await CanViewUnpublishedActivityFeaturesAsync(context, auth), cancellationToken) is null)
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
	}

	private static string SanitizeActivityFileName(string value)
		=> new([.. value.Where(character => char.IsLetterOrDigit(character) || character is '-' or '_')]);
}
