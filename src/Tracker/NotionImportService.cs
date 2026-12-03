// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.RegularExpressions;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

internal sealed partial class NotionImportService(TrackerDbContext db, ActivityTrackingService notion, Config config, TrackerService tracker, TrackerWriteCoordinator writes, ILogger<NotionImportService> logger)
{
	private readonly TrackerDbContext _db = db;
	private readonly ActivityTrackingService _notion = notion;
	private readonly Config _config = config;
	private readonly TrackerService _tracker = tracker;
	private readonly TrackerWriteCoordinator _writes = writes;
	private readonly ILogger<NotionImportService> _logger = logger;

	public async Task<NotionImportResult> ImportOnceAsync(CancellationToken cancellationToken = default)
	{
		if (await this._db.Features.AnyAsync(cancellationToken))
			throw new InvalidOperationException("The tracker database already contains features. The one-time Notion import is only allowed on an empty database.");

		var sources = (this._config.NotionConfig.ImplementationTrackingConfig ?? [])
			.Select(notion => (Notion: notion, IsActive: true))
			.Concat((this._config.NotionConfig.DisabledImplementationTrackingConfig ?? [])
				.Select(notion => (Notion: notion, IsActive: false)))
			.Where(source => !string.IsNullOrWhiteSpace(source.Notion.PageId))
			.GroupBy(source => source.Notion.PageId, StringComparer.OrdinalIgnoreCase)
			.Select(group => group.First())
			.ToList();
		var details = new List<(TrackedNotionDetails Details, bool IsActive)>(sources.Count);
		foreach (var (notion, isActive) in sources)
		{
			var detail = await this._notion.GetTrackedNotionAsync(notion.PageId, forceRefresh: true, includeDisabled: true)
				?? throw new InvalidOperationException($"Could not read Notion tracker '{notion.Name}' ({notion.PageId}) for import.");
			details.Add((detail, isActive));
		}

		await using var transaction = await this._db.BeginCatalogWriteAsync(cancellationToken);
		if (await this._db.Features.AnyAsync(cancellationToken) || await this._db.Libraries.AnyAsync(cancellationToken))
			throw new InvalidOperationException("The tracker catalogue changed during import. The one-time import requires an empty database.");
		var librariesByKey = new Dictionary<string, TrackedLibrary>(StringComparer.OrdinalIgnoreCase);
		var featureKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var importedFeatures = new List<TrackedFeature>(details.Count);
		var implementationCount = 0;

		for (var order = 0; order < details.Count; order++)
		{
			var (source, isActive) = details[order];
			var sourceEditedAt = source.LastEditedAt is { } lastEdited
				? new DateTimeOffset(DateTime.SpecifyKind(lastEdited, DateTimeKind.Utc))
				: DateTimeOffset.UtcNow;
			var releaseDate = isActive && source.CreatedAt is { } createdAt
				? DateOnly.FromDateTime(DateTime.SpecifyKind(createdAt, DateTimeKind.Utc).AddDays(21))
				: (DateOnly?)null;
			var sourceId = Guid.TryParse(source.Id, out var parsedId) ? parsedId : Guid.NewGuid();
			var keyBase = ToKey(source.Title);
			var key = keyBase;
			if (!featureKeys.Add(key))
			{
				key = $"{keyBase}-{sourceId.ToString("N")[..8]}";
				featureKeys.Add(key);
			}

			var feature = new TrackedFeature
			{
				Id = sourceId,
				Key = key,
				Title = Limit(source.Title, 200),
				Description = source.Description,
				DiscordReleaseDate = releaseDate,
				ExternalReference = source.Id,
				SortOrder = order,
				IsActive = isActive
			};
			this._db.Features.Add(feature);
			importedFeatures.Add(feature);

			foreach (var row in source.Libraries)
			{
				var libraryKey = ToKey(row.Name);
				var repositoryUrl = isActive ? GetRepositoryUrlFromImplementationUrl(row.ImplementationUrl) : null;
				if (!librariesByKey.TryGetValue(libraryKey, out var library))
				{
					var roleId = this._config.DiscordConfig.LibraryRoleMapping
						.FirstOrDefault(pair => string.Equals(pair.Value, row.Name, StringComparison.OrdinalIgnoreCase)).Key;
					library = new TrackedLibrary
					{
						Key = libraryKey,
						Name = Limit(row.Name, 160),
						Language = Limit(row.Language, 80),
						RepositoryUrl = repositoryUrl,
						DiscordRoleId = roleId == 0 ? null : roleId.ToString(System.Globalization.CultureInfo.InvariantCulture),
						SortOrder = librariesByKey.Count
					};
					librariesByKey.Add(libraryKey, library);
					this._db.Libraries.Add(library);
				}
				else if (library.RepositoryUrl is null && repositoryUrl is not null)
				{
					library.RepositoryUrl = repositoryUrl;
				}

				var status = ParseStatus(row.Status);
				var implementation = new FeatureImplementation
				{
					Feature = feature,
					Library = library,
					Status = status,
					Notes = row.Notes,
					ReferenceUrl = row.ImplementationUrl,
					CreatedAt = DateTimeOffset.UtcNow,
					UpdatedAt = sourceEditedAt
				};
				feature.Implementations.Add(implementation);
				implementationCount++;

				if (!string.IsNullOrWhiteSpace(row.ImplementationUrl)
					&& GitHubPullRequestClient.TryParsePullRequestUrl(row.ImplementationUrl, out var parsedPullRequest)
					&& parsedPullRequest is not null)
				{
					var state = status == ImplementationStatus.ReadyForRelease
						? PullRequestState.Merged
						: status == ImplementationStatus.Released
							? PullRequestState.Merged
							: PullRequestState.Open;
					implementation.PullRequest = new TrackedPullRequest
					{
						RepositoryOwner = parsedPullRequest.Owner.ToLowerInvariant(),
						RepositoryName = parsedPullRequest.Repository.ToLowerInvariant(),
						Number = parsedPullRequest.Number,
						Url = parsedPullRequest.Url,
						State = state,
						IsDraft = status == ImplementationStatus.InProgress,
						MergedAt = state == PullRequestState.Merged ? sourceEditedAt : null,
						CreatedAt = status == ImplementationStatus.Released ? sourceEditedAt.AddSeconds(-1) : DateTimeOffset.UtcNow
					};
				}

				if (status == ImplementationStatus.Released)
					implementation.Releases.Add(new TrackedRelease
					{
						Version = string.IsNullOrWhiteSpace(row.Version) ? "unspecified" : Limit(row.Version, 100),
						ReleasedAt = sourceEditedAt
					});

				implementation.StatusEvents.Add(new ImplementationStatusEvent
				{
					PreviousStatus = null,
					NewStatus = status,
					Source = "notion-import"
				});
			}
		}

		await this._writes.CommitAsync(async () =>
		{
			var saved = await this._db.SaveChangesAsync(cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return saved;
		}, cancellationToken);
		foreach (var feature in importedFeatures)
			await this._tracker.InvalidateFeatureAsync(feature.Key, feature.Id, cancellationToken);
		this._logger.LogInformation("Imported {FeatureCount} features, {LibraryCount} libraries, and {ImplementationCount} implementation records from Notion.", details.Count, librariesByKey.Count, implementationCount);
		return new(details.Count, librariesByKey.Count, implementationCount);
	}

	private static ImplementationStatus ParseStatus(string? status)
		=> status?.Trim().ToLowerInvariant() switch
		{
			"in progress" => ImplementationStatus.InProgress,
			"in review" or "ready for review" => ImplementationStatus.InReview,
			"ready for release" => ImplementationStatus.ReadyForRelease,
			"released" => ImplementationStatus.Released,
			_ => ImplementationStatus.NotStarted
		};

	private static string ToKey(string value)
	{
		var key = KeyRegex().Replace(value.Trim().ToLowerInvariant(), "-").Trim('-');
		return string.IsNullOrWhiteSpace(key) ? Guid.NewGuid().ToString("N") : Limit(key, 120);
	}

	private static string? GetRepositoryUrlFromImplementationUrl(string? value)
	{
		if (GitHubPullRequestClient.TryParsePullRequestUrl(value, out var pullRequest) && pullRequest is not null)
			return $"https://github.com/{pullRequest.Owner.ToLowerInvariant()}/{pullRequest.Repository.ToLowerInvariant()}";

		if (!TrackerService.TryParseGitHubCommitUrl(value, out _) || !Uri.TryCreate(value, UriKind.Absolute, out var uri))
			return null;

		var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
		var repository = segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase)
			? segments[1][..^4]
			: segments[1];
		return $"https://github.com/{segments[0].ToLowerInvariant()}/{repository.ToLowerInvariant()}";
	}

	private static string Limit(string? value, int maximumLength)
	{
		var trimmed = value?.Trim();
		return string.IsNullOrWhiteSpace(trimmed) ? "Unspecified" : trimmed.Length <= maximumLength ? trimmed : trimmed[..maximumLength];
	}

	[GeneratedRegex("[^a-z0-9.+-]+")]
	private static partial Regex KeyRegex();
}

public sealed record NotionImportResult(int Features, int Libraries, int Implementations);
