// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using Microsoft.EntityFrameworkCore;

internal static class LibraryLifecycleHttpSmoke
{
	internal static async Task VerifyAsync(HttpClient client, TrackerDbContext db, TrackerService tracker, CancellationToken token)
	{
		var existingFeature = new TrackedFeature { Key = "library-lifecycle-existing", Title = "Existing tracker", IsPublic = true };
		var library = new TrackedLibrary { Key = "library-lifecycle-fixture", Name = "Library lifecycle fixture", Language = "C#" };
		var implementation = new FeatureImplementation { Feature = existingFeature, Library = library, Status = ImplementationStatus.Released };
		implementation.PullRequest = new() { RepositoryOwner = "TestOrg", RepositoryName = "Lifecycle", Number = 1, Url = "https://github.com/TestOrg/Lifecycle/pull/1" };
		implementation.Releases.Add(new() { Version = "2.0" });
		implementation.StatusEvents.Add(new() { Source = "smoke", NewStatus = ImplementationStatus.Released });
		implementation.AuditEntries.Add(new() { Source = "smoke", EventType = "seed", Summary = "Saved history" });
		var activeLibrary = new TrackedLibrary { Key = "library-lifecycle-stays-active", Name = "Active library", Language = "Rust" };
		db.Implementations.AddRange(implementation, new FeatureImplementation { Feature = existingFeature, Library = activeLibrary, Status = ImplementationStatus.InProgress });
		var bot = new BotRegistryEntry
		{
			GuildId = "123456789012345678", BotId = "123456789012345679",
			MaintainerIds = ["123456789012345680"], LibraryId = library.Id, UpdatedAt = DateTimeOffset.UtcNow
		};
		db.Set<BotRegistryEntry>().Add(bot);
		await db.SaveChangesAsync(token);

		async Task VerifyTrackerAsync(bool showLifecycleLibrary)
		{
			foreach (var includeUnpublished in new[] { false, true })
			{
				var summary = (await tracker.GetFeaturesAsync(includeUnpublished, cancellationToken: token)).Single(item => item.Id == existingFeature.Id);
				var details = await tracker.GetFeatureAsync(existingFeature.Key, includeUnpublished, token);
				Expect(summary is { IncompleteCount: 1 } && summary.ReleasedCount == (showLifecycleLibrary ? 1 : 0),
					"tracker summary counts only active libraries");
				Expect(details is not null && details.Libraries.Any(item => item.LibraryKey == activeLibrary.Key)
					&& details.Libraries.Any(item => item.LibraryKey == library.Key) == showLifecycleLibrary
					&& details.StatusCounts.Single(item => item.Name == "Released").Count == (showLifecycleLibrary ? 1 : 0)
					&& details.LanguageBreakdown.Count == (showLifecycleLibrary ? 2 : 1)
					&& details.LanguageBreakdown.Any(item => item.Language == "Rust"),
					"tracker details and charts only include active libraries");
			}
		}

		await VerifyTrackerAsync(true);
		var path = $"/api/v1/admin/libraries/{library.Id:D}";
		var active = await ReadPreviewAsync(client, path, token);
		await EditAsync(client, path, "Unauthorized rename", "Go", null, active.Version, HttpStatusCode.Forbidden, token, restricted: true);
		await EditAsync(client, path, "Renamed fixture", "Go", "https://example.com/a/b", active.Version, HttpStatusCode.BadRequest, token);
		await EditAsync(client, path, "Renamed fixture", "Go", "https://github.com/TestOrg/TrackerLib", active.Version, HttpStatusCode.Conflict, token);
		await EditAsync(client, path, "Renamed fixture", "Go", "https://github.com/TestOrg/repo.git", active.Version, HttpStatusCode.OK, token);
		var edited = await ReadPreviewAsync(client, path, token);
		Expect(edited.Version != active.Version && await db.Libraries.AsNoTracking().AnyAsync(item => item.Id == library.Id
			&& item.Key == "library-lifecycle-fixture" && item.Name == "Renamed fixture" && item.Language == "Go"
			&& item.RepositoryUrl == "https://github.com/TestOrg/repo" && item.DiscordRoleId == "123456789012345681", token),
			"edit applies metadata, updates the revision, and preserves library key and role binding");
		Expect(await db.AuditEntries.CountAsync(item => item.ImplementationId == implementation.Id && (item.EventType == "library-name-updated"
			|| item.EventType == "library-language-updated" || item.EventType == "library-repository-updated"), token) == 3,
			"the three changed metadata fields are audited without replacing history");
		await EditAsync(client, path, "Stale edit", "Go", null, active.Version, HttpStatusCode.Conflict, token);
		await EditAsync(client, path, "Renamed fixture", "Go", null, edited.Version, HttpStatusCode.OK, token);
		Expect(await db.Libraries.AsNoTracking().AnyAsync(item => item.Id == library.Id && item.RepositoryUrl == null, token),
			"an authorized edit can clear the library repository");
		active = await ReadPreviewAsync(client, path, token);
		await ChangeAsync(client, HttpMethod.Delete, path, active, HttpStatusCode.Conflict, token);
		await ChangeAsync(client, HttpMethod.Post, path + "/archive", active, HttpStatusCode.OK, token);
		var archived = await ReadPreviewAsync(client, path, token);
		Expect(!archived.Active, "archive preserves a restorable library");
		await VerifyTrackerAsync(false);
		await VerifyCatalogFilterAsync(client, db, library.Id, token);

		var newFeature = new TrackedFeature { Key = "library-lifecycle-new", Title = "Added while archived" };
		db.Features.Add(newFeature);
		await db.SaveChangesAsync(token);
		await ChangeAsync(client, HttpMethod.Post, path + "/restore", archived, HttpStatusCode.Forbidden, token, restricted: true);
		await ChangeAsync(client, HttpMethod.Post, path + "/restore", archived with { Version = archived.Version + 1 }, HttpStatusCode.Conflict, token);
		await ChangeAsync(client, HttpMethod.Post, path + "/restore", archived, HttpStatusCode.OK, token);
		var restored = await ReadPreviewAsync(client, path, token);
		Expect(restored.Active && restored.Tracked > archived.Tracked, "restore fills missing tracker entries");
		await VerifyTrackerAsync(true);
		Expect(await db.Implementations.AsNoTracking().AnyAsync(item => item.Id == implementation.Id && item.Status == ImplementationStatus.Released, token)
			&& await db.Releases.AnyAsync(item => item.ImplementationId == implementation.Id, token)
			&& await db.AuditEntries.AnyAsync(item => item.ImplementationId == implementation.Id && item.Summary == "Saved history", token)
			&& await db.Implementations.AnyAsync(item => item.LibraryId == library.Id && item.FeatureId == newFeature.Id && item.Status == ImplementationStatus.NotStarted, token),
			"existing progress and history stay; added tracker starts Not Started");

		await ChangeAsync(client, HttpMethod.Post, path + "/archive", restored, HttpStatusCode.OK, token);
		var delete = await ReadPreviewAsync(client, path, token);
		await ChangeAsync(client, HttpMethod.Delete, path, delete, HttpStatusCode.Forbidden, token, restricted: true);
		await ChangeAsync(client, HttpMethod.Delete, path, delete with { Tracked = delete.Tracked + 1 }, HttpStatusCode.Conflict, token);
		await ChangeAsync(client, HttpMethod.Delete, path, delete, HttpStatusCode.OK, token);
		Expect(!await db.Libraries.AnyAsync(item => item.Id == library.Id, token)
			&& !await db.Implementations.AnyAsync(item => item.LibraryId == library.Id, token)
			&& !await db.PullRequests.AnyAsync(item => item.ImplementationId == implementation.Id, token)
			&& !await db.Releases.AnyAsync(item => item.ImplementationId == implementation.Id, token)
			&& !await db.StatusEvents.AnyAsync(item => item.ImplementationId == implementation.Id, token)
			&& !await db.AuditEntries.AnyAsync(item => item.ImplementationId == implementation.Id, token)
			&& await db.Features.CountAsync(item => item.Id == existingFeature.Id || item.Id == newFeature.Id, token) is 2
			&& await db.Set<BotRegistryEntry>().AnyAsync(item => item.BotId == bot.BotId && item.LibraryId == null, token),
			"delete removes library-owned data without deleting trackers or registered bots");
		Console.WriteLine("Passed: archived library restore and permanent deletion, including revision checks, history, and registry links.");
	}

	private static async Task VerifyCatalogFilterAsync(HttpClient client, TrackerDbContext db, Guid archivedId, CancellationToken token)
	{
		var active = Enumerable.Range(0, 101).Select(index => new TrackedLibrary
		{
			Key = $"catalog-filter-{index}", Name = $"Renamed fixture active {index}", Language = "Go"
		}).ToArray();
		db.Libraries.AddRange(active);
		await db.SaveChangesAsync(token);
		const string path = "/api/v1/admin/libraries?search=Renamed%20fixture";
		var unfiltered = await client.GetFromJsonAsync<JsonElement>(path, token);
		var activeOnly = await client.GetFromJsonAsync<JsonElement>(path + "&active=true", token);
		var archiveOnly = await client.GetFromJsonAsync<JsonElement>(path + "&active=false", token);
		Expect(unfiltered.GetProperty("truncated").GetBoolean() && unfiltered.GetProperty("libraries").GetArrayLength() is 100,
			"the original catalog response is retained when active is omitted");
		Expect(activeOnly.GetProperty("truncated").GetBoolean() && activeOnly.GetProperty("libraries").GetArrayLength() is 100
			&& activeOnly.GetProperty("libraries").EnumerateArray().All(item => item.GetProperty("isActive").GetBoolean()),
			"active search returns only active matches");
		Expect(!archiveOnly.GetProperty("truncated").GetBoolean() && archiveOnly.GetProperty("libraries").GetArrayLength() is 1
			&& archiveOnly.GetProperty("libraries")[0].GetProperty("id").GetGuid() == archivedId,
			"archive search finds archived matches before applying the 100-result limit");
		db.Libraries.RemoveRange(active);
		await db.SaveChangesAsync(token);
		Console.WriteLine("Passed: library status and search are applied before the catalog result limit.");
	}

	private static async Task<Preview> ReadPreviewAsync(HttpClient client, string path, CancellationToken token)
	{
		var body = await client.GetFromJsonAsync<JsonElement>(path + "/usage", token);
		var library = body.GetProperty("library");
		return new(library.GetProperty("version").GetUInt32(), library.GetProperty("trackedFeatureCount").GetInt32(),
			library.GetProperty("activeFeatureCount").GetInt32(), library.GetProperty("isActive").GetBoolean());
	}

	private static async Task ChangeAsync(HttpClient client, HttpMethod method, string path, Preview preview, HttpStatusCode expected,
		CancellationToken token, bool restricted = false)
	{
		using var request = new HttpRequestMessage(method, path)
		{
			Content = JsonContent.Create(new { expectedVersion = preview.Version, expectedTrackedFeatureCount = preview.Tracked, expectedActiveFeatureCount = preview.ActiveTrackers })
		};
		if (restricted) request.Headers.Host = "tracker-smoke.invalid";
		using var response = await client.SendAsync(request, token);
		Expect(response.StatusCode == expected, $"{method} {path}: expected {(int)expected}, got {(int)response.StatusCode}");
	}

	private static async Task EditAsync(HttpClient client, string path, string name, string language, string? repositoryUrl,
		uint expectedVersion, HttpStatusCode expected, CancellationToken token, bool restricted = false)
	{
		using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(new { name, language, repositoryUrl, expectedVersion }) };
		if (restricted) request.Headers.Host = "tracker-smoke.invalid";
		using var response = await client.SendAsync(request, token);
		Expect(response.StatusCode == expected, $"PUT {path}: expected {(int)expected}, got {(int)response.StatusCode}.");
	}

	private static void Expect(bool condition, string message)
	{
		if (!condition) throw new InvalidOperationException($"Failed: {message}.");
	}

	private sealed record Preview(uint Version, int Tracked, int ActiveTrackers, bool Active);
}
