// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public sealed class PublicTrackerService(PublicTrackerDbContext db, IDistributedCache cache, ILogger<PublicTrackerService> logger, TrackerWriteCoordinator writes, FeatureMediaStore mediaStore)
{
	private const string OverviewCacheKey = "public:catalogue:overview:v3";
	private static readonly JsonSerializerOptions s_pullRequestJsonOptions = new() { PropertyNameCaseInsensitive = true };
	private static readonly TimeSpan s_cacheLifetime = TimeSpan.FromMinutes(10);
	private readonly PublicTrackerDbContext _db = db;
	private readonly IDistributedCache _cache = cache;
	private readonly ILogger<PublicTrackerService> _logger = logger;
	private readonly TrackerWriteCoordinator _writes = writes;
	private readonly FeatureMediaStore _mediaStore = mediaStore;

	public Task<PublicCatalogueOverviewDto> GetOverviewAsync(CancellationToken cancellationToken = default)
		=> this.ReadCurrentAsync(revision => this.LoadOverviewAsync(revision, cancellationToken), cancellationToken);

	private async Task<PublicCatalogueOverviewDto> LoadOverviewAsync(long revision, CancellationToken cancellationToken)
	{
		var cached = await this.ReadAsync<PublicCatalogueOverviewDto>(OverviewCacheKey, cancellationToken);
		if (cached is not null)
		{
			var publishedKeys = await this._db.Features
				.Select(row => row.FeatureKey)
				.Distinct()
				.ToListAsync(cancellationToken);
			// Cache invalidation can race a public read. The view decides what is visible.
			if (publishedKeys.ToHashSet(StringComparer.Ordinal).SetEquals(cached.Features.Select(feature => feature.Key)))
				return cached;
		}

		var rows = await this._db.Features.AsNoTracking()
			.OrderBy(row => row.Title)
			.ThenBy(row => row.LibraryName)
			.ToListAsync(cancellationToken);

		var features = rows.GroupBy(row => new { row.FeatureId, row.FeatureKey, row.Title, row.Description, row.Category, row.DiscordReleaseDate })
			.Select(group =>
			{
				var libraries = group.Where(row => row.LibraryName is not null && row.Language is not null && row.Status is not null).ToList();
				var languageBreakdown = libraries.GroupBy(row => row.Language!, StringComparer.OrdinalIgnoreCase)
					.OrderBy(language => language.Key, StringComparer.OrdinalIgnoreCase)
					.Select(language => new PublicLanguageCountDto(language.Key, Enum.GetValues<PublicImplementationStatus>()
						.ToDictionary(status => status.ToString(), status => language.Count(row => row.Status == status.ToString()))))
					.ToList();
				var statusCounts = Enum.GetValues<PublicImplementationStatus>()
					.Select(status => new PublicStatusCountDto(status.ToString(), libraries.Count(row => row.Status == status.ToString())))
					.ToList();
				return (Summary: new PublicFeatureSummaryDto(group.Key.FeatureKey, group.Key.Title, group.Key.Description, group.Key.Category, group.Key.DiscordReleaseDate, libraries.Count), Stats: new PublicFeatureStatsDto(group.Key.FeatureKey, statusCounts, languageBreakdown));
			})
			.OrderByDescending(item => item.Summary.DiscordReleaseDate.HasValue)
			.ThenByDescending(item => item.Summary.DiscordReleaseDate)
			.ThenBy(item => item.Summary.Title)
			.ToList();

		var trackedLibraryCount = rows
			.Where(row => row.LibraryKey is not null)
			.Select(row => row.LibraryKey!)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.Count();
		var result = new PublicCatalogueOverviewDto([.. features.Select(item => item.Summary)], [.. features.Select(item => item.Stats)], features.Count, trackedLibraryCount, features.Sum(item => item.Summary.LibraryCount));
		await this.WriteAsync(OverviewCacheKey, result, revision, cancellationToken);
		return result;
	}

	public Task<PublicFeatureDetailsDto?> GetFeatureDetailsAsync(string key, CancellationToken cancellationToken = default)
		=> this.ReadCurrentAsync(revision => this.LoadFeatureDetailsAsync(key, revision, cancellationToken), cancellationToken);

	private async Task<PublicFeatureDetailsDto?> LoadFeatureDetailsAsync(string key, long revision, CancellationToken cancellationToken)
	{
		var cacheKey = $"public:feature:{key}:detail:v7";
		var cached = await this.ReadAsync<PublicFeatureDetailsDto>(cacheKey, cancellationToken);
		if (cached is not null)
			return await this._db.Features.AnyAsync(row => row.FeatureKey == key, cancellationToken) ? cached : null;

		var rows = await this._db.Features.AsNoTracking()
			.Where(row => row.FeatureKey == key)
			.OrderBy(row => row.LibraryName)
			.ToListAsync(cancellationToken);
		if (rows.Count == 0)
			return null;

		var first = rows[0];
		var references = await this._db.FeatureReferences.AsNoTracking()
			.Where(row => row.FeatureKey == key && row.Kind == nameof(FeatureReferenceKind.DocumentationPullRequest))
			.OrderBy(row => row.SortOrder)
			.Select(row => new PublicFeatureReferenceDto(row.Kind, row.Url))
			.ToListAsync(cancellationToken);
		var mediaRows = await this._db.FeatureMedia.AsNoTracking()
			.Where(row => row.FeatureKey == key)
			.OrderBy(row => row.SortOrder)
			.Select(row => new { row.MediaId, row.Description, row.ContentType })
			.ToListAsync(cancellationToken);
		var media = mediaRows.Select(row => new PublicFeatureMediaDto(row.MediaId, row.Description, row.ContentType,
			$"/api/v1/trackers/{Uri.EscapeDataString(key)}/media/{row.MediaId:D}")).ToList();
		var details = new PublicFeatureDetailsDto(first.FeatureKey, first.Title, first.Description, first.Category, references, media,
			[.. rows.Where(row => row.LibraryName is not null && row.Language is not null && row.Status is not null).Select(row => new PublicLibraryStatusDto(
				row.LibraryName!,
				row.Language!,
				row.RepositoryUrl,
				row.Status!,
				row.Version,
				row.PullRequestLink is null ? null : JsonSerializer.Deserialize<PublicPullRequestLink>(row.PullRequestLink, s_pullRequestJsonOptions),
				row.CommitUrl))]);
		await this.WriteAsync(cacheKey, details, revision, cancellationToken);
		return details;
	}

	public async Task<PublicFeatureMediaFile?> GetPublicMediaAsync(string key, Guid mediaId, CancellationToken cancellationToken = default)
	{
		var media = await this._db.FeatureMedia.AsNoTracking()
			.Where(row => row.FeatureKey == key && row.MediaId == mediaId)
			.Select(row => new { row.StorageKey, row.ContentType })
			.FirstOrDefaultAsync(cancellationToken);
		if (media is null)
			return null;

		var path = this._mediaStore.GetPath(media.StorageKey);
		return path is null ? null : new PublicFeatureMediaFile(path, media.ContentType);
	}

	private async Task<T> ReadCurrentAsync<T>(Func<long, Task<T>> load, CancellationToken cancellationToken)
	{
		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var revision = this._writes.Revision;
			var result = await load(revision);
			if (revision == this._writes.Revision)
				return result;
		}
	}

	private async Task<T?> ReadAsync<T>(string key, CancellationToken token)
	{
		try
		{
			var value = await this._cache.GetStringAsync(key, token);
			return value is null ? default : JsonSerializer.Deserialize<T>(value);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			this._logger.LogWarning(ex, "Redis cache read failed for public catalogue key {CacheKey}; reading the restricted public database view.", key);
			return default;
		}
	}

	private async Task WriteAsync<T>(string key, T value, long revision, CancellationToken token)
	{
		try
		{
			var payload = JsonSerializer.Serialize(value);
			await this._writes.RunExclusiveAsync(async () =>
			{
				if (revision == this._writes.Revision)
					await this._cache.SetStringAsync(key, payload, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = s_cacheLifetime }, token);
			}, token);
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			this._logger.LogWarning(ex, "Redis cache write failed for public catalogue key {CacheKey}.", key);
		}
	}
}

public enum PublicImplementationStatus { NotStarted, InProgress, InReview, ReadyForRelease, Released }
public sealed record PublicCatalogueOverviewDto(IReadOnlyList<PublicFeatureSummaryDto> Features, IReadOnlyList<PublicFeatureStatsDto> Stats, int FeatureCount, int LibraryCount, int ImplementationCount);
public sealed record PublicFeatureSummaryDto(string Key, string Title, string? Description, string? Category, DateOnly? DiscordReleaseDate, int LibraryCount);
public sealed record PublicFeatureStatsDto(string Key, IReadOnlyList<PublicStatusCountDto> StatusCounts, IReadOnlyList<PublicLanguageCountDto> LanguageBreakdown);
public sealed record PublicStatusCountDto(string Name, int Count);
public sealed record PublicLanguageCountDto(string Language, IReadOnlyDictionary<string, int> StatusCounts);
public sealed record PublicFeatureDetailsDto(string Key, string Title, string? Description, string? Category, IReadOnlyList<PublicFeatureReferenceDto> References, IReadOnlyList<PublicFeatureMediaDto> Media, IReadOnlyList<PublicLibraryStatusDto> Libraries);
public sealed record PublicFeatureReferenceDto(string Kind, string Url);
public sealed record PublicFeatureMediaDto(Guid Id, string Description, string ContentType, string Url);
public sealed record PublicFeatureMediaFile(string Path, string ContentType);
