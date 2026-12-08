// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;
using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using DisCatSharp;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Routes;

internal static class ActivityAdminCatalogRoutes
{
	internal static void Map(WebApplication app, DiscordClient discord, DiscordConfig config, bool designPreview,
		Func<HttpContext, ActivityAuthService, Task<bool>> authorize, Func<HttpContext, ActivityAuthService, Task<bool>> authorizeRead)
	{
		app.MapGet(ApiV1.Admin + "/libraries", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
			string? search, bool? active, CancellationToken token) =>
		{
			if (!await authorizeRead(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			context.Response.Headers.CacheControl = "no-store";
			return Results.Json(await ActivityLibraryManagement.ReadAsync(db, search, active, token));
		});

		app.MapGet(ApiV1.Admin + "/libraries/{id:guid}/usage", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db, Guid id, CancellationToken token) =>
		{
			if (!await authorizeRead(context, auth))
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

		app.MapPost(ApiV1.Admin + "/libraries", async (HttpContext context, ActivityAuthService auth, TrackerService tracker,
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
			catch (Exception ex) when (ex is not OperationCanceledException
				&& (ex is not DbUpdateException dbException || !DiscordBot.IsTrackerWriteConflict(dbException)))
			{
				logger.LogError(ex, "Activity library creation failed.");
				return Results.Problem("Could not add that library. Verify the GitHub repository is accessible and try again.");
			}
		});

		app.MapPut(ApiV1.Admin + "/libraries/{id:guid}", async (HttpContext context, ActivityAuthService auth, TrackerService tracker, TrackerDbContext db,
			Guid id, ActivityLibraryManagement.EditRequest request, CancellationToken token) =>
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			try
			{
				var roleMapping = await GuildRoleSettings.ReadLibraryRolesAsync(db, config, token);
				return Results.Json(await ActivityLibraryManagement.EditAsync(tracker, id, request, roleMapping,
					checked((long)(session?.UserId ?? 0)), session?.Username ?? "Local development", token));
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
				return Results.Conflict(new { message = "Library settings changed. Reload the library and try again." });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
		});

		app.MapPost(ApiV1.Admin + "/libraries/{id:guid}/archive", async (HttpContext context, ActivityAuthService auth, TrackerDbContext db,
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

		app.MapPost(ApiV1.Admin + "/libraries/{id:guid}/restore", (HttpContext context, ActivityAuthService auth,
			TrackerService tracker, Guid id, ActivityLibraryManagement.ArchiveRequest request, CancellationToken token) =>
			ChangeArchivedLibraryAsync(context, auth, tracker, id, request, delete: false, token));

		app.MapDelete(ApiV1.Admin + "/libraries/{id:guid}", (HttpContext context, ActivityAuthService auth,
			TrackerService tracker, Guid id, [FromBody] ActivityLibraryManagement.ArchiveRequest request, CancellationToken token) =>
			ChangeArchivedLibraryAsync(context, auth, tracker, id, request, delete: true, token));

		async Task<IResult> ChangeArchivedLibraryAsync(HttpContext context, ActivityAuthService auth, TrackerService tracker,
			Guid id, ActivityLibraryManagement.ArchiveRequest request, bool delete, CancellationToken token)
		{
			if (!await authorize(context, auth))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			var session = context.Items[typeof(ActivitySession)] as ActivitySession;
			try
			{
				return Results.Json(await ActivityLibraryManagement.ChangeArchivedAsync(tracker, id, request, delete,
					checked((long)(session?.UserId ?? 0)), session?.Username ?? "Local development", token));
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
				return Results.Conflict(new { message = "Library settings or tracker usage changed. Open a fresh confirmation and try again." });
			}
			catch (InvalidOperationException ex)
			{
				return Results.Conflict(new { message = ex.Message });
			}
		}

		TestBotRegistryRoutes.Map(app, discord, config, designPreview, authorize, authorizeRead);
	}
}
