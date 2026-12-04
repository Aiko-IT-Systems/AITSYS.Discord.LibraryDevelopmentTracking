// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using Microsoft.Extensions.Logging;

using Octokit;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public sealed class GitHubPullRequestClient(GitHubClient client, Config config, ILogger<GitHubPullRequestClient> logger)
{
	private readonly GitHubClient _client = client;
	private readonly string? _token = string.IsNullOrWhiteSpace(config.TrackerConfig?.GitHubToken) ? null : config.TrackerConfig.GitHubToken;
	private readonly ILogger<GitHubPullRequestClient> _logger = logger;
	public bool IsConfigured => this._token is not null;

	public async Task<GitHubRepositoryInfo> GetRepositoryInfoAsync(string value, CancellationToken cancellationToken = default)
	{
		if (!TryParseRepositoryUrl(value, out var parsed) || parsed is null)
			throw new ArgumentException("Enter a valid https://github.com/{owner}/{repository} URL.", nameof(value));

		cancellationToken.ThrowIfCancellationRequested();
		var repository = await this._client.Repository.Get(parsed.Owner, parsed.Name);
		return new GitHubRepositoryInfo(parsed.Url, repository.Language ?? "Unknown");
	}

	public async Task<PullRequestFetchResult> FetchAsync(TrackedPullRequest trackedPullRequest, CancellationToken cancellationToken)
	{
		if (this._token is null)
		{
			this._logger.LogWarning("GitHub PR polling is disabled because no GitHub token is configured.");
			return new(null, DateTimeOffset.UtcNow, null, Outcome: GitHubSyncOutcome.TokenMissing);
		}

		cancellationToken.ThrowIfCancellationRequested();
		try
		{
			var now = DateTimeOffset.UtcNow;
			var payload = await this._client.PullRequest.Get(trackedPullRequest.RepositoryOwner, trackedPullRequest.RepositoryName, trackedPullRequest.Number);
			var state = payload.MergedAt is not null
				? PullRequestState.Merged
				: payload.State.Value == ItemState.Closed
					? PullRequestState.Closed
					: PullRequestState.Open;

			return new(
				new PullRequestSnapshot(payload.Title, state, payload.Draft, payload.MergedAt, payload.ClosedAt, payload.HtmlUrl, payload.MergeCommitSha),
				now,
				null);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (RateLimitExceededException ex)
		{
			this._logger.LogWarning("GitHub rate limit reached while polling PR {Repository}/{Number}: {Message}.", trackedPullRequest.RepositoryName, trackedPullRequest.Number, ex.Message);
			return new(null, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5), Outcome: GitHubSyncOutcome.RateLimited);
		}
		catch (NotFoundException ex)
		{
			this._logger.LogWarning("GitHub PR {Repository}/{Number} was not visible to the configured token: {Message}.", trackedPullRequest.RepositoryName, trackedPullRequest.Number, ex.Message);
			return new(null, DateTimeOffset.UtcNow, null, Outcome: GitHubSyncOutcome.NotVisible);
		}
		catch (Exception ex)
		{
			this._logger.LogWarning(ex, "Failed to fetch GitHub PR {Repository}/{Number}.", trackedPullRequest.RepositoryName, trackedPullRequest.Number);
			return new(null, DateTimeOffset.UtcNow, null, Outcome: GitHubSyncOutcome.RequestFailed);
		}
	}

	public async Task<IReadOnlyList<GitHubReleaseSnapshot>?> GetRecentPublishedReleasesAsync(string repositoryOwner, string repositoryName, CancellationToken cancellationToken)
	{
		try
		{
			cancellationToken.ThrowIfCancellationRequested();
			var releases = await this._client.Repository.Release.GetAll(repositoryOwner, repositoryName, new ApiOptions { PageSize = 100, PageCount = 5 });
			return [.. releases
				.Where(release => !release.Draft && release.PublishedAt is not null && !string.IsNullOrWhiteSpace(release.TagName))
				.Select(release => new GitHubReleaseSnapshot(release.TagName, release.HtmlUrl, release.PublishedAt!.Value))];
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			this._logger.LogWarning(ex, "Failed to list GitHub releases for {RepositoryOwner}/{RepositoryName}.", repositoryOwner, repositoryName);
			return null;
		}
	}

	public async Task<GitHubReleaseSnapshot?> FindEarliestReleaseContainingCommitAsync(
		string repositoryOwner,
		string repositoryName,
		string mergeCommitSha,
		DateTimeOffset mergedAt,
		IReadOnlyList<GitHubReleaseSnapshot> releases,
		CancellationToken cancellationToken)
		=> (await this.CheckReleaseContainmentAsync(repositoryOwner, repositoryName, mergeCommitSha, mergedAt, releases, cancellationToken)).Release;

	internal async Task<(GitHubReleaseSnapshot? Release, bool Complete)> CheckReleaseContainmentAsync(
		string repositoryOwner,
		string repositoryName,
		string mergeCommitSha,
		DateTimeOffset mergedAt,
		IReadOnlyList<GitHubReleaseSnapshot> releases,
		CancellationToken cancellationToken)
	{
		var complete = true;
		foreach (var release in releases
			.Where(release => release.PublishedAt >= mergedAt && release.TagName.Length <= 100)
			.OrderBy(release => release.PublishedAt))
		{
			try
			{
				cancellationToken.ThrowIfCancellationRequested();
				var comparison = await this._client.Repository.Commit.Compare(repositoryOwner, repositoryName, mergeCommitSha, release.TagName);
				if (string.Equals(comparison.Status, "ahead", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(comparison.Status, "identical", StringComparison.OrdinalIgnoreCase))
					return (release, true);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (NotFoundException ex)
			{
				this._logger.LogDebug(ex, "GitHub could not compare merged PR commit {CommitSha} with release tag {TagName} in {RepositoryOwner}/{RepositoryName}.", mergeCommitSha, release.TagName, repositoryOwner, repositoryName);
				complete = false;
			}
			catch (Exception ex)
			{
				this._logger.LogWarning(ex, "Failed to compare merged PR commit {CommitSha} with release tag {TagName} in {RepositoryOwner}/{RepositoryName}.", mergeCommitSha, release.TagName, repositoryOwner, repositoryName);
				return (null, false);
			}
		}

		return (null, complete);
	}

	public static bool TryParsePullRequestUrl(string? value, out ParsedPullRequestUrl? pullRequest)
	{
		pullRequest = null;
		if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
			|| !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
			|| !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
			return false;

		var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
		if (segments.Length != 4
			|| !string.Equals(segments[2], "pull", StringComparison.OrdinalIgnoreCase)
			|| !int.TryParse(segments[3], out var number)
			|| number <= 0
			|| segments[0].Length > 100
			|| segments[1].Length > 100)
			return false;

		pullRequest = new ParsedPullRequestUrl(segments[0], segments[1].Replace(".git", string.Empty, StringComparison.OrdinalIgnoreCase), number, $"https://github.com/{segments[0]}/{segments[1]}/pull/{number}");
		return true;
	}

	public static bool TryParseRepositoryUrl(string? value, out ParsedRepositoryUrl? repository)
	{
		repository = null;
		if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
			|| !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
			|| !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
			|| !string.IsNullOrEmpty(uri.UserInfo)
			|| uri.Port != 443
			|| !string.IsNullOrEmpty(uri.Query)
			|| !string.IsNullOrEmpty(uri.Fragment))
			return false;

		var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
		if (segments.Length is not 2 || segments.Any(segment => segment.Length > 100))
			return false;

		var name = segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? segments[1][..^4] : segments[1];
		if (string.IsNullOrWhiteSpace(segments[0]) || string.IsNullOrWhiteSpace(name))
			return false;

		repository = new ParsedRepositoryUrl(segments[0], name, $"https://github.com/{segments[0]}/{name}");
		return true;
	}

}

public sealed record ParsedPullRequestUrl(string Owner, string Repository, int Number, string Url);
public sealed record ParsedRepositoryUrl(string Owner, string Name, string Url);
public sealed record GitHubRepositoryInfo(string Url, string Language);
public sealed record PullRequestSnapshot(string? Title, PullRequestState State, bool IsDraft, DateTimeOffset? MergedAt, DateTimeOffset? ClosedAt, string? Url, string? MergeCommitSha = null);
public sealed record GitHubReleaseSnapshot(string TagName, string? Url, DateTimeOffset PublishedAt);
public enum GitHubSyncOutcome
{
	Checked = 0,
	TokenMissing = 1,
	RateLimited = 2,
	NotVisible = 3,
	RequestFailed = 4,
	WaitingForRelease = 5,
	ReleaseCheckFailed = 6,
	ReleaseFound = 7,
	ReleaseMetadataMissing = 8
}

public sealed record PullRequestFetchResult(PullRequestSnapshot? Snapshot, DateTimeOffset CheckedAt, TimeSpan? RetryAfter, GitHubReleaseSnapshot? DiscoveredRelease = null, GitHubSyncOutcome Outcome = GitHubSyncOutcome.Checked);
