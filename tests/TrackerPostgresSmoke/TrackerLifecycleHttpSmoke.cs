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
		feature.References.Add(new() { Kind = FeatureReferenceKind.DocumentationPullRequest, Url = "https://github.com/TestOrg/TrackerLib/pull/42" });
		feature.Media.Add(new() { StorageKey = mediaKey, ContentType = "image/png", Description = "Fixture" });
		var library = new TrackedLibrary { Key = "lifecycle-fixture", Name = "Lifecycle fixture", Language = "C#" };
		var implementation = new FeatureImplementation { Feature = feature, Library = library };
		implementation.PullRequest = new() { RepositoryOwner = "TestOrg", RepositoryName = "TrackerLib", Number = 42, Url = "https://github.com/TestOrg/TrackerLib/pull/42" };
		implementation.Releases.Add(new() { Version = "1.0" });
		implementation.StatusEvents.Add(new() { Source = "smoke", NewStatus = ImplementationStatus.NotStarted });
		implementation.AuditEntries.Add(new() { Source = "smoke", EventType = "created", Summary = "Fixture" });
		db.Implementations.Add(implementation);
		await db.SaveChangesAsync(token);
		var revision = feature.Version;
		var path = $"/api/v1/activity/trackers/{feature.Id:D}";
		var delete = $"/api/v1/admin/trackers/{feature.Id:D}";
		const string list = "/api/v1/activity/trackers";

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
