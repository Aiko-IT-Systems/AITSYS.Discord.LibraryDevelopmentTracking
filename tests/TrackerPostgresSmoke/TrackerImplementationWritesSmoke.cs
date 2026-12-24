// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Octokit;

internal static class TrackerImplementationWritesSmoke
{
	internal static async Task VerifyAsync(DbContextOptions<TrackerDbContext> options, CancellationToken token)
	{
		await using var db = new TrackerDbContext(options);
		var configuration = new Config { DiscordConfig = new DiscordConfig() };
		using var media = new TrackerLifecycleHttpSmoke.MediaFixture();
		var cache = new TrackerReadCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
			NullLogger<TrackerReadCache>.Instance);
		using var updates = new TrackerUpdates(cache);
		var gitHub = new GitHubPullRequestClient(new GitHubClient(new ProductHeaderValue("tracker-smoke")),
			configuration, NullLogger<GitHubPullRequestClient>.Instance);
		var tracker = new TrackerService(db, gitHub, cache, NullLogger<TrackerService>.Instance, configuration, updates, media.Store);

		var feature = new TrackedFeature { Key = "implementation-write-smoke", Title = "Implementation write smoke", IsActive = true, IsPublic = true };
		var library = new TrackedLibrary { Key = "implementation-write-library", Name = "Implementation write library", Language = "C#" };
		var implementation = new FeatureImplementation { Feature = feature, Library = library };
		db.Add(implementation);
		await db.SaveChangesAsync(token);
		var unpublished = new TrackedFeature { Key = "implementation-write-private", Title = "Unpublished status smoke", IsActive = true, IsPublic = false };
		db.Add(new FeatureImplementation { Feature = unpublished, Library = library, Status = ImplementationStatus.ReadyForRelease });
		await db.SaveChangesAsync(token);
		var publicStatuses = await tracker.GetLibraryStatusesAsync(library.Name, includeUnpublished: false, cancellationToken: token);
		var allStatuses = await tracker.GetLibraryStatusesAsync(library.Name, includeUnpublished: true, cancellationToken: token);
		Expect(publicStatuses.Select(row => row.FeatureTitle).SequenceEqual([feature.Title])
			&& allStatuses.Count is 2 && allStatuses.Any(row => row.FeatureTitle == unpublished.Title),
			"library status filters unpublished trackers unless explicitly authorized");
		Console.WriteLine("Passed: library status visibility.");

		var pending = await tracker.GetPendingWorkAsync([library.Name.ToUpperInvariant()], includeUnpublished: true, cancellationToken: token);
		Expect(pending.TryGetValue(feature.Id.ToString(), out var pendingLibraries) && pendingLibraries.SequenceEqual([library.Name])
			&& !pending.ContainsKey(unpublished.Id.ToString()), "Inbox pending work includes unfinished implementations but not release-ready ones");

		const long actor = 123;
		const string commit = "https://github.com/TestOrg/TrackerLib/commit/abcdef1";
		const string pr = "https://github.com/TestOrg/TrackerLib/pull/42";
		const string release = "https://github.com/TestOrg/TrackerLib/releases/tag/v1";

		await tracker.SetManualImplementationAsync(implementation.Id, ImplementationStatus.Released, " v1 ", commit, actor, "tester",
			expectedVersion: implementation.Version, replaceNotes: true, notes: "  note  ", cancellationToken: token);
		await tracker.UpdateImplementationDetailsAsync(implementation.Id, false, ImplementationStatus.Released, pr, "V1", commit, "note", release, actor, "tester",
			expectedImplementationVersion: implementation.Version, expectedLibraryVersion: library.Version, cancellationToken: token);
		await tracker.UpdateNotesAsync(implementation.Id, "   ", actor, "tester", expectedVersion: implementation.Version, cancellationToken: token);

		var remaining = await tracker.GetPendingWorkAsync([library.Name], includeUnpublished: true, cancellationToken: token);
		Expect(remaining.Count is 0, "a status change clears the cached pending Inbox entry");
		Console.WriteLine("Passed: Inbox pending work excludes release-ready and released implementations.");

		var registeredRelease = await db.Releases.AsNoTracking().SingleAsync(item => item.ImplementationId == implementation.Id, token);
		var audit = await tracker.GetImplementationAuditAsync(implementation.Id, token);
		Expect(registeredRelease.Version == "v1" && registeredRelease.ReleaseUrl == release, "a manual edit updates the URL of the existing version with no duplicate release");
		Expect(implementation.Notes is null
			&& audit.Count(row => row.EventType == "notes-updated") is 2
			&& audit.Any(row => row.EventType == "notes-updated" && row is { PreviousValue: "note", NewValue: null })
			&& audit.Count(row => row.EventType == "tracking-mode-changed") is 1
			&& await db.StatusEvents.CountAsync(row => row.ImplementationId == implementation.Id, token) is 1,
			"manual status, combined edits and standalone notes keep their audit and normalization behavior");
		var details = await tracker.GetFeatureAsync(feature.Key, cancellationToken: token);
		Expect(details?.Libraries.Single().Version == "v1"
			&& details.StatusCounts.Single(row => row.Name == "Released").Count is 1
			&& details.StatusCounts.Single(row => row.Name == "Not Started").Count is 0,
			"Activity details use the latest release and keep their original status labels");

		var first = await db.PullRequests.AsNoTracking().SingleAsync(row => row.ImplementationId == implementation.Id, token);
		Expect(first is { Number: 42, RepositoryOwner: "testorg", RepositoryName: "trackerlib", IsDraft: false }, "manual references create a non-draft record");
		await tracker.AddPullRequestAsync(implementation.Id, "https://github.com/TestOrg/TrackerLib/pull/43", actor, "tester",
			expectedVersion: implementation.Version, cancellationToken: token);
		var replacement = await db.PullRequests.AsNoTracking().SingleAsync(row => row.ImplementationId == implementation.Id, token);
		Expect(!implementation.ManualTracking && replacement.Id == first.Id
			&& replacement is { Number: 43, IsDraft: true, LastSyncOutcome: GitHubSyncOutcome.TokenMissing },
			"automatic replacement retains the database identity and uses the offline snapshot defaults");
		Console.WriteLine("Passed: manual implementation edits, note audit, release reuse, and offline PR replacement.");
		try
		{
			await tracker.UpdateImplementationDetailsAsync(implementation.Id, false, ImplementationStatus.InProgress,
				null, null, "abcd", null, null, actor, "tester", cancellationToken: token);
			throw new InvalidOperationException("Expected commit shorthand to require a linked repository.");
		}
		catch (ArgumentException ex) when (ex.ParamName == "commitUrl" && ex.Message.Contains("no GitHub repository", StringComparison.Ordinal))
		{
			// A full URL works without a linked repository; shorthand needs one.
		}

		library.RepositoryUrl = "https://github.com/TestOrg/ImplementationShorthand.git";
		await db.SaveChangesAsync(token);
		const string repository = "https://github.com/TestOrg/ImplementationShorthand";
		await tracker.UpdateImplementationDetailsAsync(implementation.Id, false, ImplementationStatus.InProgress,
			" #0044 ", null, " aBcD ", null, null, actor, "tester", expectedImplementationVersion: implementation.Version,
			expectedLibraryVersion: library.Version, cancellationToken: token);
		var shorthand = await tracker.GetFeatureAsync(feature.Key, cancellationToken: token);
		Expect(shorthand?.Libraries.Single() is { CommitUrl: repository + "/commit/aBcD", PullRequest.Url: repository + "/pull/44" },
			"short hashes and numbered manual PR references save and read back as full URLs");

		const string fullHash = "0123456789abcdef0123456789abcdef01234567";
		await tracker.UpdateImplementationDetailsAsync(implementation.Id, false, ImplementationStatus.InProgress,
			pr, null, fullHash, null, null, actor, "tester", cancellationToken: token);
		var mixed = await tracker.GetFeatureAsync(feature.Key, cancellationToken: token);
		Expect(mixed?.Libraries.Single() is { CommitUrl: repository + "/commit/" + fullHash, PullRequest.Url: pr },
			"full hashes expand but explicit PR URLs can still point to another repo");

		await tracker.UpdateImplementationDetailsAsync(implementation.Id, true, ImplementationStatus.NotStarted,
			"45", null, null, null, null, actor, "tester", cancellationToken: token);
		var automatic = await db.PullRequests.AsNoTracking().SingleAsync(row => row.ImplementationId == implementation.Id, token);
		Expect(!implementation.ManualTracking && automatic is { Number: 45, Url: repository + "/pull/45", LastSyncOutcome: GitHubSyncOutcome.TokenMissing },
			"automatic tracking accepts a plain PR number and stores a full URL");
		Console.WriteLine("Passed: implementation link shorthand, full URL compatibility, and missing-repository validation.");

		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders();
		await using var app = builder.Build();
		const string mergedPr = repository + "/pull/46";
		app.MapGet("/api/v3/repos/testorg/implementationshorthand/pulls/46", () => Results.Json(new
		{
			title = "Already shipped", state = "closed", draft = false, html_url = mergedPr,
			merged_at = "2026-01-01T10:00:00Z", closed_at = "2026-01-01T10:00:00Z", merge_commit_sha = fullHash
		}));
		app.MapGet("/api/v3/repos/testorg/implementationshorthand/releases", () => Results.Json(new[]
		{
			new { tag_name = "v2", html_url = repository + "/releases/tag/v2", draft = false, published_at = "2026-01-01T11:00:00Z" }
		}));
		app.MapGet("/api/v3/repos/testorg/implementationshorthand/compare/{comparison}", (string comparison) =>
			comparison == fullHash + "...v2" ? Results.Json(new { status = "identical" }) : Results.NotFound());
		await app.StartAsync(token);

		configuration.TrackerConfig = new() { GitHubToken = "tracker-smoke" };
		var localClient = new GitHubPullRequestClient(new GitHubClient(new ProductHeaderValue("tracker-smoke"), new Uri(app.Urls.Single())),
			configuration, NullLogger<GitHubPullRequestClient>.Instance);
		var releaseTracker = new TrackerService(db, localClient, cache, NullLogger<TrackerService>.Instance, configuration, updates, media.Store);
		var secondId = await db.Implementations.Where(row => row.FeatureId == unpublished.Id).Select(row => row.Id).SingleAsync(token);
		await releaseTracker.AddPullRequestAsync(implementation.Id, mergedPr, actor, cancellationToken: token);
		await releaseTracker.UpdateImplementationDetailsAsync(secondId, true, ImplementationStatus.NotStarted,
			mergedPr, null, null, null, null, actor, "tester", cancellationToken: token);

		var linked = await db.PullRequests.AsNoTracking().Where(row => row.Number == 46).ToListAsync(token);
		Expect(linked.Count is 2 && linked.All(row => row.State == PullRequestState.Merged && row.NextCheckAt == row.LastCheckedAt && row.NextCheckAt is not null),
			"newly linked merged PRs are immediately due for release detection");
		await releaseTracker.PollOpenPullRequestsAsync(TimeSpan.FromHours(1), token);
		var released = await db.Implementations.AsNoTracking()
			.Where(row => row.Id == implementation.Id || row.Id == secondId)
			.Include(row => row.Releases).Include(row => row.PullRequest).ToListAsync(token);
		Expect(released.Count is 2 && released.All(row => row.Status == ImplementationStatus.Released
			&& row.Releases.Count(release => release.Version == "v2") is 1
			&& row.PullRequest is { LastSyncOutcome: GitHubSyncOutcome.ReleaseFound, NextCheckAt: null }),
			"one poll records the existing release on both implementations");
		Console.WriteLine("Passed: link an already-released PR from both write paths and record the release on the next poll.");
	}

	private static void Expect(bool condition, string message)
	{
		if (!condition)
			throw new InvalidOperationException($"Failed: {message}.");
	}
}
