// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public sealed class PublicTrackerService(PublicTrackerDbContext db, TrackerReadCache cache, FeatureMediaStore mediaStore)
{
	private const string OverviewCacheKey = "public:catalogue:overview:v6";
	private static readonly string[] s_statusNames = Enum.GetNames<PublicImplementationStatus>();
	private static readonly JsonSerializerOptions s_pullRequestJsonOptions = new() { PropertyNameCaseInsensitive = true };
	private static readonly TimeSpan s_cacheLifetime = TimeSpan.FromMinutes(2);
	private readonly PublicTrackerDbContext _db = db;
	private readonly TrackerReadCache _cache = cache;
	private readonly FeatureMediaStore _mediaStore = mediaStore;
	private static readonly SemaphoreSlim[] s_fillGates = [.. Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1))];

	public async Task<PublicCatalogueOverviewDto> GetOverviewAsync(CancellationToken cancellationToken = default)
		=> (await this.GetCachedAsync(OverviewCacheKey, this.LoadOverviewAsync, cancellationToken))!;

	private async Task<PublicCatalogueOverviewDto?> LoadOverviewAsync(CancellationToken cancellationToken)
	{
		var rows = await this._db.Features.AsNoTracking()
			.OrderBy(row => row.Title)
			.ThenBy(row => row.LibraryName)
			.ToListAsync(cancellationToken);

		var features = rows.GroupBy(row => new { row.FeatureId, row.FeatureKey, row.Title, row.Description, row.Category, row.DiscordReleaseDate })
			.Select(group =>
			{
				var libraries = group.Where(HasLibraryStatus).ToList();
				var statusCounts = CountStatuses(libraries);
				var languageBreakdown = libraries.GroupBy(row => row.Language!, StringComparer.OrdinalIgnoreCase)
					.OrderBy(language => language.Key, StringComparer.OrdinalIgnoreCase)
					.Select(language =>
					{
						var counts = CountStatuses(language);
						return new PublicLanguageCountDto(language.Key, s_statusNames.ToDictionary(status => status, status => counts.GetValueOrDefault(status)));
					})
					.ToList();
				var summary = new PublicFeatureSummaryDto(group.Key.FeatureKey, group.Key.Title, PublicDescriptionText.FromMarkdown(group.Key.Description),
					group.Key.Category, group.Key.DiscordReleaseDate, libraries.Count);
				var stats = new PublicFeatureStatsDto(group.Key.FeatureKey,
					[.. s_statusNames.Select(status => new PublicStatusCountDto(status, statusCounts.GetValueOrDefault(status)))], languageBreakdown);
				return (Summary: summary, Stats: stats);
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
		return new PublicCatalogueOverviewDto([.. features.Select(item => item.Summary)], [.. features.Select(item => item.Stats)], features.Count, trackedLibraryCount, features.Sum(item => item.Summary.LibraryCount));
	}

	public Task<PublicFeatureDetailsDto?> GetFeatureDetailsAsync(string key, CancellationToken cancellationToken = default)
		=> key.Length > 120 ? Task.FromResult<PublicFeatureDetailsDto?>(null)
			: this.GetCachedAsync($"public:feature:{key}:detail:v12", token => this.LoadFeatureDetailsAsync(key, token), cancellationToken);

	private async Task<PublicFeatureDetailsDto?> LoadFeatureDetailsAsync(string key, CancellationToken cancellationToken)
	{
		var rows = await this._db.Features.AsNoTracking()
			.Where(row => row.FeatureKey == key)
			.OrderBy(row => row.LibraryName)
			.ToListAsync(cancellationToken);
		if (rows.Count is 0)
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
			$"{ApiV1.Public}/trackers/{Uri.EscapeDataString(key)}/media/{row.MediaId:D}")).ToList();
		return new PublicFeatureDetailsDto(first.FeatureKey, first.Title, PublicDescriptionText.FromMarkdown(first.Description), first.Description, first.Category, references, media,
			[.. rows.Where(HasLibraryStatus).Select(row => new PublicLibraryStatusDto(
				row.LibraryName!,
				row.Language!,
				row.RepositoryUrl,
				row.Status!,
				row.Version,
				row.PullRequestLink is null ? null : JsonSerializer.Deserialize<PublicPullRequestLink>(row.PullRequestLink, s_pullRequestJsonOptions),
				row.CommitUrl))]);
	}

	public async Task<PublicFeatureMediaFile?> GetPublicMediaAsync(string key, Guid mediaId, CancellationToken cancellationToken = default)
	{
		if (key.Length > 120)
			return null;

		var media = await this.GetCachedAsync($"public:feature:{key}:media:{mediaId:N}:v1", token => this._db.FeatureMedia.AsNoTracking()
			.Where(row => row.FeatureKey == key && row.MediaId == mediaId)
			.Select(row => new PublicMediaLocation(row.StorageKey, row.ContentType))
			.FirstOrDefaultAsync(token), cancellationToken);
		if (media is null)
			return null;

		var path = this._mediaStore.GetPath(media.StorageKey);
		return path is null ? null : new PublicFeatureMediaFile(path, media.ContentType);
	}

	private async Task<T?> GetCachedAsync<T>(string key, Func<CancellationToken, Task<T?>> load, CancellationToken cancellationToken) where T : class
	{
		var generation = await this._cache.GetRequiredPublicGenerationAsync(cancellationToken);
		// Publication changes rotate this stamp in the same PostgreSQL transaction,
		// independently of Redis and even when changes are made outside this process.
		var publication = await this._db.Database.SqlQuery<Guid>($"""SELECT "Revision" AS "Value" FROM public.public_tracker_cache_revision""")
			.SingleAsync(cancellationToken);
		key = $"{key}:{publication:N}";

		var cached = await this._cache.ReadAsync<T>(key, generation, null, cancellationToken, required: true);
		if (cached is not null)
			return cached;

		// Limit duplicate fills for the same key without keeping attacker-supplied keys in memory.
		var gate = s_fillGates[(uint)StringComparer.Ordinal.GetHashCode(key) % (uint)s_fillGates.Length];
		await gate.WaitAsync(cancellationToken);
		try
		{
			cached = await this._cache.ReadAsync<T>(key, generation, null, cancellationToken, required: true);
			if (cached is not null)
				return cached;

			var value = await load(cancellationToken);
			if (value is not null)
				await this._cache.WriteAsync(key, value, generation, s_cacheLifetime, null, cancellationToken, required: true);
			return value;
		}
		finally
		{
			gate.Release();
		}
	}

	private static Dictionary<string, int> CountStatuses(IEnumerable<PublicFeatureRow> libraries)
	{
		var counts = new Dictionary<string, int>(StringComparer.Ordinal);
		foreach (var library in libraries)
		{
			var status = library.Status!;
			counts[status] = counts.GetValueOrDefault(status) + 1;
		}
		return counts;
	}

	private static bool HasLibraryStatus(PublicFeatureRow row)
		=> row is { LibraryName: not null, Language: not null, Status: not null };

	private sealed record PublicMediaLocation(string StorageKey, string ContentType);
}

public enum PublicImplementationStatus { NotStarted, InProgress, InReview, ReadyForRelease, Released }
public sealed record PublicCatalogueOverviewDto(IReadOnlyList<PublicFeatureSummaryDto> Features, IReadOnlyList<PublicFeatureStatsDto> Stats, int FeatureCount, int LibraryCount, int ImplementationCount);
public sealed record PublicFeatureSummaryDto(string Key, string Title, string? Description, string? Category, DateOnly? DiscordReleaseDate, int LibraryCount);
public sealed record PublicFeatureStatsDto(string Key, IReadOnlyList<PublicStatusCountDto> StatusCounts, IReadOnlyList<PublicLanguageCountDto> LanguageBreakdown);
public sealed record PublicStatusCountDto(string Name, int Count);
public sealed record PublicLanguageCountDto(string Language, IReadOnlyDictionary<string, int> StatusCounts);
public sealed record PublicFeatureDetailsDto(string Key, string Title, string? Description, [property: JsonPropertyName("description_markdown")] string? DescriptionMarkdown, string? Category, IReadOnlyList<PublicFeatureReferenceDto> References, IReadOnlyList<PublicFeatureMediaDto> Media, IReadOnlyList<PublicLibraryStatusDto> Libraries);
public sealed record PublicFeatureReferenceDto(string Kind, string Url);
public sealed record PublicFeatureMediaDto(Guid Id, string Description, string ContentType, string Url);
public sealed record PublicFeatureMediaFile(string Path, string ContentType);
