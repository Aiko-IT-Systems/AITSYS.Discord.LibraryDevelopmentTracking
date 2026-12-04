// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using DisCatSharp;
using DisCatSharp.Entities;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

internal static class ActivityAdminCatalogRoutes
{
	internal static void Map(WebApplication app, DiscordClient discord, DiscordConfig config, bool designPreview,
		Func<HttpContext, ActivityAuthService, Task<bool>> authorize)
	{
		app.MapGet("/api/admin/tracker/libraries", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, string? search, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(await ActivityLibraryManagement.ReadAsync(db, search, token));
		});

		app.MapGet("/api/admin/tracker/libraries/{id:guid}/usage", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, Guid id, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			context.Response.Headers.CacheControl = "no-store";
			try
			{
				return Results.Json(await ActivityLibraryManagement.ReadUsageAsync(db, id, token));
			}
			catch (KeyNotFoundException ex)
			{
				return Results.NotFound(new { message = ex.Message });
			}
		});

		app.MapPost("/api/admin/tracker/libraries", async (HttpContext context, ActivityAuthService auth, TrackerService tracker,
			ActivityLibraryManagement.CreateRequest request, ILogger<TrackerService> logger, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			try
			{
				return Results.Json(await ActivityLibraryManagement.CreateAsync(tracker, request, checked((long)(session?.UserId ?? 0)),
					session?.Username ?? "Local development", designPreview, token), statusCode: StatusCodes.Status201Created);
			}
			catch (ArgumentException ex)
			{
				return Results.BadRequest(new { message = ex.Message });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
			catch (Exception ex) when (ex is not OperationCanceledException)
			{
				logger.LogError(ex, "Activity library creation failed.");
				return Results.Problem("Could not add that library. Verify the GitHub repository is accessible and try again.");
			}
		});

		app.MapPost("/api/admin/tracker/libraries/{id:guid}/archive", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			TrackerService tracker, Guid id, ActivityLibraryManagement.ArchiveRequest request, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			try
			{
				return Results.Json(await ActivityLibraryManagement.ArchiveAsync(db, tracker, id, request, checked((long)(session?.UserId ?? 0)),
					session?.Username ?? "Local development", token));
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
				return Results.Conflict(new { message = "Library settings or tracker usage changed. Open a fresh archive preview and try again." });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
		});
	}
}
