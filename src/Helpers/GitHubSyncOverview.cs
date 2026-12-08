// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

internal static class GitHubSyncOverview
{
	internal static async Task<Overview> ReadAsync(TrackerDbContext db, bool designPreview, bool configured, int intervalSeconds, string? search, CancellationToken cancellationToken)
	{
		var now = DateTimeOffset.UtcNow;
		var interval = TimeSpan.FromSeconds(Math.Clamp(intervalSeconds, 60, 86_400));
		var eligible = db.PullRequests.AsNoTracking().Where(pullRequest => !pullRequest.Implementation.ManualTracking
			&& pullRequest.Implementation.Status != ImplementationStatus.Released
			&& (pullRequest.State == PullRequestState.Open
				|| (pullRequest.State == PullRequestState.Merged && pullRequest.Implementation.Status == ImplementationStatus.ReadyForRelease)));
		if (!string.IsNullOrWhiteSpace(search))
		{
			var value = search.Trim().ToLowerInvariant();
			if (value.Length > 120)
				value = value[..120];
			eligible = eligible.Where(item => item.Implementation.Feature.Title.ToLower().Contains(value)
				|| item.Implementation.Library.Name.ToLower().Contains(value)
				|| (item.RepositoryOwner + "/" + item.RepositoryName).ToLower().Contains(value));
		}

		var summary = await eligible.GroupBy(_ => 1).Select(items => new
		{
			Tracked = items.Count(),
			Due = items.Count(item => item.NextCheckAt != null ? item.NextCheckAt <= now : item.LastCheckedAt == null || item.LastCheckedAt <= now - interval),
			WaitingForRelease = items.Count(item => item.State == PullRequestState.Merged),
			LatestSuccess = items.Max(item => item.LastSuccessfulCheckAt)
		}).SingleOrDefaultAsync(cancellationToken);
		var rows = await eligible
			.OrderBy(item => item.NextCheckAt ?? (item.LastCheckedAt == null ? DateTimeOffset.MinValue : item.LastCheckedAt.Value + interval))
			.ThenBy(item => item.Id)
			.Select(item => new Row(item.Id, item.Implementation.Feature.Title, item.Implementation.Library.Name, item.RepositoryOwner + "/" + item.RepositoryName,
				item.Number, item.State, item.LastCheckedAt, item.LastSuccessfulCheckAt, item.LastSyncOutcome, item.NextCheckAt ?? (item.LastCheckedAt == null ? null : item.LastCheckedAt.Value + interval)))
			.Take(100).ToArrayAsync(cancellationToken);
		return new(designPreview ? "PreviewDisabled" : configured ? "Enabled" : "TokenMissing", now, summary?.Tracked ?? 0, summary?.Due ?? 0,
			summary?.WaitingForRelease ?? 0, summary?.LatestSuccess, rows);
	}

	internal sealed record Row(Guid Id, string Tracker, string Library, string Repository, int Number, PullRequestState State,
		DateTimeOffset? LastAttempt, DateTimeOffset? LastSuccess, GitHubSyncOutcome? Outcome, DateTimeOffset? EligibleAt);
	internal sealed record Overview(string Mode, DateTimeOffset CheckedAt, int Tracked, int Due, int WaitingForRelease, DateTimeOffset? LatestSuccess, Row[] Rows);
}
