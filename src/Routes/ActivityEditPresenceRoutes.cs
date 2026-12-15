// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Routes;

internal static class ActivityEditPresenceRoutes
{
	internal static void Map(WebApplication app, Func<HttpContext, ActivityAuthService, Task<bool>> canViewUnpublished)
	{
		app.MapGet(ApiV1.Activity + "/trackers/{featureId:guid}/edit-presence", async (Guid featureId, Guid tab, HttpContext context,
			ActivityAuthService auth, ActivitySessionStore sessions, TrackerDbContext db, TrackerEditPresence presence, CancellationToken token) =>
		{
			if (tab == Guid.Empty)
				return Results.BadRequest();
			if (context.Items[typeof(ActivitySession)] is not ActivitySession
				{ Type: "Library Developer" or "Admin" or "Employee", Libraries.Length: > 0 } session)
				return Results.NoContent();

			return await OpenStreamAsync(context, featureId, null, tab, session, auth, sessions, db, presence, token);
		});

		app.MapGet(ApiV1.Activity + "/libraries/{libraryKey}/edit-presence", async (string libraryKey, Guid tab, HttpContext context,
			ActivityAuthService auth, ActivitySessionStore sessions, TrackerDbContext db, TrackerEditPresence presence, CancellationToken token) =>
		{
			if (tab == Guid.Empty)
				return Results.BadRequest();
			if (context.Items[typeof(ActivitySession)] is not ActivitySession
				{ Type: "Library Developer" or "Admin" or "Employee", Libraries: { Length: > 0 } assigned } session)
				return Results.NoContent();

			var own = await auth.ResolveTrackerLibrariesAsync(assigned, token);
			var ownedIds = own.Select(item => item.Id).ToArray();
			var libraryId = await db.Libraries.AsNoTracking().Where(item => item.Key == libraryKey && item.IsActive && ownedIds.Contains(item.Id))
				.Select(item => (Guid?)item.Id).SingleOrDefaultAsync(token);
			return libraryId.HasValue
				? await OpenStreamAsync(context, null, libraryId, tab, session, auth, sessions, db, presence, token)
				: Results.NoContent();
		});

		app.MapPut(ApiV1.Activity + "/implementations/{id:guid}/edit-presence", async (Guid id, PresenceRequest request, HttpContext context,
			ActivityAuthService auth, TrackerDbContext db, TrackerEditPresence presence, CancellationToken token) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			if (request.Tab == Guid.Empty || request.LeaseId == Guid.Empty)
				return Results.BadRequest();
			if (context.Items[typeof(ActivitySession)] is not ActivitySession
				{ Type: "Library Developer" or "Admin" or "Employee" } session)
				return Results.Json(new TrackerEditPresence.Claim("unavailable"));

			var includeUnpublished = await canViewUnpublished(context, auth);
			var library = await db.Implementations.AsNoTracking().Where(item => item.Id == id && item.Feature.IsActive
				&& (includeUnpublished || item.Feature.IsPublic) && item.Library.IsActive)
				.Select(item => (Guid?)item.LibraryId).SingleOrDefaultAsync(token);
			if (library is null)
				return Results.NotFound();
			var ownsLibrary = session.Libraries is { Length: > 0 } assigned && (await auth.ResolveTrackerLibrariesAsync(assigned, token)).Any(item => item.Id == library.Value);
			if (session.Type is "Library Developer" && !ownsLibrary)
				return Results.StatusCode(StatusCodes.Status403Forbidden);
			if (!request.Renew && !await auth.CanEditTrackerLibraryAsync(session, library.Value, token))
				return Results.StatusCode(StatusCodes.Status403Forbidden);

			var editor = new TrackerEditPresence.Editor(session.UserId.ToString(CultureInfo.InvariantCulture), session.Username,
				session.DisplayName, session.AvatarHash);
			var claim = await presence.ClaimAsync(id, request.Tab, request.LeaseId, editor, request.Renew, token);
			// Staff may edit libraries outside their own list without seeing editor identities or a row block.
			return Results.Json(claim.State == "busy" && !ownsLibrary ? new TrackerEditPresence.Claim("unavailable") : claim);
		});

		app.MapDelete(ApiV1.Activity + "/implementations/{id:guid}/edit-presence", async (Guid id, Guid tab, Guid leaseId, HttpContext context,
			TrackerEditPresence presence, CancellationToken token) =>
		{
			if (tab != Guid.Empty && leaseId != Guid.Empty && context.Items[typeof(ActivitySession)] is ActivitySession session)
				await presence.ReleaseAsync(id, session.UserId.ToString(CultureInfo.InvariantCulture), tab, leaseId, token);
			return Results.NoContent();
		});

		async Task<IResult> OpenStreamAsync(HttpContext context, Guid? featureId, Guid? libraryId, Guid tab, ActivitySession session,
			ActivityAuthService auth, ActivitySessionStore sessions, TrackerDbContext db, TrackerEditPresence presence, CancellationToken token)
		{
			context.Response.Headers.CacheControl = "no-store";
			context.Response.Headers["X-Accel-Buffering"] = "no";
			return Results.ServerSentEvents(ReadAsync(featureId, libraryId, tab, session.SessionId, await canViewUnpublished(context, auth), auth, sessions, db, presence, token));
		}
	}

	private static async IAsyncEnumerable<SseItem<IReadOnlyDictionary<Guid, TrackerEditPresence.Editor>>> ReadAsync(Guid? featureId, Guid? libraryId, Guid tab,
		string sessionId, bool includeUnpublished, ActivityAuthService auth, ActivitySessionStore sessions, TrackerDbContext db, TrackerEditPresence presence,
		[EnumeratorCancellation] CancellationToken token)
	{
		// Recheck private visibility periodically, not on every presence tick.
		var expires = DateTimeOffset.UtcNow.AddMinutes(2);
		var recheck = DateTimeOffset.UtcNow.AddSeconds(30);
		using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
		do
		{
			if (sessions.GetSession(sessionId) is not ActivitySession
				{ Type: "Library Developer" or "Admin" or "Employee", Libraries: { Length: > 0 } libraries } session)
				yield break;

			if (includeUnpublished && DateTimeOffset.UtcNow >= recheck)
			{
				includeUnpublished = await auth.CanViewUnpublishedTrackersAsync(session, token);
				recheck = DateTimeOffset.UtcNow.AddSeconds(30);
			}

			var own = await auth.ResolveTrackerLibrariesAsync(libraries, token);
			var libraryIds = own.Select(item => item.Id).ToArray();
			if (libraryId is { } selected && !libraryIds.Contains(selected))
				yield break;

			var query = db.Implementations.AsNoTracking().Where(item => item.Feature.IsActive
				&& (includeUnpublished || item.Feature.IsPublic) && item.Library.IsActive);
			query = libraryId is { } selectedLibrary
				? query.Where(item => item.LibraryId == selectedLibrary)
				: query.Where(item => item.FeatureId == featureId && libraryIds.Contains(item.LibraryId));
			var ids = await query.Select(item => item.Id).ToArrayAsync(token);
			var snapshot = ids.Length is 0
				? new Dictionary<Guid, TrackerEditPresence.Editor>()
				: await presence.ReadAsync(ids, session.UserId.ToString(CultureInfo.InvariantCulture), tab, token);
			yield return new(snapshot, "presence");
		} while (DateTimeOffset.UtcNow < expires && await timer.WaitForNextTickAsync(token));
	}

	internal sealed record PresenceRequest(Guid Tab, Guid LeaseId, bool Renew);
}
