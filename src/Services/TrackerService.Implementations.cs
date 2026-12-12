// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

public sealed partial class TrackerService
{
	public async Task AddPullRequestAsync(Guid implementationId, string url, long? actorDiscordUserId, string? actorName = null, string source = "activity", uint? expectedVersion = null,
		bool replaceNotes = false, string? notes = null, CancellationToken cancellationToken = default)
	{
		if (!GitHubPullRequestClient.TryParsePullRequestUrl(url, out var parsed) || parsed is null)
			throw new ArgumentException("Enter a valid https://github.com/{owner}/{repository}/pull/{number} URL.", nameof(url));

		var repositoryOwner = parsed.Owner.ToLowerInvariant();
		var repositoryName = parsed.Repository.ToLowerInvariant();
		var currentPullRequest = await this._db.PullRequests.AsNoTracking()
			.Where(item => item.ImplementationId == implementationId)
			.Select(item => new { item.RepositoryOwner, item.RepositoryName, item.Number, item.Implementation.ManualTracking })
			.FirstOrDefaultAsync(cancellationToken);
		var matchesCurrentPullRequest = currentPullRequest is not null
			&& currentPullRequest.RepositoryOwner == repositoryOwner
			&& currentPullRequest.RepositoryName == repositoryName
			&& currentPullRequest.Number == parsed.Number;
		if (!replaceNotes && expectedVersion is null && matchesCurrentPullRequest && !currentPullRequest!.ManualTracking)
			return;

		var pullRequest = CreateTrackedPullRequest(implementationId, parsed, draft: true);
		var hasGitHubSnapshot = await this.ApplyGitHubSnapshotAsync(pullRequest, cancellationToken);

		var implementation = await this.LoadImplementationAsync(implementationId, cancellationToken)
			?? throw new KeyNotFoundException("The implementation was not found.");
		CheckImplementationVersion(implementation, expectedVersion);
		var existingPullRequest = implementation.PullRequest;
		var samePullRequest = existingPullRequest is not null
			&& existingPullRequest.RepositoryOwner == repositoryOwner
			&& existingPullRequest.RepositoryName == repositoryName
			&& existingPullRequest.Number == parsed.Number;
		if (samePullRequest && !implementation.ManualTracking)
		{
			if (replaceNotes)
			{
				ApplyConfirmedNotes(implementation, notes, actorDiscordUserId, actorName, source);
				await this.SaveImplementationAsync(cancellationToken);
			}
			return;
		}

		var previousUrl = existingPullRequest?.Url;
		var previousStatus = implementation.Status;
		string eventType;
		string summary;
		string? previousValue;
		string? newValue;
		if (existingPullRequest is null)
		{
			this._db.PullRequests.Add(pullRequest);
			eventType = "pull-request-added";
			summary = "Added a GitHub pull request";
			previousValue = null;
			newValue = pullRequest.Url;
		}
		else if (samePullRequest)
		{
			if (hasGitHubSnapshot)
				CopyPullRequestSnapshot(existingPullRequest, pullRequest);
			eventType = "tracking-mode-changed";
			summary = "Switched to GitHub PR automation";
			previousValue = "Manual";
			newValue = "GitHub PR automation";
		}
		else
		{
			ReplaceTrackedPullRequest(existingPullRequest, pullRequest);
			eventType = "pull-request-replaced";
			summary = "Replaced the tracked GitHub pull request";
			previousValue = previousUrl;
			newValue = pullRequest.Url;
		}
		implementation.ManualTracking = false;
		implementation.UpdatedByDiscordUserId = actorDiscordUserId;
		implementation.UpdatedAt = DateTimeOffset.UtcNow;

		RecalculateStatus(implementation, previousStatus, eventType, actorDiscordUserId);
		AddAudit(implementation, eventType, summary, previousValue, newValue, source, actorDiscordUserId, actorName);
		if (replaceNotes)
			ApplyConfirmedNotes(implementation, notes, actorDiscordUserId, actorName, source);
		await this.SaveImplementationAsync(cancellationToken);
	}

	public async Task RecordReleaseAsync(Guid implementationId, string version, string? releaseUrl, long? actorDiscordUserId, string? actorName = null, string source = "activity", uint? expectedVersion = null,
		bool replaceNotes = false, string? notes = null, CancellationToken cancellationToken = default)
	{
		var cleanVersion = version.Trim();
		if (string.IsNullOrWhiteSpace(cleanVersion) || cleanVersion.Length > 100)
			throw new ArgumentException("A release version of 1–100 characters is required.", nameof(version));
		if (!string.IsNullOrWhiteSpace(releaseUrl)
			&& (!Uri.TryCreate(releaseUrl, UriKind.Absolute, out var releaseUri)
				|| !string.Equals(releaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
			throw new ArgumentException("The release URL must use HTTPS.", nameof(releaseUrl));

		var implementation = await this.LoadImplementationAsync(implementationId, cancellationToken)
			?? throw new KeyNotFoundException("The implementation was not found.");
		CheckImplementationVersion(implementation, expectedVersion);
		if (implementation.Status != ImplementationStatus.ReadyForRelease)
			throw new InvalidOperationException("A release can only be recorded after all tracked pull requests are merged.");

		var previousStatus = implementation.Status;
		this._db.Releases.Add(new TrackedRelease
		{
			ImplementationId = implementation.Id,
			Version = cleanVersion,
			ReleaseUrl = releaseUrl,
			RecordedByDiscordUserId = actorDiscordUserId
		});
		implementation.Status = ImplementationStatus.Released;
		implementation.UpdatedByDiscordUserId = actorDiscordUserId;
		implementation.UpdatedAt = DateTimeOffset.UtcNow;
		AddStatusEvent(implementation, previousStatus, "release-recorded", actorDiscordUserId);
		AddAudit(implementation, "release-recorded", "Recorded a release", previousStatus.ToString(), $"{cleanVersion} · Released", source, actorDiscordUserId, actorName);
		if (replaceNotes)
			ApplyConfirmedNotes(implementation, notes, actorDiscordUserId, actorName, source);
		await this.SaveImplementationAsync(cancellationToken);
	}

	public async Task UpdateImplementationDetailsAsync(
		Guid implementationId,
		bool autoTrack,
		ImplementationStatus status,
		string? pullRequestUrl,
		string? version,
		string? commitUrl,
		string? notes,
		string? releaseUrl,
		long? actorDiscordUserId,
		string? actorName,
		string source = "activity",
		uint? expectedImplementationVersion = null,
		uint? expectedLibraryVersion = null,
		CancellationToken cancellationToken = default)
	{
		ValidateNotes(notes);

		var cleanVersion = version?.Trim();
		if (cleanVersion?.Length > 100)
			throw new ArgumentException("release versions cannot exceed 100 characters.", nameof(version));
		if (!autoTrack && status == ImplementationStatus.Released && string.IsNullOrWhiteSpace(cleanVersion))
			throw new ArgumentException("Enter a release version when setting the status to Released.", nameof(version));
		if (!string.IsNullOrWhiteSpace(releaseUrl)
			&& (!Uri.TryCreate(releaseUrl, UriKind.Absolute, out var releaseUri)
				|| !string.Equals(releaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
			throw new ArgumentException("The release URL must use HTTPS.", nameof(releaseUrl));

		var commitInput = autoTrack ? null : commitUrl?.Trim();
		var pullRequestInput = pullRequestUrl?.Trim();
		var commitHash = IsGitHubCommitHash(commitInput);
		var numberInput = pullRequestInput is not null && pullRequestInput.StartsWith('#') ? pullRequestInput[1..] : pullRequestInput;
		var pullRequestNumber = int.TryParse(numberInput, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0;
		ParsedRepositoryUrl? repository = null;
		if (commitHash || pullRequestNumber)
		{
			var linkedLibrary = await this.GetLibraryForImplementationAsync(implementationId, cancellationToken)
				?? throw new KeyNotFoundException("The implementation was not found.");
			if (!GitHubPullRequestClient.TryParseRepositoryUrl(linkedLibrary.RepositoryUrl, out repository) || repository is null)
				throw new ArgumentException("This library has no GitHub repository set. Enter a full GitHub URL instead.",
					pullRequestNumber ? nameof(pullRequestUrl) : nameof(commitUrl));
		}

		string? normalizedCommitUrl = null;
		if (commitHash)
			normalizedCommitUrl = $"{repository!.Url}/commit/{commitInput}";
		else if (!string.IsNullOrEmpty(commitInput) && !TryParseGitHubCommitUrl(commitInput, out normalizedCommitUrl))
			throw new ArgumentException("Enter a GitHub commit URL or a 4–40 character hexadecimal commit hash.", nameof(commitUrl));

		ParsedPullRequestUrl? parsedPullRequest = null;
		TrackedPullRequest? pullRequestSnapshot = null;
		var hasGitHubSnapshot = false;
		if (pullRequestNumber)
			parsedPullRequest = new ParsedPullRequestUrl(repository!.Owner, repository.Name, number, $"{repository.Url}/pull/{number}");
		else if (!string.IsNullOrEmpty(pullRequestInput)
			&& (!GitHubPullRequestClient.TryParsePullRequestUrl(pullRequestInput, out parsedPullRequest) || parsedPullRequest is null))
			throw new ArgumentException("Enter a GitHub pull request URL or a positive pull request number.", nameof(pullRequestUrl));

		if (autoTrack)
		{
			if (parsedPullRequest is null)
				throw new ArgumentException("Enter a GitHub pull request URL or number for automatic tracking.", nameof(pullRequestUrl));

			var current = await this._db.Implementations.AsNoTracking()
				.Where(item => item.Id == implementationId)
				.Select(item => new
				{
					item.ManualTracking,
					PullRequestOwner = item.PullRequest == null ? null : item.PullRequest.RepositoryOwner,
					PullRequestRepository = item.PullRequest == null ? null : item.PullRequest.RepositoryName,
					PullRequestNumber = item.PullRequest == null ? (int?)null : item.PullRequest.Number
				})
				.FirstOrDefaultAsync(cancellationToken)
				?? throw new KeyNotFoundException("The implementation was not found.");

			var samePullRequest = current.PullRequestOwner == parsedPullRequest.Owner
				&& current.PullRequestRepository == parsedPullRequest.Repository
				&& current.PullRequestNumber == parsedPullRequest.Number;
			if (current.ManualTracking || !samePullRequest)
			{
				pullRequestSnapshot = CreateTrackedPullRequest(implementationId, parsedPullRequest, draft: true);
				hasGitHubSnapshot = await this.ApplyGitHubSnapshotAsync(pullRequestSnapshot, cancellationToken);
			}
		}

		var implementation = await this._db.Implementations
			.Include(item => item.Library)
			.Include(item => item.PullRequest)
			.Include(item => item.Releases)
			.FirstOrDefaultAsync(item => item.Id == implementationId, cancellationToken)
			?? throw new KeyNotFoundException("The implementation was not found.");
		var library = implementation.Library;
		if (!library.IsActive)
			throw new InvalidOperationException("Restore this library before editing its tracker entries.");
		if ((expectedImplementationVersion is { } implementationVersion && implementation.Version != implementationVersion)
			|| (expectedLibraryVersion is { } libraryVersion && library.Version != libraryVersion))
			throw new DbUpdateConcurrencyException("This implementation changed while you were editing it.");

		ApplyNotes(implementation, notes, actorDiscordUserId, actorName, source);

		var previousStatus = implementation.Status;
		var previousManualTracking = implementation.ManualTracking;
		var previousReference = implementation.ReferenceUrl;
		if (autoTrack)
		{
			var pullRequest = implementation.PullRequest;
			var samePullRequest = pullRequest is not null
				&& pullRequest.RepositoryOwner.Equals(parsedPullRequest!.Owner, StringComparison.InvariantCultureIgnoreCase)
				&& pullRequest.RepositoryName.Equals(parsedPullRequest.Repository, StringComparison.InvariantCultureIgnoreCase)
				&& pullRequest.Number == parsedPullRequest.Number;
			var eventType = "tracking-mode-changed";
			var summary = "Switched to GitHub PR automation";
			var previousValue = previousManualTracking ? "Manual" : null;
			var newValue = previousManualTracking ? "GitHub PR automation" : null;

			if (pullRequest is null)
			{
				pullRequestSnapshot!.Implementation = implementation;
				implementation.PullRequest = pullRequestSnapshot;
				this._db.PullRequests.Add(pullRequestSnapshot);
				eventType = "pull-request-added";
				summary = "Added a GitHub pull request";
				previousValue = null;
				newValue = pullRequestSnapshot.Url;
			}
			else if (!samePullRequest)
			{
				previousValue = pullRequest.Url;
				ReplaceTrackedPullRequest(pullRequest, pullRequestSnapshot!);
				eventType = "pull-request-replaced";
				summary = "Replaced the tracked GitHub pull request";
				newValue = pullRequest.Url;
			}
			else if (hasGitHubSnapshot)
			{
				CopyPullRequestSnapshot(pullRequest!, pullRequestSnapshot!);
			}

			implementation.ManualTracking = false;
			if (previousManualTracking || !samePullRequest)
				AddAudit(implementation, eventType, summary, previousValue, newValue, source, actorDiscordUserId, actorName);
			RecalculateStatus(implementation, previousStatus, eventType, actorDiscordUserId);
		}
		else
		{
			implementation.ManualTracking = true;
			implementation.ReferenceUrl = normalizedCommitUrl;
			implementation.Status = status;

			var pullRequest = implementation.PullRequest;
			var previousPullRequestUrl = pullRequest?.Url;
			if (parsedPullRequest is null)
			{
				if (pullRequest is not null)
				{
					this._db.PullRequests.Remove(pullRequest);
					implementation.PullRequest = null;
				}
			}
			else if (pullRequest is null)
			{
				pullRequest = CreateTrackedPullRequest(implementation.Id, parsedPullRequest, draft: false);
				pullRequest.Implementation = implementation;
				implementation.PullRequest = pullRequest;
				this._db.PullRequests.Add(pullRequest);
			}
			else
			{
				var sameReference = pullRequest.RepositoryOwner.Equals(parsedPullRequest.Owner, StringComparison.InvariantCultureIgnoreCase)
					&& pullRequest.RepositoryName.Equals(parsedPullRequest.Repository, StringComparison.InvariantCultureIgnoreCase)
					&& pullRequest.Number == parsedPullRequest.Number;
				pullRequest.RepositoryOwner = parsedPullRequest.Owner.ToLowerInvariant();
				pullRequest.RepositoryName = parsedPullRequest.Repository.ToLowerInvariant();
				pullRequest.Number = parsedPullRequest.Number;
				pullRequest.Url = parsedPullRequest.Url;
				if (!sameReference)
				{
					pullRequest.Title = null;
					pullRequest.State = PullRequestState.Open;
					pullRequest.IsDraft = false;
					pullRequest.LastCheckedAt = null;
					pullRequest.NextCheckAt = null;
					pullRequest.LastSuccessfulCheckAt = null;
					pullRequest.LastSyncOutcome = null;
					pullRequest.MergedAt = null;
					pullRequest.ClosedAt = null;
					pullRequest.CreatedAt = DateTimeOffset.UtcNow;
				}
			}

			var currentPullRequestUrl = parsedPullRequest?.Url;
			if (!string.Equals(previousPullRequestUrl, currentPullRequestUrl, StringComparison.Ordinal))
				AddAudit(implementation, "pull-request-reference-updated", "Updated manual GitHub pull request reference", previousPullRequestUrl, currentPullRequestUrl, source, actorDiscordUserId, actorName);

			if (status == ImplementationStatus.Released)
			{
				var latestRelease = implementation.Releases.OrderByDescending(release => release.ReleasedAt).FirstOrDefault();
				if (latestRelease is null || !string.Equals(latestRelease.Version, cleanVersion, StringComparison.OrdinalIgnoreCase))
					this._db.Releases.Add(new TrackedRelease { ImplementationId = implementation.Id, Version = cleanVersion!, ReleaseUrl = releaseUrl, RecordedByDiscordUserId = actorDiscordUserId });
				else
					latestRelease.ReleaseUrl = releaseUrl;
			}

			AuditManualImplementation(implementation, previousStatus, previousManualTracking, previousReference, cleanVersion, source, actorDiscordUserId, actorName);
		}

		implementation.UpdatedByDiscordUserId = actorDiscordUserId;
		implementation.UpdatedAt = DateTimeOffset.UtcNow;
		await this.SaveImplementationAsync(cancellationToken);
	}

	private static TrackedPullRequest CreateTrackedPullRequest(Guid implementationId, ParsedPullRequestUrl reference, bool draft)
		=> new()
		{
			ImplementationId = implementationId,
			RepositoryOwner = reference.Owner.ToLowerInvariant(),
			RepositoryName = reference.Repository.ToLowerInvariant(),
			Number = reference.Number,
			Url = reference.Url,
			State = PullRequestState.Open,
			IsDraft = draft
		};

	private static void ReplaceTrackedPullRequest(TrackedPullRequest target, TrackedPullRequest replacement)
	{
		target.RepositoryOwner = replacement.RepositoryOwner;
		target.RepositoryName = replacement.RepositoryName;
		target.Number = replacement.Number;
		CopyPullRequestSnapshot(target, replacement);
		target.CreatedAt = replacement.CreatedAt;
	}

	private static void AuditManualImplementation(FeatureImplementation implementation, ImplementationStatus previousStatus,
		bool previousManualTracking, string? previousReference, string? cleanVersion, string source, long? actorDiscordUserId, string? actorName)
	{
		var status = implementation.Status;
		if (previousStatus != status)
			AddStatusEvent(implementation, previousStatus, "manual-status", actorDiscordUserId);
		if (previousManualTracking != implementation.ManualTracking)
			AddAudit(implementation, "tracking-mode-changed", "Switched to manual status tracking", previousManualTracking ? "Manual" : "GitHub PR automation", "Manual", source, actorDiscordUserId, actorName);
		if (previousStatus != status || status == ImplementationStatus.Released)
			AddAudit(implementation, "manual-status", "Manually updated implementation status", previousStatus.ToString(), status == ImplementationStatus.Released ? $"{cleanVersion} · Released" : status.ToString(), source, actorDiscordUserId, actorName);
		if (!string.Equals(previousReference, implementation.ReferenceUrl, StringComparison.Ordinal))
			AddAudit(implementation, "commit-reference-updated", "Updated commit reference", previousReference, implementation.ReferenceUrl, source, actorDiscordUserId, actorName);
	}

	private static void CopyPullRequestSnapshot(TrackedPullRequest target, TrackedPullRequest snapshot)
	{
		target.Url = snapshot.Url;
		target.Title = snapshot.Title;
		target.State = snapshot.State;
		target.IsDraft = snapshot.IsDraft;
		target.LastCheckedAt = snapshot.LastCheckedAt;
		target.NextCheckAt = snapshot.NextCheckAt;
		target.LastSuccessfulCheckAt = snapshot.LastSuccessfulCheckAt;
		target.LastSyncOutcome = snapshot.LastSyncOutcome;
		target.MergedAt = snapshot.MergedAt;
		target.ClosedAt = snapshot.ClosedAt;
	}

	private static void CheckImplementationVersion(FeatureImplementation implementation, uint? expectedVersion)
	{
		if (expectedVersion is { } version && implementation.Version != version)
			throw new DbUpdateConcurrencyException("This implementation changed after the preview.");
	}

	private static void ApplyConfirmedNotes(FeatureImplementation implementation, string? notes, long? actorId, string? actorName, string source)
	{
		ValidateNotes(notes);
		ApplyNotes(implementation, notes, actorId, actorName, source);
	}

	private static void ValidateNotes(string? notes)
	{
		if (notes?.Length > 4000)
			throw new ArgumentException("Notes cannot exceed 4,000 characters.", nameof(notes));
	}

	private static void ApplyNotes(FeatureImplementation implementation, string? notes, long? actorId, string? actorName, string source)
	{
		var previous = implementation.Notes;
		implementation.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
		if (!string.Equals(previous, implementation.Notes, StringComparison.Ordinal))
			AddAudit(implementation, "notes-updated", "Updated the private implementation note", previous, implementation.Notes, source, actorId, actorName);
	}

	public async Task UpdateNotesAsync(Guid implementationId, string? notes, long? actorDiscordUserId, string? actorName = null, string source = "activity", uint? expectedVersion = null,
		CancellationToken cancellationToken = default)
	{
		ValidateNotes(notes);

		var implementation = await this.LoadImplementationAsync(implementationId, cancellationToken)
			?? throw new KeyNotFoundException("The implementation was not found.");
		CheckImplementationVersion(implementation, expectedVersion);
		ApplyNotes(implementation, notes, actorDiscordUserId, actorName, source);
		implementation.UpdatedByDiscordUserId = actorDiscordUserId;
		implementation.UpdatedAt = DateTimeOffset.UtcNow;
		await this.SaveImplementationAsync(cancellationToken);
	}

	public async Task SetManualImplementationAsync(Guid implementationId, ImplementationStatus status, string? version, string? commitUrl, long? actorDiscordUserId, string? actorName, string source = "activity", uint? expectedVersion = null,
		bool replaceNotes = false, string? notes = null, CancellationToken cancellationToken = default)
	{

		var implementation = await this.LoadImplementationAsync(implementationId, cancellationToken)
			?? throw new KeyNotFoundException("The implementation was not found.");
		CheckImplementationVersion(implementation, expectedVersion);
		var cleanVersion = version?.Trim();
		if (status == ImplementationStatus.Released && string.IsNullOrWhiteSpace(cleanVersion))
			throw new ArgumentException("Enter a release version when setting the status to Released.", nameof(version));
		if (cleanVersion?.Length > 100)
			throw new ArgumentException("release versions cannot exceed 100 characters.", nameof(version));

		string? normalizedCommitUrl = null;
		if (!string.IsNullOrWhiteSpace(commitUrl) && !TryParseGitHubCommitUrl(commitUrl, out normalizedCommitUrl))
			throw new ArgumentException("Enter a valid https://github.com/{owner}/{repository}/commit/{sha} URL.", nameof(commitUrl));

		var previousStatus = implementation.Status;
		var previousManualTracking = implementation.ManualTracking;
		var previousReference = implementation.ReferenceUrl;
		implementation.ManualTracking = true;
		implementation.ReferenceUrl = normalizedCommitUrl;
		implementation.Status = status;
		implementation.UpdatedByDiscordUserId = actorDiscordUserId;
		implementation.UpdatedAt = DateTimeOffset.UtcNow;

		if (status == ImplementationStatus.Released)
		{
			var latestRelease = implementation.Releases.OrderByDescending(release => release.ReleasedAt).FirstOrDefault();
			if (latestRelease is null || !string.Equals(latestRelease.Version, cleanVersion, StringComparison.OrdinalIgnoreCase))
				this._db.Releases.Add(new TrackedRelease { ImplementationId = implementation.Id, Version = cleanVersion!, RecordedByDiscordUserId = actorDiscordUserId });
		}

		AuditManualImplementation(implementation, previousStatus, previousManualTracking, previousReference, cleanVersion, source, actorDiscordUserId, actorName);

		if (replaceNotes)
			ApplyConfirmedNotes(implementation, notes, actorDiscordUserId, actorName, source);
		await this.SaveImplementationAsync(cancellationToken);
	}

	public async Task<IReadOnlyList<ImplementationAuditDto>> GetImplementationAuditAsync(Guid implementationId, CancellationToken cancellationToken = default)
	{
		var entries = await this._db.AuditEntries.AsNoTracking()
			.Where(entry => entry.ImplementationId == implementationId)
			.OrderByDescending(entry => entry.OccurredAt)
			.ThenByDescending(entry => entry.Id)
			.Take(100)
			.Select(entry => new { entry.EventType, entry.Summary, entry.PreviousValue, entry.NewValue, entry.Source, entry.ActorDiscordUserId, entry.ActorName, entry.OccurredAt })
			.ToListAsync(cancellationToken);
		return [.. entries.Select(entry => new ImplementationAuditDto(entry.EventType, entry.Summary, entry.PreviousValue, entry.NewValue, entry.Source, entry.ActorDiscordUserId?.ToString(CultureInfo.InvariantCulture), entry.ActorName, entry.OccurredAt))];
	}

	private async Task SaveImplementationAsync(CancellationToken cancellationToken)
	{
		await this._db.SaveChangesAsync(cancellationToken);
		await this.InvalidateTrackerAsync();
	}

	private async Task<FeatureImplementation?> LoadImplementationAsync(Guid implementationId, CancellationToken cancellationToken)
		=> await this._db.Implementations
			.Include(item => item.PullRequest)
			.Include(item => item.Releases)
			.FirstOrDefaultAsync(item => item.Id == implementationId, cancellationToken);

	private static void RecalculateStatus(FeatureImplementation implementation, ImplementationStatus previousStatus, string source, long? actorDiscordUserId)
	{
		var latestRelease = implementation.Releases.OrderByDescending(release => release.ReleasedAt).FirstOrDefault();
		var pullRequest = implementation.PullRequest;
		var hasCurrentPullRequest = pullRequest is not null
			&& (latestRelease is null || pullRequest.CreatedAt > latestRelease.ReleasedAt);

		implementation.Status = latestRelease is not null && !hasCurrentPullRequest
			? ImplementationStatus.Released
			: !hasCurrentPullRequest
				? ImplementationStatus.NotStarted
				: pullRequest!.State == PullRequestState.Open
					? pullRequest.IsDraft ? ImplementationStatus.InProgress : ImplementationStatus.InReview
					: pullRequest.State == PullRequestState.Merged
						? ImplementationStatus.ReadyForRelease
						: ImplementationStatus.NotStarted;

		implementation.UpdatedAt = DateTimeOffset.UtcNow;
		if (implementation.Status != previousStatus)
			AddStatusEvent(implementation, previousStatus, source, actorDiscordUserId);
	}

	private static void AddStatusEvent(FeatureImplementation implementation, ImplementationStatus previousStatus, string source, long? actorDiscordUserId)
		=> implementation.StatusEvents.Add(new ImplementationStatusEvent
		{
			PreviousStatus = previousStatus,
			NewStatus = implementation.Status,
			Source = source,
			ActorDiscordUserId = actorDiscordUserId
		});

	public static bool TryParseGitHubCommitUrl(string? value, out string? normalizedUrl)
	{
		normalizedUrl = null;
		if (!GitHubPullRequestClient.TryGetGitHubUri(value, out var uri))
			return false;

		var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
		if (segments.Length != 4
			|| !string.Equals(segments[2], "commit", StringComparison.OrdinalIgnoreCase)
			|| segments[0].Length > 100
			|| segments[1].Length > 100
			|| !IsGitHubCommitHash(segments[3]))
			return false;

		var repository = segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? segments[1][..^4] : segments[1];
		normalizedUrl = $"https://github.com/{segments[0]}/{repository}/commit/{segments[3]}";
		return true;
	}

	private static bool IsGitHubCommitHash(string? value)
		=> value is { Length: >= 4 and <= 40 } && value.All(Uri.IsHexDigit);

	private static void AddAudit(FeatureImplementation implementation, string eventType, string summary, string? previousValue, string? newValue, string source, long? actorDiscordUserId, string? actorName)
		=> implementation.AuditEntries.Add(CreateAudit(implementation.Id, eventType, summary, previousValue, newValue, source, actorDiscordUserId, actorName));

	private static ImplementationAuditEntry CreateAudit(Guid implementationId, string eventType, string summary, string? previousValue, string? newValue, string source, long? actorDiscordUserId, string? actorName)
		=> new()
		{
			ImplementationId = implementationId,
			EventType = eventType,
			Summary = summary,
			PreviousValue = previousValue,
			NewValue = newValue,
			Source = source,
			ActorDiscordUserId = actorDiscordUserId,
			ActorName = actorName
		};
}
