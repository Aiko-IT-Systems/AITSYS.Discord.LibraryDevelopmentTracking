// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using Microsoft.EntityFrameworkCore;

internal static class TrackerLifecycleHttpSmoke
{
	internal static async Task VerifyAsync(HttpClient client, TrackerDbContext db, MediaFixture mediaFixture, CancellationToken token)
	{
		var importedId = Guid.NewGuid();
		var feature = new TrackedFeature
		{
			Id = importedId,
			Key = "disabled-fixture",
			Title = "Disabled fixture",
			Description = "Keep this detail.",
			ExternalReference = importedId.ToString("D"),
			IsActive = false,
			IsPublic = true
		};
		var mediaKey = await mediaFixture.CreateFileAsync(token);
		feature.References.Add(new() { Kind = FeatureReferenceKind.DocumentationPullRequest, Url = "https://github.com/TestOrg/LifecycleFixture/pull/42" });
		feature.Media.Add(new() { StorageKey = mediaKey, ContentType = "image/png", Description = "Fixture" });
		var library = new TrackedLibrary { Key = "lifecycle-fixture", Name = "Lifecycle fixture", Language = "C#", RepositoryUrl = "https://github.com/TestOrg/LifecycleFixture" };
		var implementation = new FeatureImplementation { Feature = feature, Library = library };
		implementation.PullRequest = new() { RepositoryOwner = "TestOrg", RepositoryName = "LifecycleFixture", Number = 42, Url = "https://github.com/TestOrg/LifecycleFixture/pull/42" };
		implementation.Releases.Add(new() { Version = "1.0" });
		implementation.StatusEvents.Add(new() { Source = "smoke", NewStatus = ImplementationStatus.NotStarted });
		implementation.AuditEntries.Add(new() { Source = "smoke", EventType = "created", Summary = "Fixture" });
		db.Implementations.Add(implementation);
		await db.SaveChangesAsync(token);
		var revision = feature.Version;
		var path = $"/api/v1/activity/trackers/{feature.Id:D}";
		var delete = $"/api/v1/admin/trackers/{feature.Id:D}";
		const string list = "/api/v1/activity/trackers";

		await VerifyLibraryListingsAsync(client, db, implementation, token);
		await VerifyLibraryMetadataAsync(client, db, token);
		var adminList = await client.GetFromJsonAsync<JsonElement>(list, token);
		Expect(adminList.EnumerateArray().Any(item => item.GetProperty("id").GetGuid() == importedId
			&& item.GetProperty("customId").GetString() == $"feature-{importedId:N}" && !item.GetProperty("isActive").GetBoolean()),
			"admin sees the migrated tracker with its original Activity ID");
		var details = await client.GetFromJsonAsync<JsonElement>(path, token);
		var bySlug = await client.GetFromJsonAsync<JsonElement>($"/api/v1/activity/trackers/{feature.Key}", token);
		Expect(bySlug.GetProperty("id").GetGuid() == importedId, "migrated tracker resolves by its slug as well as its UUID");
		Expect(details.GetProperty("description").GetString() == feature.Description
			&& !details.GetProperty("isActive").GetBoolean()
			&& details.GetProperty("publicPageUrl").ValueKind is JsonValueKind.Null
			&& details.GetProperty("references").GetArrayLength() is 1
			&& details.GetProperty("media").GetArrayLength() is 1
			&& details.GetProperty("libraries").GetArrayLength() is 0
			&& details.GetProperty("statusCounts").GetArrayLength() is 0,
			"admin sees metadata only for the disabled tracker");
		using (var response = await SendRestrictedAsync(client, HttpMethod.Get, list, token))
		{
			var readerList = await response.Content.ReadFromJsonAsync<JsonElement>(token);
			Expect(response.IsSuccessStatusCode && readerList.EnumerateArray().All(item => item.GetProperty("id").GetGuid() != feature.Id),
				"non-admin picker excludes disabled trackers after the admin list is cached");
		}
		using (var response = await SendRestrictedAsync(client, HttpMethod.Get, path, token))
			Expect(response.StatusCode is HttpStatusCode.NotFound, "non-admin cannot open disabled details");
		using (var response = await SendRestrictedAsync(client, HttpMethod.Delete, $"{delete}?revision={revision}", token))
			Expect(response.StatusCode is HttpStatusCode.Forbidden, "non-admin cannot delete");
		using (var response = await client.DeleteAsync(delete, token))
			Expect(response.StatusCode is HttpStatusCode.BadRequest, "deletion needs a confirmation revision");
		using (var response = await client.DeleteAsync($"{delete}?revision={revision + 1}", token))
			Expect(response.StatusCode is HttpStatusCode.Conflict && mediaFixture.Store.GetPath(mediaKey) is not null,
				"stale confirmation leaves the tracker and its file alone");
		using (var response = await client.DeleteAsync($"{delete}?revision={revision}", token))
		{
			var result = await response.Content.ReadFromJsonAsync<JsonElement>(token);
			Expect(response.IsSuccessStatusCode && result.GetProperty("attachmentCleanupFailures").GetInt32() is 0,
				"confirmed deletion reports successful attachment cleanup");
		}
		Expect(!await db.Features.AnyAsync(item => item.Id == feature.Id, token)
			&& !await db.FeatureReferences.AnyAsync(item => item.FeatureId == feature.Id, token)
			&& !await db.FeatureMedia.AnyAsync(item => item.FeatureId == feature.Id, token)
			&& !await db.Implementations.AnyAsync(item => item.FeatureId == feature.Id, token)
			&& !await db.PullRequests.AnyAsync(item => item.ImplementationId == implementation.Id, token)
			&& !await db.Releases.AnyAsync(item => item.ImplementationId == implementation.Id, token)
			&& !await db.StatusEvents.AnyAsync(item => item.ImplementationId == implementation.Id, token)
			&& !await db.AuditEntries.AnyAsync(item => item.ImplementationId == implementation.Id, token)
			&& await db.Libraries.AnyAsync(item => item.Id == library.Id, token)
			&& mediaFixture.Store.GetPath(mediaKey) is null,
			"deletion cascades through tracker records and removes its file but keeps the catalog library");
		using (var response = await client.GetAsync(path, token))
			Expect(response.StatusCode is HttpStatusCode.NotFound, "deleted details are not served from cache");
		Console.WriteLine("Passed: restricted disabled details and revision-gated tracker deletion, including associated rows and media.");
	}

	private static async Task VerifyLibraryListingsAsync(HttpClient client, TrackerDbContext db, FeatureImplementation disabled, CancellationToken token)
	{
		const string url = "https://github.com/TestOrg/LifecycleFixture/pull/42";
		const string commit = "https://github.com/TestOrg/LifecycleFixture/commit/abcdef012345";
		const string path = "/api/v1/activity/library-feature-listings";
		var published = new TrackedFeature { Key = "library-listings-public", Title = "Public listing", IsPublic = true };
		var unpublished = new TrackedFeature { Key = "library-listings-private", Title = "Private listing", IsPublic = false };
		var archived = new TrackedLibrary { Key = "library-listings-archived", Name = "Archived fixture", Language = "C#", IsActive = false };
		var empty = new TrackedLibrary { Key = "library-listings-empty", Name = "Active library without visible rows", Language = "C#" };
		db.Libraries.Add(empty);
		const string note = "Only fetch this note when opened.";
		var open = new FeatureImplementation { Feature = published, Library = disabled.Library, Status = ImplementationStatus.InReview, Notes = note };
		open.PullRequest = new() { RepositoryOwner = "TestOrg", RepositoryName = "LifecycleFixture", Number = 42, Url = url };
		var commitOnly = new TrackedFeature { Key = "library-listings-commit", Title = "Commit-only listing", IsPublic = true };
		db.Implementations.AddRange(open,
			new FeatureImplementation { Feature = commitOnly, Library = disabled.Library, ReferenceUrl = commit },
			new FeatureImplementation { Feature = unpublished, Library = disabled.Library },
			new FeatureImplementation { Feature = published, Library = archived });
		await db.SaveChangesAsync(token);

		using var adminResponse = await client.GetAsync(path, token);
		adminResponse.EnsureSuccessStatusCode();
		var adminListings = await adminResponse.Content.ReadFromJsonAsync<LibraryListingsDto>(token) ?? throw new InvalidOperationException("Missing library listings response.");
		var adminRows = adminListings.Rows;
		Expect(adminListings.Libraries.Any(item => item.Key == empty.Key) && adminListings.Libraries.All(item => item.Key != archived.Key)
			&& adminRows.All(item => item.LibraryKey != empty.Key), "picker uses the active catalog, including libraries without rows");
		var entry = adminRows.Single(item => item.LibraryId == disabled.Library.Id && item.FeatureId == published.Id);
		Expect(adminResponse.Headers.CacheControl?.NoStore == true && entry.PullRequestUrl == url && entry.PullRequestNumber == 42 && entry.Status == "In Review"
			&& entry.LibraryKey == disabled.Library.Key && entry.RepositoryUrl == disabled.Library.RepositoryUrl
			&& entry.ImplementationId == open.Id && entry.HasNote && !(await adminResponse.Content.ReadAsStringAsync(token)).Contains(note, StringComparison.Ordinal),
			"projected listing returns the implementation ID and note availability, not note text");
		Expect(adminRows.Any(item => item.FeatureId == unpublished.Id)
			&& adminRows.All(item => item.FeatureId != disabled.Feature.Id && item.LibraryId != archived.Id),
			"privileged listing includes unpublished but excludes disabled and archived entries");

		Expect(adminRows.Single(item => item.FeatureId == commitOnly.Id) is { PullRequestUrl: null, CommitUrl: commit, HasNote: false }, "commit-only implementations include their reference");

		using var readerResponse = await SendRestrictedAsync(client, HttpMethod.Get, path, token);
		readerResponse.EnsureSuccessStatusCode();
		var readerListings = await readerResponse.Content.ReadFromJsonAsync<LibraryListingsDto>(token) ?? throw new InvalidOperationException("Missing library listings response.");
		var readerRows = readerListings.Rows;
		Expect(readerListings.Libraries.Any(item => item.Key == empty.Key), "the public picker also uses the active catalog");
		Expect(readerRows.Any(item => item.FeatureId == published.Id)
			&& readerRows.All(item => item.FeatureId != unpublished.Id && item.FeatureId != disabled.Feature.Id && item.LibraryId != archived.Id),
			"restricted listing does not expose unpublished, disabled, or archived entries");
		db.Features.RemoveRange(published, unpublished, commitOnly);
		db.Libraries.RemoveRange(archived, empty);
		await db.SaveChangesAsync(token);
		Console.WriteLine("Passed: library listings permissions and pull-request projection.");
	}

	private static async Task VerifyLibraryMetadataAsync(HttpClient client, TrackerDbContext db, CancellationToken token)
	{
		var own = new TrackedLibrary { Key = "metadata-own", Name = "Own library fixture", Language = "Rust" };
		var other = new TrackedLibrary { Key = "metadata-other", Name = "Other library fixture", Language = "C#" };
		var archived = new TrackedLibrary { Key = "metadata-archived", Name = "Archived metadata fixture", Language = "Java", IsActive = false };
		db.Libraries.AddRange(own, other, archived);
		await db.SaveChangesAsync(token);

		async Task<HttpResponseMessage> PutAsync(TrackedLibrary target, Guid assignedId, uint version, string url, bool signedIn = true)
		{
			using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/activity/libraries/{target.Id:D}/metadata")
			{
				Content = JsonContent.Create(new { name = "Renamed library fixture", language = "TypeScript", repositoryUrl = url, expectedVersion = version })
			};
			if (signedIn)
				request.Headers.Add("X-Smoke-User", "123456789012345690");
			request.Headers.Add("X-Smoke-Assigned-Library", assignedId.ToString("D"));
			return await client.SendAsync(request, token);
		}

		const string url = "https://github.com/TestOrg/LibraryMetadataFixture";
		using (var anonymous = await PutAsync(own, own.Id, own.Version, url, false))
			Expect(anonymous.StatusCode == HttpStatusCode.Forbidden, "metadata rejects unauthenticated writers");
		using (var forbidden = await PutAsync(other, own.Id, other.Version, url))
			Expect(forbidden.StatusCode == HttpStatusCode.Forbidden, "metadata rejects a different library");
		using (var invalid = await PutAsync(own, own.Id, own.Version, "https://example.com/not-github"))
			Expect(invalid.StatusCode == HttpStatusCode.BadRequest, "metadata validates the GitHub repository");
		using (var inactive = await PutAsync(archived, archived.Id, archived.Version, url))
			Expect(inactive.StatusCode == HttpStatusCode.NotFound, "metadata rejects archived libraries");
		using (var edit = await PutAsync(own, own.Id, own.Version, url))
		{
			var updated = await edit.Content.ReadFromJsonAsync<JsonElement>(token);
			Expect(edit.IsSuccessStatusCode && updated.GetProperty("key").GetString() == own.Key
				&& updated.GetProperty("name").GetString() == "Renamed library fixture"
				&& updated.GetProperty("language").GetString() == "TypeScript"
				&& updated.GetProperty("repositoryUrl").GetString() == url, "assigned library metadata updates while keeping the stable key");
		}
		using (var stale = await PutAsync(own, own.Id, own.Version, url))
			Expect(stale.StatusCode == HttpStatusCode.Conflict, "metadata rejects stale revisions");
		Expect(await db.Libraries.AsNoTracking().AnyAsync(item => item.Id == other.Id && item.Name == other.Name, token)
			&& await db.Libraries.AsNoTracking().AnyAsync(item => item.Id == archived.Id && !item.IsActive && item.Name == archived.Name, token),
			"rejected edits do not change another library or its archived status");
		db.ChangeTracker.Clear();
		await db.Libraries.Where(item => item.Id == own.Id || item.Id == other.Id || item.Id == archived.Id).ExecuteDeleteAsync(token);
		Console.WriteLine("Passed: assigned-library metadata HTTP authorization, validation and revisions.");
	}

	private static async Task<HttpResponseMessage> SendRestrictedAsync(HttpClient client, HttpMethod method, string path, CancellationToken token)
	{
		// The production authorization helper grants local-dev access only for localhost.
		// Use a non-local Host on the same loopback socket for the restricted requests.
		using var request = new HttpRequestMessage(method, path);
		request.Headers.Host = "tracker-smoke.invalid";
		return await client.SendAsync(request, token);
	}

	private static void Expect(bool condition, string message)
	{
		if (!condition) throw new InvalidOperationException($"Failed: {message}.");
	}

	internal sealed class MediaFixture : IDisposable
	{
		private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("tracker-media-smoke-");
		private string? _file;
		internal FeatureMediaStore Store { get; }

		internal MediaFixture()
		{
			const string key = "FEATURE_MEDIA_STORAGE_PATH";
			var previous = Environment.GetEnvironmentVariable(key);
			try
			{
				Environment.SetEnvironmentVariable(key, this._root.FullName);
				this.Store = new FeatureMediaStore();
			}
			finally
			{
				Environment.SetEnvironmentVariable(key, previous);
			}
		}

		internal async Task<string> CreateFileAsync(CancellationToken token)
		{
			var key = $"{Guid.NewGuid():N}.png";
			this._file = Path.Combine(this._root.FullName, key);
			await File.WriteAllBytesAsync(this._file, [1, 2, 3], token);
			return key;
		}

		public void Dispose()
		{
			if (this._file is { } path) File.Delete(path);
			this._root.Delete();
		}
	}
}
