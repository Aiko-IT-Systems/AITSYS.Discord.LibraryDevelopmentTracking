// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Collections.Concurrent;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

public sealed partial class TrackerService
{
	internal async Task<int> PollOpenPullRequestsAsync(TimeSpan pollInterval, CancellationToken cancellationToken)
	{
		var now = DateTimeOffset.UtcNow;
		var dueBefore = now - pollInterval;
		var duePullRequests = this._db.PullRequests
			.Where(item => !item.Implementation.ManualTracking
				&& (item.State == PullRequestState.Open
					|| (item.State == PullRequestState.Merged && item.Implementation.Status == ImplementationStatus.ReadyForRelease))
				&& ((item.NextCheckAt != null && item.NextCheckAt <= now)
					|| (item.NextCheckAt == null && (item.LastCheckedAt == null || item.LastCheckedAt <= dueBefore)))
				&& item.Implementation.Status != ImplementationStatus.Released);
		var pollTargets = await duePullRequests.AsNoTracking()
			.OrderBy(item => item.NextCheckAt ?? item.LastCheckedAt ?? DateTimeOffset.MinValue)
			.ThenBy(item => item.Id)
			.Take(100)
			.ToListAsync(cancellationToken);
		if (pollTargets.Count is 0)
			return 0;

		var results = new ConcurrentDictionary<Guid, PullRequestFetchResult>();
		var releasesByRepository = new ConcurrentDictionary<(string Owner, string Repository), Lazy<Task<IReadOnlyList<GitHubReleaseSnapshot>?>>>();
		await Parallel.ForEachAsync(pollTargets, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, async (pullRequest, token) =>
		{
			var result = await this._gitHub.FetchAsync(pullRequest, token);
			if (result.Snapshot is { State: PullRequestState.Merged, MergedAt: { } mergedAt, MergeCommitSha: { Length: > 0 } mergeCommitSha })
			{
				var repositoryKey = (pullRequest.RepositoryOwner, pullRequest.RepositoryName);
				var releases = await releasesByRepository.GetOrAdd(repositoryKey, key => new(
					() => this._gitHub.GetRecentPublishedReleasesAsync(key.Owner, key.Repository, cancellationToken))).Value;
				if (releases is not null)
				{
					var (release, complete) = await this._gitHub.CheckReleaseContainmentAsync(
						pullRequest.RepositoryOwner,
						pullRequest.RepositoryName,
						mergeCommitSha,
						mergedAt,
						releases,
						token);
					result = result with
					{
						DiscoveredRelease = release,
						Outcome = release is not null ? GitHubSyncOutcome.ReleaseFound
							: complete ? GitHubSyncOutcome.WaitingForRelease : GitHubSyncOutcome.ReleaseCheckFailed
					};
				}
				else
					result = result with { Outcome = GitHubSyncOutcome.ReleaseCheckFailed };
			}
			else if (result.Snapshot is { State: PullRequestState.Merged })
				result = result with { Outcome = GitHubSyncOutcome.ReleaseMetadataMissing };
			results[pullRequest.Id] = result;
		});

		var changed = 0;
		var refresh = false;
		try
		{
			foreach (var targetBatch in pollTargets.Chunk(20))
			{
				var versions = targetBatch.ToDictionary(item => item.Id, item => item.Version);
				var ids = versions.Keys.ToArray();
				var current = await duePullRequests
					.Where(item => ids.Contains(item.Id))
					.Include(item => item.Implementation).ThenInclude(item => item.Feature)
					.Include(item => item.Implementation).ThenInclude(item => item.Releases)
					.AsSplitQuery()
					.ToListAsync(cancellationToken);
				current.RemoveAll(item => item.Version != versions[item.Id]);
				var updatedFeatureIds = new HashSet<Guid>();

				try
				{
					var batchChanged = this.ApplyPollResults(current, results, updatedFeatureIds, pollInterval);
					await this._db.SaveChangesAsync(cancellationToken);
					changed += batchChanged;
					refresh |= updatedFeatureIds.Count is not 0;
				}
				catch (DbUpdateConcurrencyException ex)
				{
					// EF rolls back the batch; these rows remain due for the next pass.
					this._logger.LogDebug(ex, "GitHub poll raced an implementation edit; retrying the affected batch on the next pass.");
				}
				finally
				{
					this._db.ChangeTracker.Clear();
				}
			}
		}
		finally
		{
			if (refresh)
				await this.InvalidateTrackerAsync();
		}
		return changed;
	}

	private int ApplyPollResults(IReadOnlyList<TrackedPullRequest> pullRequests, IReadOnlyDictionary<Guid, PullRequestFetchResult> results, HashSet<Guid> updatedFeatureIds, TimeSpan pollInterval)
	{
		var changed = 0;
		foreach (var pullRequest in pullRequests)
		{
			var implementation = pullRequest.Implementation;
			var previousStatus = implementation.Status;
			var previousPullRequestState = pullRequest.State;
			var previousDraft = pullRequest.IsDraft;
			var snapshotChanged = false;
			var result = results[pullRequest.Id];
			pullRequest.LastCheckedAt = result.CheckedAt;
			pullRequest.LastSyncOutcome = result.Outcome;
			if (result.Outcome is GitHubSyncOutcome.Checked or GitHubSyncOutcome.WaitingForRelease or GitHubSyncOutcome.ReleaseFound)
				pullRequest.LastSuccessfulCheckAt = result.CheckedAt;
			pullRequest.NextCheckAt = result.RetryAfter is { } retryAfter && retryAfter > pollInterval
				? result.CheckedAt.Add(retryAfter)
				: null;
			if (result.Snapshot is not null)
			{
				var snapshot = result.Snapshot;
				snapshotChanged = pullRequest.State != snapshot.State
					|| pullRequest.IsDraft != snapshot.IsDraft
					|| !string.Equals(pullRequest.Title, snapshot.Title, StringComparison.Ordinal)
					|| pullRequest.MergedAt != snapshot.MergedAt
					|| (!string.IsNullOrWhiteSpace(snapshot.Url) && !string.Equals(pullRequest.Url, snapshot.Url, StringComparison.Ordinal));
				pullRequest.State = snapshot.State;
				pullRequest.IsDraft = snapshot.IsDraft;
				pullRequest.Title = snapshot.Title;
				pullRequest.MergedAt = snapshot.MergedAt;
				pullRequest.ClosedAt = snapshot.ClosedAt;
				if (!string.IsNullOrWhiteSpace(snapshot.Url))
					pullRequest.Url = snapshot.Url;
				if (snapshotChanged)
				{
					changed++;
					updatedFeatureIds.Add(implementation.Feature.Id);
				}
			}

			var previousUpdatedAt = implementation.UpdatedAt;
			RecalculateStatus(implementation, previousStatus, "github-poll", null);
			if (!snapshotChanged && implementation.Status == previousStatus)
				implementation.UpdatedAt = previousUpdatedAt;
			else
				updatedFeatureIds.Add(implementation.Feature.Id);
			if (results[pullRequest.Id].DiscoveredRelease is { } discoveredRelease
				&& pullRequest.State == PullRequestState.Merged
				&& implementation.Status == ImplementationStatus.ReadyForRelease)
			{
				var existingRelease = implementation.Releases.FirstOrDefault(release => string.Equals(release.Version, discoveredRelease.TagName, StringComparison.OrdinalIgnoreCase));
				if (existingRelease is null)
				{
					this._db.Releases.Add(new TrackedRelease
					{
						ImplementationId = implementation.Id,
						Version = discoveredRelease.TagName,
						ReleaseUrl = discoveredRelease.Url,
						ReleasedAt = discoveredRelease.PublishedAt
					});
				}
				else
					existingRelease.ReleaseUrl ??= discoveredRelease.Url;

				var releasePreviousStatus = implementation.Status;
				implementation.Status = ImplementationStatus.Released;
				implementation.UpdatedAt = DateTimeOffset.UtcNow;
				AddStatusEvent(implementation, releasePreviousStatus, "github-release", null);
				AddAudit(implementation, "github-release-discovered", "GitHub release contains the merged pull request", releasePreviousStatus.ToString(), $"{discoveredRelease.TagName} · Released", "github", null, "GitHub automation");
				if (!snapshotChanged)
					changed++;
				updatedFeatureIds.Add(implementation.Feature.Id);
			}

			if (implementation.Status != previousStatus || snapshotChanged)
			{
				updatedFeatureIds.Add(implementation.Feature.Id);
				AddAudit(implementation, "github-pull-request-updated", implementation.Status != previousStatus ? "GitHub automation changed implementation status" : "GitHub updated the pull request", $"{previousPullRequestState}{(previousDraft ? " · Draft" : string.Empty)} · {previousStatus}", $"{pullRequest.State}{(pullRequest.IsDraft ? " · Draft" : string.Empty)} · {implementation.Status}", "github", null, "GitHub automation");
			}
		}

		return changed;
	}

	private async Task<bool> ApplyGitHubSnapshotAsync(TrackedPullRequest pullRequest, CancellationToken cancellationToken)
	{
		var result = await this._gitHub.FetchAsync(pullRequest, cancellationToken);
		pullRequest.LastCheckedAt = result.CheckedAt;
		pullRequest.LastSyncOutcome = result.Outcome;
		if (result.Snapshot is not { } snapshot)
			return false;

		pullRequest.LastSuccessfulCheckAt = result.CheckedAt;
		// This snapshot checks PR state only; let the worker check an existing release next tick.
		pullRequest.NextCheckAt = snapshot.State == PullRequestState.Merged ? result.CheckedAt : null;

		pullRequest.Title = snapshot.Title;
		pullRequest.State = snapshot.State;
		pullRequest.IsDraft = snapshot.IsDraft;
		pullRequest.MergedAt = snapshot.MergedAt;
		pullRequest.ClosedAt = snapshot.ClosedAt;
		if (!string.IsNullOrWhiteSpace(snapshot.Url))
			pullRequest.Url = snapshot.Url;
		return true;
	}
}
