// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Globalization;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public sealed partial class TrackerService(TrackerDbContext db, GitHubPullRequestClient gitHub, IDistributedCache cache, ILogger<TrackerService> logger, Config config, TrackerWriteCoordinator writes, TrackerUpdates updates, FeatureMediaStore mediaStore)
{
	private static readonly TimeSpan s_cacheLifetime = TimeSpan.FromMinutes(2);
	private static readonly JsonSerializerOptions s_cacheOptions = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
	private readonly TrackerDbContext _db = db;
	private readonly GitHubPullRequestClient _gitHub = gitHub;
	private readonly IDistributedCache _cache = cache;
	private readonly ILogger<TrackerService> _logger = logger;
	private readonly Config _config = config;
	private readonly TrackerWriteCoordinator _writes = writes;
	private readonly TrackerUpdates _updates = updates;
	private readonly FeatureMediaStore _mediaStore = mediaStore;

	private Task<int> SaveChangesAsync(CancellationToken cancellationToken)
		=> this._writes.CommitAsync(() => this._db.SaveChangesAsync(cancellationToken), cancellationToken);

	private Task<int> CommitWriteAsync(IDbContextTransaction transaction, CancellationToken cancellationToken)
		=> this._writes.CommitAsync(async () =>
		{
			var saved = await this._db.SaveChangesAsync(cancellationToken);
			await transaction.CommitAsync(cancellationToken);
			return saved;
		}, cancellationToken);

	public async Task<IReadOnlyList<FeatureSummaryDto>> GetFeaturesAsync(bool includeUnpublished = true, CancellationToken cancellationToken = default)
	{
		var cacheKey = $"tracker:features:{(includeUnpublished ? "all" : "public")}:v2";
		var cached = await this.TryReadCacheAsync<IReadOnlyList<FeatureSummaryDto>>(cacheKey, cancellationToken);
		if (cached is not null)
			return cached;

		var revision = this._writes.Revision;
		var features = await this._db.Features.AsNoTracking()
			.Where(feature => feature.IsActive && (includeUnpublished || feature.IsPublic))
			.OrderByDescending(feature => feature.DiscordReleaseDate ?? DateOnly.FromDateTime(feature.CreatedAt.UtcDateTime))
			.ThenByDescending(feature => feature.SortOrder)
			.ThenBy(feature => feature.Title)
			.Select(feature => new FeatureSummaryDto(
				feature.Id,
				feature.Key,
				$"feature-{feature.Id:N}".ToLowerInvariant(),
				feature.Title,
				feature.Description,
				feature.Category,
				feature.DiscordReleaseDate,
				feature.Implementations.Count(implementation => implementation.Status != ImplementationStatus.Released),
				feature.Implementations.Count(implementation => implementation.Status == ImplementationStatus.Released)))
			.ToListAsync(cancellationToken);
		await this.TryWriteCacheAsync(cacheKey, features, revision, cancellationToken);
		return features;
	}

	public async Task<IReadOnlyList<LibraryFeatureStatusDto>> GetLibraryStatusesAsync(string libraryName, CancellationToken cancellationToken = default)
	{
		var normalizedName = libraryName.ToLowerInvariant();
		var rows = await this._db.Implementations.AsNoTracking()
			.Where(implementation => implementation.Feature.IsActive && implementation.Library.IsActive
				&& implementation.Library.Name.ToLower() == normalizedName)
			.OrderBy(implementation => implementation.Feature.SortOrder)
			.ThenBy(implementation => implementation.Feature.Title)
			.Select(implementation => new { implementation.Feature.Title, implementation.Status })
			.ToListAsync(cancellationToken);
		return [.. rows.Select(row => new LibraryFeatureStatusDto(row.Title, GetStatusLabel(row.Status)))];
	}

	public async Task<FeatureDetailsDto?> GetFeatureAsync(string key, bool includeUnpublished = true, CancellationToken cancellationToken = default)
	{
		var cacheKey = GetFeatureDetailsCacheKey(key, includeUnpublished);
		var featureId = Guid.TryParse(key, out var parsedFeatureId) ? parsedFeatureId : Guid.Empty;
		if (!includeUnpublished && !await this._db.Features.AsNoTracking().AnyAsync(
			item => item.IsActive && item.IsPublic && (item.Key == key || item.Id == featureId),
			cancellationToken))
			return null;

		var cached = await this.TryReadCacheAsync<FeatureDetailsDto>(cacheKey, cancellationToken);
		if (cached is not null)
			return cached;

		var revision = this._writes.Revision;
		var feature = await this._db.Features.AsNoTracking()
			.AsSplitQuery()
			.Include(item => item.References)
			.Include(item => item.Media)
			.Include(item => item.Implementations).ThenInclude(item => item.Library)
			.Include(item => item.Implementations).ThenInclude(item => item.PullRequest)
			.Include(item => item.Implementations).ThenInclude(item => item.Releases)
			.FirstOrDefaultAsync(item => item.IsActive && (item.Key == key || item.Id == featureId), cancellationToken);
		if (feature is null)
			return null;

		var libraries = feature.Implementations
			.OrderBy(implementation => implementation.Library.Name)
			.Select(implementation => new ImplementationDto(
				implementation.Id,
				implementation.Library.Key,
				implementation.Library.Name,
				implementation.Library.Language,
				implementation.Library.RepositoryUrl,
				GetStatusLabel(implementation.Status),
				implementation.Notes,
				implementation.ManualTracking,
				implementation.Releases.OrderByDescending(release => release.ReleasedAt).Select(release => release.Version).FirstOrDefault(),
				implementation.PullRequest?.Url ?? implementation.ReferenceUrl,
				TryParseGitHubCommitUrl(implementation.ReferenceUrl, out var commitUrl) ? commitUrl : null,
				[.. implementation.Releases.OrderByDescending(release => release.ReleasedAt).Select(release => new ReleaseDto(release.Version, release.ReleaseUrl, release.ReleasedAt))],
				implementation.PullRequest is { } pullRequest
					? new PullRequestDto(pullRequest.Url, pullRequest.Title, pullRequest.State, pullRequest.IsDraft, pullRequest.MergedAt)
					: null,
				implementation.Version,
				implementation.Library.Version))
			.ToList();

		var statusCounts = Enum.GetValues<ImplementationStatus>()
			.Select(status => new StatusCountDto(GetStatusLabel(status), libraries.Count(library => library.Status == GetStatusLabel(status))))
			.ToList();
		var languageCounts = libraries.GroupBy(library => library.Language, StringComparer.OrdinalIgnoreCase)
			.OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
			.Select(group => new LanguageCountDto(group.Key, Enum.GetValues<ImplementationStatus>()
				.ToDictionary(GetStatusLabel, status => group.Count(library => library.Status == GetStatusLabel(status)))))
			.ToList();

		var details = new FeatureDetailsDto(feature.Id, feature.Key, $"feature-{feature.Id:N}".ToLowerInvariant(), feature.Title, feature.Description, feature.Category, feature.DocumentationUrl, feature.UpdatedAt, feature.IsPublic ? BuildPublicPageUrl(this._config.DiscordConfig.PublicHost, feature.Key) : null, statusCounts, languageCounts, libraries,
			[.. feature.References.OrderBy(reference => reference.SortOrder).Select(reference => new FeatureReferenceDto(reference.Kind.ToString(), reference.Url))],
			[.. feature.Media.Where(media => includeUnpublished || media.IsPublic).OrderBy(media => media.SortOrder).Select(media => ToFeatureMediaDto(feature.Id, media))]);
		await this.TryWriteCacheAsync(cacheKey, details, revision, cancellationToken);
		return details;
	}

	public async Task<IReadOnlyDictionary<string, string[]>> GetPendingWorkAsync(IEnumerable<string> allowedLibraries, bool includeUnpublished, CancellationToken cancellationToken = default)
	{
		var libraryFilter = allowedLibraries.ToHashSet(StringComparer.OrdinalIgnoreCase);
		if (libraryFilter.Count == 0)
			return new Dictionary<string, string[]>();

		var cacheKey = $"tracker:pending-work:{(includeUnpublished ? "all" : "public")}:v1";
		var pending = await this.TryReadCacheAsync<Dictionary<string, string[]>>(cacheKey, cancellationToken);
		if (pending is null)
		{
			var revision = this._writes.Revision;
			var rows = await this._db.Implementations.AsNoTracking()
				.Where(item => item.Feature.IsActive && item.Library.IsActive && item.Status != ImplementationStatus.Released && (includeUnpublished || item.Feature.IsPublic))
				.Select(item => new { item.FeatureId, item.Library.Name })
				.ToListAsync(cancellationToken);
			pending = rows.GroupBy(item => item.FeatureId.ToString())
				.ToDictionary(group => group.Key, group => group.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
			await this.TryWriteCacheAsync(cacheKey, pending, revision, cancellationToken);
		}

		return pending.Where(entry => entry.Value.Any(libraryFilter.Contains))
			.ToDictionary(entry => entry.Key, entry => entry.Value.Where(libraryFilter.Contains).ToArray());
	}

	public Task<bool> IsImplementationVisibleAsync(Guid implementationId, bool includeUnpublished, CancellationToken cancellationToken = default)
	{
		return this._db.Implementations.AsNoTracking().AnyAsync(implementation =>
			implementation.Id == implementationId
			&& implementation.Feature.IsActive
			&& implementation.Library.IsActive
			&& (includeUnpublished || implementation.Feature.IsPublic), cancellationToken);
	}

	public async Task<LibraryCreationResult> CreateLibraryAsync(string name, string repositoryUrl, long actorDiscordUserId, string actorName, CancellationToken cancellationToken = default)
	{
		var cleanName = name.Trim();
		if (string.IsNullOrWhiteSpace(cleanName) || cleanName.Length > 160)
			throw new ArgumentException("A library name of 1–160 characters is required.", nameof(name));

		var repository = await this._gitHub.GetRepositoryInfoAsync(repositoryUrl, cancellationToken);
		await using var transaction = await this._db.BeginCatalogWriteAsync(cancellationToken);
		var normalizedName = cleanName.ToLowerInvariant();
		if (await this._db.Libraries.AnyAsync(library => library.Name.ToLower() == normalizedName, cancellationToken))
			throw new InvalidOperationException("A library with that name is already tracked.");

		var normalizedRepositoryUrl = repository.Url.ToLowerInvariant();
		if (await this._db.Libraries.AnyAsync(library => library.RepositoryUrl != null && library.RepositoryUrl.ToLower() == normalizedRepositoryUrl, cancellationToken))
			throw new InvalidOperationException("That GitHub repository is already tracked.");

		var id = Guid.NewGuid();
		var key = CleanNameRegex().Replace(cleanName.ToLowerInvariant(), "-").Trim('-');
		if (string.IsNullOrWhiteSpace(key))
			key = id.ToString("N");
		key = key.Length > 110 ? key[..110].TrimEnd('-') : key;
		if (await this._db.Libraries.AnyAsync(library => library.Key == key, cancellationToken))
			key = $"{key}-{id.ToString("N")[..8]}";

		var sortOrder = (await this._db.Libraries.Select(library => (int?)library.SortOrder).MaxAsync(cancellationToken) ?? -1) + 1;
		var library = new TrackedLibrary
		{
			Id = id,
			Key = key,
			Name = cleanName,
			Language = repository.Language,
			RepositoryUrl = repository.Url,
			SortOrder = sortOrder
		};

		var features = await this._db.Features.OrderBy(feature => feature.SortOrder).ThenBy(feature => feature.Title).ToListAsync(cancellationToken);
		foreach (var feature in features)
		{
			var implementation = new FeatureImplementation
			{
				Feature = feature,
				Library = library,
				Status = ImplementationStatus.NotStarted
			};
			implementation.StatusEvents.Add(new ImplementationStatusEvent
			{
				NewStatus = ImplementationStatus.NotStarted,
				Source = "library-added",
				ActorDiscordUserId = actorDiscordUserId
			});
			implementation.AuditEntries.Add(new ImplementationAuditEntry
			{
				EventType = "library-added",
				Summary = "Added library to feature tracking",
				NewValue = $"{cleanName} — Not Started",
				Source = "discord-command",
				ActorDiscordUserId = actorDiscordUserId,
				ActorName = actorName
			});
			library.Implementations.Add(implementation);
		}

		this._db.Libraries.Add(library);
		await this.CommitWriteAsync(transaction, cancellationToken);
		await this.InvalidateAllFeaturesAsync(cancellationToken);
		return new LibraryCreationResult(library.Name, library.Language, library.RepositoryUrl!, features.Count);
	}

	public async Task<IReadOnlyList<TrackedLibraryOptionDto>> GetActiveLibrariesForManagementAsync(CancellationToken cancellationToken = default)
	{
		return await this._db.Libraries.AsNoTracking()
			.Where(library => library.IsActive)
			.OrderBy(library => library.Name)
			.Select(library => new TrackedLibraryOptionDto(library.Key, library.Name))
			.ToListAsync(cancellationToken);
	}

	public async Task<LibraryRemovalResult> DeactivateLibraryAsync(string libraryKey, long actorDiscordUserId, string actorName, CancellationToken cancellationToken = default)
	{
		await using var transaction = await this._db.BeginCatalogWriteAsync(cancellationToken);
		var library = await this._db.Libraries
			.Include(item => item.Implementations)
			.FirstOrDefaultAsync(item => item.Key == libraryKey, cancellationToken)
			?? throw new KeyNotFoundException("The library was not found.");

		if (!library.IsActive)
			throw new InvalidOperationException("That library is already inactive.");

		library.IsActive = false;
		library.UpdatedAt = DateTimeOffset.UtcNow;
		foreach (var implementation in library.Implementations)
			AddAudit(implementation, "library-deactivated", "Removed library from active tracking", "Active", "Inactive", "discord-command", actorDiscordUserId, actorName);

		await this.CommitWriteAsync(transaction, cancellationToken);
		await this.InvalidateAllFeaturesAsync(cancellationToken);
		return new LibraryRemovalResult(library.Name, library.Implementations.Count);
	}

	public async Task<LibraryRepositoryUpdateResult> UpdateLibraryRepositoryUrlAsync(string libraryKey, string? repositoryUrl, long? actorDiscordUserId, string? actorName, CancellationToken cancellationToken = default)
	{
		var library = await this._db.Libraries
			.Include(item => item.Implementations)
			.FirstOrDefaultAsync(item => item.Key == libraryKey, cancellationToken)
			?? throw new KeyNotFoundException("The library was not found.");

		string? normalizedUrl = null;
		if (!string.IsNullOrWhiteSpace(repositoryUrl))
		{
			if (!GitHubPullRequestClient.TryParseRepositoryUrl(repositoryUrl.Trim(), out var parsed) || parsed is null)
				throw new ArgumentException("Enter a valid https://github.com/{owner}/{repository} URL.", nameof(repositoryUrl));
			normalizedUrl = $"https://github.com/{parsed.Owner.ToLowerInvariant()}/{parsed.Name.ToLowerInvariant()}";
			if (await this._db.Libraries.AnyAsync(item => item.Id != library.Id
				&& item.RepositoryUrl != null
				&& item.RepositoryUrl.ToLower() == normalizedUrl, cancellationToken))
				throw new InvalidOperationException("That GitHub repository is already assigned to another library.");
		}

		if (string.Equals(library.RepositoryUrl, normalizedUrl, StringComparison.OrdinalIgnoreCase))
			return new LibraryRepositoryUpdateResult(library.Name, library.RepositoryUrl, library.Implementations.Count, false);

		var previousUrl = library.RepositoryUrl;
		library.RepositoryUrl = normalizedUrl;
		library.UpdatedAt = DateTimeOffset.UtcNow;
		foreach (var implementation in library.Implementations)
			AddAudit(implementation, "library-repository-updated", "Updated library GitHub repository URL", previousUrl, normalizedUrl, "activity", actorDiscordUserId, actorName);

		await this.SaveChangesAsync(cancellationToken);
		await this.InvalidateAllFeaturesAsync(cancellationToken);
		return new LibraryRepositoryUpdateResult(library.Name, library.RepositoryUrl, library.Implementations.Count, true);
	}

	public async Task<FeatureSummaryDto> CreateFeatureAsync(string title, string? description, DateOnly? discordReleaseDate = null, bool isActive = false, bool isPublic = false, IReadOnlyList<FeatureReferenceInput>? references = null, CancellationToken cancellationToken = default)
	{
		var cleanTitle = title.Trim();
		if (string.IsNullOrWhiteSpace(cleanTitle) || cleanTitle.Length > 200)
			throw new ArgumentException("A feature title of 1–200 characters is required.", nameof(title));
		if (description?.Length > 5000)
			throw new ArgumentException("Feature descriptions cannot exceed 5,000 characters.", nameof(description));

		var normalizedReferences = NormalizeFeatureReferences(references);
		await using var transaction = await this._db.BeginCatalogWriteAsync(cancellationToken);
		var id = Guid.NewGuid();
		var keyBase = CleanTitleREgex().Replace(cleanTitle.ToLowerInvariant(), "-").Trim('-');
		if (string.IsNullOrWhiteSpace(keyBase))
			keyBase = id.ToString("N");
		keyBase = keyBase.Length > 110 ? keyBase[..110].TrimEnd('-') : keyBase;
		var key = keyBase;
		if (await this._db.Features.AnyAsync(feature => feature.Key == key, cancellationToken))
			key = $"{keyBase}-{id.ToString("N")[..8]}";

		var sortOrder = (await this._db.Features.Select(feature => (int?)feature.SortOrder).MaxAsync(cancellationToken) ?? -1) + 1;
		var feature = new TrackedFeature
		{
			Id = id,
			Key = key,
			Title = cleanTitle,
			Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
			DiscordReleaseDate = discordReleaseDate,
			IsActive = isActive,
			IsPublic = isPublic,
			SortOrder = sortOrder
		};
		feature.References.AddRange(normalizedReferences.Select((reference, index) => new TrackedFeatureReference
		{
			Kind = reference.Kind,
			Url = reference.Url,
			SortOrder = index
		}));
		var libraries = await this._db.Libraries.Where(library => library.IsActive).OrderBy(library => library.SortOrder).ToListAsync(cancellationToken);
		foreach (var library in libraries)
		{
			var implementation = new FeatureImplementation { Feature = feature, Library = library };
			implementation.StatusEvents.Add(new ImplementationStatusEvent { NewStatus = ImplementationStatus.NotStarted, Source = "feature-created" });
			feature.Implementations.Add(implementation);
		}

		this._db.Features.Add(feature);
		await this.CommitWriteAsync(transaction, cancellationToken);
		await this.InvalidateFeatureAsync(feature.Key, feature.Id, cancellationToken);
		return new FeatureSummaryDto(feature.Id, feature.Key, $"feature-{feature.Id:N}".ToLowerInvariant(), feature.Title, feature.Description, feature.Category, feature.DiscordReleaseDate, feature.Implementations.Count, 0);
	}

	public async Task<IReadOnlyList<FeatureVisibilityDto>> GetFeatureVisibilityAsync(CancellationToken cancellationToken = default)
	{
		var features = await this._db.Features.AsNoTracking()
			.Include(feature => feature.References)
			.Include(feature => feature.Media)
			.OrderByDescending(feature => feature.DiscordReleaseDate ?? DateOnly.FromDateTime(feature.CreatedAt.UtcDateTime))
			.ThenByDescending(feature => feature.SortOrder)
			.ThenBy(feature => feature.Title)
			.ToListAsync(cancellationToken);
		return [.. features.Select(feature => new FeatureVisibilityDto(feature.Id, feature.Title, feature.Description, feature.DiscordReleaseDate, feature.IsActive, feature.IsPublic,
			[.. feature.References.OrderBy(reference => reference.SortOrder).Select(reference => new FeatureReferenceDto(reference.Kind.ToString(), reference.Url))],
			[.. feature.Media.OrderBy(media => media.SortOrder).Select(media => ToFeatureMediaDto(feature.Id, media))]))];
	}

	public async Task UpdateFeatureMetadataAsync(Guid featureId, string title, string? description, DateOnly? discordReleaseDate, bool isActive, bool isPublic, IReadOnlyList<FeatureReferenceInput>? references = null, CancellationToken cancellationToken = default)
	{
		var cleanTitle = title.Trim();
		if (string.IsNullOrWhiteSpace(cleanTitle) || cleanTitle.Length > 200)
			throw new ArgumentException("A feature title of 1–200 characters is required.", nameof(title));
		if (description?.Length > 5000)
			throw new ArgumentException("Feature descriptions cannot exceed 5,000 characters.", nameof(description));
		var normalizedReferences = references is null ? null : NormalizeFeatureReferences(references);
		var featureKey = await this._writes.RunExclusiveAsync(async () =>
		{
			var feature = await this._db.Features.Include(item => item.References).FirstOrDefaultAsync(item => item.Id == featureId, cancellationToken)
				?? throw new KeyNotFoundException("The feature was not found.");
			feature.Title = cleanTitle;
			feature.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
			feature.DiscordReleaseDate = discordReleaseDate;
			feature.IsActive = isActive;
			feature.IsPublic = isPublic;
			if (normalizedReferences is not null)
			{
				var existingReferences = feature.References.ToDictionary(reference => reference.Kind);
				var referencesByKind = normalizedReferences.ToDictionary(reference => reference.Kind);
				foreach (var existing in feature.References.Where(reference => !referencesByKind.ContainsKey(reference.Kind)).ToArray())
					feature.References.Remove(existing);

				for (var index = 0; index < normalizedReferences.Length; index++)
				{
					var (kind, url) = normalizedReferences[index];
					if (existingReferences.TryGetValue(kind, out var existing))
					{
						existing.Url = url;
						existing.SortOrder = index;
						continue;
					}

					this._db.FeatureReferences.Add(new TrackedFeatureReference
					{
						FeatureId = featureId,
						Kind = kind,
						Url = url,
						SortOrder = index
					});
				}
			}
			feature.UpdatedAt = DateTimeOffset.UtcNow;
			await this._db.SaveChangesAsync(cancellationToken);
			this._writes.RecordWrite();
			return feature.Key;
		}, cancellationToken);
		await this.InvalidateFeatureAsync(featureKey, featureId, cancellationToken);
	}

	public async Task<FeatureMediaDto> AddFeatureMediaAsync(Guid featureId, string description, string contentType, long contentLength, Stream content, bool isPublic = false, CancellationToken cancellationToken = default)
	{
		if (description.Trim().Length is < 1 or > 300)
			throw new ArgumentException("Provide a description of 1–300 characters for this media.", nameof(description));
		var signature = new byte[12];
		var signatureLength = 0;
		while (signatureLength < signature.Length)
		{
			var read = await content.ReadAsync(signature.AsMemory(signatureLength), cancellationToken);
			if (read == 0)
				break;
			signatureLength += read;
		}
		var extension = GetValidatedMediaExtension(contentType, signature.AsSpan(0, signatureLength), out var normalizedContentType, out var maxSize);
		if (contentLength is < 1 || contentLength > maxSize)
			throw new ArgumentException($"This media file must be {maxSize / (1024 * 1024)} MB or smaller.", nameof(content));
		// Do not hold a database lock during the upload. Check the cap under the
		// per-feature lock and remove the staged object if the database rejects it.
		var storageKey = await this._mediaStore.SaveAsync(content, signature.AsMemory(0, signatureLength), contentLength, maxSize, extension, cancellationToken);
		TrackedFeature feature;
		TrackedFeatureMedia media;
		try
		{
			await using var transaction = await this._db.BeginGalleryWriteAsync(featureId, cancellationToken);
			feature = await this._db.Features.Include(item => item.Media)
				.FirstOrDefaultAsync(item => item.Id == featureId, cancellationToken)
				?? throw new KeyNotFoundException("The tracker was not found.");
			if (feature.Media.Count >= 8)
				throw new ArgumentException("A tracker can have up to eight gallery items.", nameof(featureId));

			media = new TrackedFeatureMedia
			{
				FeatureId = featureId,
				StorageKey = storageKey,
				ContentType = normalizedContentType,
				Description = description.Trim(),
				IsPublic = isPublic,
				SortOrder = feature.Media.Select(item => item.SortOrder).DefaultIfEmpty(-1).Max() + 1
			};
			this._db.FeatureMedia.Add(media);
			await this.CommitWriteAsync(transaction, cancellationToken);
		}
		catch
		{
			await this._mediaStore.DeleteAsync(storageKey);
			throw;
		}
		await this.InvalidateFeatureAsync(feature.Key, feature.Id, cancellationToken);
		return ToFeatureMediaDto(featureId, media);
	}

	public async Task DeleteFeatureMediaAsync(Guid featureId, Guid mediaId, CancellationToken cancellationToken = default)
	{
		var media = await this._db.FeatureMedia.Include(item => item.Feature)
			.FirstOrDefaultAsync(item => item.Id == mediaId && item.FeatureId == featureId, cancellationToken)
			?? throw new KeyNotFoundException("The tracker media item was not found.");
		this._db.FeatureMedia.Remove(media);
		await this.SaveChangesAsync(cancellationToken);
		await this.InvalidateFeatureAsync(media.Feature.Key, media.Feature.Id, cancellationToken);
		await this._mediaStore.DeleteAsync(media.StorageKey);
	}

	public async Task SetFeatureMediaPublicAsync(Guid featureId, Guid mediaId, bool isPublic, CancellationToken cancellationToken = default)
	{
		var media = await this._db.FeatureMedia.Include(item => item.Feature)
			.FirstOrDefaultAsync(item => item.Id == mediaId && item.FeatureId == featureId, cancellationToken)
			?? throw new KeyNotFoundException("The tracker attachment was not found.");
		if (media.IsPublic == isPublic)
			return;

		media.IsPublic = isPublic;
		media.Feature.UpdatedAt = DateTimeOffset.UtcNow;
		await this.SaveChangesAsync(cancellationToken);
		await this.InvalidateFeatureAsync(media.Feature.Key, media.Feature.Id, cancellationToken);
	}

	public async Task<FeatureMediaFile?> GetFeatureMediaAsync(Guid featureId, Guid mediaId, bool includeUnpublished, CancellationToken cancellationToken = default)
	{
		var media = await this._db.FeatureMedia.AsNoTracking()
			.Where(item => item.Id == mediaId && item.FeatureId == featureId && item.Feature.IsActive && (includeUnpublished || (item.IsPublic && item.Feature.IsPublic)))
			.Select(item => new { item.StorageKey, item.ContentType })
			.FirstOrDefaultAsync(cancellationToken);
		if (media is null)
			return null;
		var path = this._mediaStore.GetPath(media.StorageKey);
		return path is null ? null : new FeatureMediaFile(path, media.ContentType);
	}

	public async Task SetFeaturePublicAsync(Guid featureId, bool isPublic, CancellationToken cancellationToken = default)
	{
		var feature = await this._db.Features.FirstOrDefaultAsync(item => item.Id == featureId, cancellationToken)
			?? throw new KeyNotFoundException("The feature was not found.");
		feature.IsPublic = isPublic;
		feature.UpdatedAt = DateTimeOffset.UtcNow;
		await this.SaveChangesAsync(cancellationToken);
		await this.InvalidateFeatureAsync(feature.Key, feature.Id, cancellationToken);
	}

	public async Task SetFeatureActiveAsync(Guid featureId, bool isActive, CancellationToken cancellationToken = default)
	{
		var feature = await this._db.Features.FirstOrDefaultAsync(item => item.Id == featureId, cancellationToken)
			?? throw new KeyNotFoundException("The feature was not found.");
		feature.IsActive = isActive;
		feature.UpdatedAt = DateTimeOffset.UtcNow;
		await this.SaveChangesAsync(cancellationToken);
		await this.InvalidateFeatureAsync(feature.Key, feature.Id, cancellationToken);
	}

	public async Task AddPullRequestAsync(Guid implementationId, string url, long? actorDiscordUserId, string? actorName = null, string source = "activity", CancellationToken cancellationToken = default)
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
		if (matchesCurrentPullRequest && !currentPullRequest!.ManualTracking)
			return;

		var pullRequest = new TrackedPullRequest
		{
			ImplementationId = implementationId,
			RepositoryOwner = repositoryOwner,
			RepositoryName = repositoryName,
			Number = parsed.Number,
			Url = parsed.Url,
			State = PullRequestState.Open,
			IsDraft = true
		};
		var hasGitHubSnapshot = await this.ApplyGitHubSnapshotAsync(pullRequest, cancellationToken);
		var feature = await this._writes.RunExclusiveAsync<TrackedFeature?>(async () =>
		{
			var implementation = await this.LoadImplementationAsync(implementationId, cancellationToken)
				?? throw new KeyNotFoundException("The implementation was not found.");
			var existingPullRequest = implementation.PullRequest;
			var samePullRequest = existingPullRequest is not null
				&& existingPullRequest.RepositoryOwner == repositoryOwner
				&& existingPullRequest.RepositoryName == repositoryName
				&& existingPullRequest.Number == parsed.Number;
			if (samePullRequest && !implementation.ManualTracking)
				return null;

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
				{
					existingPullRequest.Url = pullRequest.Url;
					existingPullRequest.Title = pullRequest.Title;
					existingPullRequest.State = pullRequest.State;
					existingPullRequest.IsDraft = pullRequest.IsDraft;
					existingPullRequest.LastCheckedAt = pullRequest.LastCheckedAt;
					existingPullRequest.NextCheckAt = pullRequest.NextCheckAt;
					existingPullRequest.MergedAt = pullRequest.MergedAt;
					existingPullRequest.ClosedAt = pullRequest.ClosedAt;
				}
				eventType = "tracking-mode-changed";
				summary = "Switched to GitHub PR automation";
				previousValue = "Manual";
				newValue = "GitHub PR automation";
			}
			else
			{
				existingPullRequest.RepositoryOwner = pullRequest.RepositoryOwner;
				existingPullRequest.RepositoryName = pullRequest.RepositoryName;
				existingPullRequest.Number = pullRequest.Number;
				existingPullRequest.Url = pullRequest.Url;
				existingPullRequest.Title = pullRequest.Title;
				existingPullRequest.State = pullRequest.State;
				existingPullRequest.IsDraft = pullRequest.IsDraft;
				existingPullRequest.LastCheckedAt = pullRequest.LastCheckedAt;
				existingPullRequest.NextCheckAt = pullRequest.NextCheckAt;
				existingPullRequest.MergedAt = pullRequest.MergedAt;
				existingPullRequest.ClosedAt = pullRequest.ClosedAt;
				existingPullRequest.CreatedAt = pullRequest.CreatedAt;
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
			await this._db.SaveChangesAsync(cancellationToken);
			this._writes.RecordWrite();
			return implementation.Feature;
		}, cancellationToken);

		if (feature is not null)
			await this.InvalidateFeatureAsync(feature.Key, feature.Id, cancellationToken);
	}

	public async Task RecordReleaseAsync(Guid implementationId, string version, string? releaseUrl, long? actorDiscordUserId, string? actorName = null, string source = "activity", CancellationToken cancellationToken = default)
	{
		var cleanVersion = version.Trim();
		if (string.IsNullOrWhiteSpace(cleanVersion) || cleanVersion.Length > 100)
			throw new ArgumentException("A release version of 1–100 characters is required.", nameof(version));
		if (!string.IsNullOrWhiteSpace(releaseUrl)
			&& (!Uri.TryCreate(releaseUrl, UriKind.Absolute, out var releaseUri)
				|| !string.Equals(releaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
			throw new ArgumentException("The release URL must use HTTPS.", nameof(releaseUrl));

		var feature = await this._writes.CommitAsync(async () =>
		{
			var implementation = await this.LoadImplementationAsync(implementationId, cancellationToken)
				?? throw new KeyNotFoundException("The implementation was not found.");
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
			await this._db.SaveChangesAsync(cancellationToken);
			return implementation.Feature;
		}, cancellationToken);

		await this.InvalidateFeatureAsync(feature.Key, feature.Id, cancellationToken);
	}

	public async Task UpdateImplementationDetailsAsync(
		Guid implementationId,
		bool autoTrack,
		ImplementationStatus status,
		string? pullRequestUrl,
		string? version,
		string? commitUrl,
		string? repositoryUrl,
		string? notes,
		string? releaseUrl,
		long? actorDiscordUserId,
		string? actorName,
		string source = "activity",
		CancellationToken cancellationToken = default,
		uint? expectedImplementationVersion = null,
		uint? expectedLibraryVersion = null)
	{
		if (notes?.Length > 4000)
			throw new ArgumentException("Notes cannot exceed 4,000 characters.", nameof(notes));

		var cleanVersion = version?.Trim();
		if (cleanVersion?.Length > 100)
			throw new ArgumentException("Release versions cannot exceed 100 characters.", nameof(version));
		if (!autoTrack && status == ImplementationStatus.Released && string.IsNullOrWhiteSpace(cleanVersion))
			throw new ArgumentException("Enter a release version when setting the status to Released.", nameof(version));
		if (!string.IsNullOrWhiteSpace(releaseUrl)
			&& (!Uri.TryCreate(releaseUrl, UriKind.Absolute, out var releaseUri)
				|| !string.Equals(releaseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
			throw new ArgumentException("The release URL must use HTTPS.", nameof(releaseUrl));

		string? normalizedCommitUrl = null;
		if (!autoTrack && !string.IsNullOrWhiteSpace(commitUrl) && !TryParseGitHubCommitUrl(commitUrl, out normalizedCommitUrl))
			throw new ArgumentException("Enter a valid https://github.com/{owner}/{repository}/commit/{sha} URL.", nameof(commitUrl));

		string? normalizedRepositoryUrl = null;
		if (!string.IsNullOrWhiteSpace(repositoryUrl))
		{
			if (!GitHubPullRequestClient.TryParseRepositoryUrl(repositoryUrl.Trim(), out var parsedRepository) || parsedRepository is null)
				throw new ArgumentException("Enter a valid https://github.com/{owner}/{repository} URL.", nameof(repositoryUrl));
			normalizedRepositoryUrl = $"https://github.com/{parsedRepository.Owner.ToLowerInvariant()}/{parsedRepository.Name.ToLowerInvariant()}";
		}

		ParsedPullRequestUrl? parsedPullRequest = null;
		TrackedPullRequest? pullRequestSnapshot = null;
		var hasGitHubSnapshot = false;
		if (!string.IsNullOrWhiteSpace(pullRequestUrl)
			&& (!GitHubPullRequestClient.TryParsePullRequestUrl(pullRequestUrl, out parsedPullRequest) || parsedPullRequest is null))
			throw new ArgumentException("Enter a valid https://github.com/{owner}/{repository}/pull/{number} URL.", nameof(pullRequestUrl));

		if (autoTrack)
		{
			if (parsedPullRequest is null)
				throw new ArgumentException("Enter a valid https://github.com/{owner}/{repository}/pull/{number} URL for automatic tracking.", nameof(pullRequestUrl));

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
				pullRequestSnapshot = new TrackedPullRequest
				{
					ImplementationId = implementationId,
					RepositoryOwner = parsedPullRequest.Owner.ToLowerInvariant(),
					RepositoryName = parsedPullRequest.Repository.ToLowerInvariant(),
					Number = parsedPullRequest.Number,
					Url = parsedPullRequest.Url,
					State = PullRequestState.Open,
					IsDraft = true
				};
				hasGitHubSnapshot = await this.ApplyGitHubSnapshotAsync(pullRequestSnapshot, cancellationToken);
			}
		}

		var result = await this._writes.RunExclusiveAsync(async () =>
		{
			var library = await this._db.Libraries
				.Include(item => item.Implementations).ThenInclude(item => item.Feature)
				.Include(item => item.Implementations).ThenInclude(item => item.PullRequest)
				.Include(item => item.Implementations).ThenInclude(item => item.Releases)
				.FirstOrDefaultAsync(item => item.Implementations.Any(implementation => implementation.Id == implementationId), cancellationToken)
				?? throw new KeyNotFoundException("The implementation was not found.");
			var implementation = library.Implementations.First(item => item.Id == implementationId);
			if ((expectedImplementationVersion is { } implementationVersion && implementation.Version != implementationVersion)
				|| (expectedLibraryVersion is { } libraryVersion && library.Version != libraryVersion))
				throw new DbUpdateConcurrencyException("This implementation changed while you were editing it.");

			if (normalizedRepositoryUrl is not null && await this._db.Libraries.AnyAsync(item => item.Id != library.Id
				&& item.RepositoryUrl != null
				&& item.RepositoryUrl.ToLower() == normalizedRepositoryUrl, cancellationToken))
				throw new InvalidOperationException("That GitHub repository is already assigned to another library.");

			var repositoryChanged = !string.Equals(library.RepositoryUrl, normalizedRepositoryUrl, StringComparison.OrdinalIgnoreCase);
			if (repositoryChanged)
			{
				var previousRepositoryUrl = library.RepositoryUrl;
				library.RepositoryUrl = normalizedRepositoryUrl;
				library.UpdatedAt = DateTimeOffset.UtcNow;
				foreach (var relatedImplementation in library.Implementations)
					AddAudit(relatedImplementation, "library-repository-updated", "Updated library GitHub repository URL", previousRepositoryUrl, normalizedRepositoryUrl, source, actorDiscordUserId, actorName);
			}

			var cleanNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
			var previousNotes = implementation.Notes;
			implementation.Notes = cleanNotes;
			if (!string.Equals(previousNotes, cleanNotes, StringComparison.Ordinal))
				AddAudit(implementation, "notes-updated", "Updated the private implementation note", previousNotes, cleanNotes, source, actorDiscordUserId, actorName);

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
					pullRequest.RepositoryOwner = pullRequestSnapshot!.RepositoryOwner;
					pullRequest.RepositoryName = pullRequestSnapshot.RepositoryName;
					pullRequest.Number = pullRequestSnapshot.Number;
					CopyPullRequestSnapshot(pullRequest, pullRequestSnapshot);
					pullRequest.CreatedAt = pullRequestSnapshot.CreatedAt;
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
					pullRequest = new TrackedPullRequest
					{
						Implementation = implementation,
						ImplementationId = implementation.Id,
						RepositoryOwner = parsedPullRequest.Owner.ToLowerInvariant(),
						RepositoryName = parsedPullRequest.Repository.ToLowerInvariant(),
						Number = parsedPullRequest.Number,
						Url = parsedPullRequest.Url,
						State = PullRequestState.Open
					};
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

				if (previousStatus != status)
					AddStatusEvent(implementation, previousStatus, "manual-status", actorDiscordUserId);
				if (previousManualTracking != implementation.ManualTracking)
					AddAudit(implementation, "tracking-mode-changed", "Switched to manual status tracking", previousManualTracking ? "Manual" : "GitHub PR automation", "Manual", source, actorDiscordUserId, actorName);
				if (previousStatus != status || status == ImplementationStatus.Released)
					AddAudit(implementation, "manual-status", "Manually updated implementation status", previousStatus.ToString(), status == ImplementationStatus.Released ? $"{cleanVersion} · Released" : status.ToString(), source, actorDiscordUserId, actorName);
				if (!string.Equals(previousReference, implementation.ReferenceUrl, StringComparison.Ordinal))
					AddAudit(implementation, "commit-reference-updated", "Updated commit reference", previousReference, implementation.ReferenceUrl, source, actorDiscordUserId, actorName);
			}

			implementation.UpdatedByDiscordUserId = actorDiscordUserId;
			implementation.UpdatedAt = DateTimeOffset.UtcNow;
			await this._db.SaveChangesAsync(cancellationToken);
			this._writes.RecordWrite();
			return (implementation.Feature, repositoryChanged);
		}, cancellationToken);

		if (result.repositoryChanged)
			await this.InvalidateAllFeaturesAsync(cancellationToken);
		else
			await this.InvalidateFeatureAsync(result.Feature.Key, result.Feature.Id, cancellationToken);
	}

	private static void CopyPullRequestSnapshot(TrackedPullRequest target, TrackedPullRequest snapshot)
	{
		target.Url = snapshot.Url;
		target.Title = snapshot.Title;
		target.State = snapshot.State;
		target.IsDraft = snapshot.IsDraft;
		target.LastCheckedAt = snapshot.LastCheckedAt;
		target.NextCheckAt = snapshot.NextCheckAt;
		target.MergedAt = snapshot.MergedAt;
		target.ClosedAt = snapshot.ClosedAt;
	}

	public async Task UpdateNotesAsync(Guid implementationId, string? notes, long? actorDiscordUserId, string? actorName = null, string source = "activity", CancellationToken cancellationToken = default)
	{
		if (notes?.Length > 4000)
			throw new ArgumentException("Notes cannot exceed 4,000 characters.", nameof(notes));

		var feature = await this._writes.CommitAsync(async () =>
		{
			var implementation = await this.LoadImplementationAsync(implementationId, cancellationToken)
				?? throw new KeyNotFoundException("The implementation was not found.");
			var previousNotes = implementation.Notes;
			implementation.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
			implementation.UpdatedByDiscordUserId = actorDiscordUserId;
			implementation.UpdatedAt = DateTimeOffset.UtcNow;
			if (!string.Equals(previousNotes, implementation.Notes, StringComparison.Ordinal))
				AddAudit(implementation, "notes-updated", "Updated the private implementation note", previousNotes, implementation.Notes, source, actorDiscordUserId, actorName);
			await this._db.SaveChangesAsync(cancellationToken);
			return implementation.Feature;
		}, cancellationToken);

		await this.InvalidateFeatureAsync(feature.Key, feature.Id, cancellationToken);
	}

	public async Task SetManualImplementationAsync(Guid implementationId, ImplementationStatus status, string? version, string? commitUrl, long? actorDiscordUserId, string? actorName, string source = "activity", CancellationToken cancellationToken = default)
	{
		var feature = await this._writes.CommitAsync(async () =>
		{
			var implementation = await this.LoadImplementationAsync(implementationId, cancellationToken)
				?? throw new KeyNotFoundException("The implementation was not found.");
			var cleanVersion = version?.Trim();
			if (status == ImplementationStatus.Released && string.IsNullOrWhiteSpace(cleanVersion))
				throw new ArgumentException("Enter a release version when setting the status to Released.", nameof(version));
			if (cleanVersion?.Length > 100)
				throw new ArgumentException("Release versions cannot exceed 100 characters.", nameof(version));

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

			if (previousStatus != status)
				AddStatusEvent(implementation, previousStatus, "manual-status", actorDiscordUserId);
			if (previousManualTracking != implementation.ManualTracking)
				AddAudit(implementation, "tracking-mode-changed", "Switched to manual status tracking", previousManualTracking ? "Manual" : "GitHub PR automation", "Manual", source, actorDiscordUserId, actorName);
			if (previousStatus != status || status == ImplementationStatus.Released)
				AddAudit(implementation, "manual-status", "Manually updated implementation status", previousStatus.ToString(), status == ImplementationStatus.Released ? $"{cleanVersion} · Released" : status.ToString(), source, actorDiscordUserId, actorName);
			if (!string.Equals(previousReference, implementation.ReferenceUrl, StringComparison.Ordinal))
				AddAudit(implementation, "commit-reference-updated", "Updated commit reference", previousReference, implementation.ReferenceUrl, source, actorDiscordUserId, actorName);

			await this._db.SaveChangesAsync(cancellationToken);
			return implementation.Feature;
		}, cancellationToken);

		await this.InvalidateFeatureAsync(feature.Key, feature.Id, cancellationToken);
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

	internal async Task<int> PollOpenPullRequestsAsync(TimeSpan pollInterval, CancellationToken cancellationToken)
	{
		var revision = this._writes.Revision;
		var now = DateTimeOffset.UtcNow;
		var dueBefore = now - pollInterval;
		var duePullRequests = this._db.PullRequests
			.Include(item => item.Implementation).ThenInclude(item => item.Feature)
			.Include(item => item.Implementation).ThenInclude(item => item.Releases)
			.Where(item => !item.Implementation.ManualTracking
				&& (item.State == PullRequestState.Open
					|| (item.State == PullRequestState.Merged && item.Implementation.Status == ImplementationStatus.ReadyForRelease))
				&& ((item.NextCheckAt != null && item.NextCheckAt <= now)
					|| (item.NextCheckAt == null && (item.LastCheckedAt == null || item.LastCheckedAt <= dueBefore)))
				&& item.Implementation.Status != ImplementationStatus.Released);
		var pullRequests = await duePullRequests
			.OrderBy(item => item.LastCheckedAt)
			.Take(100)
			.ToListAsync(cancellationToken);
		if (pullRequests.Count == 0)
			return 0;

		var results = new Dictionary<Guid, PullRequestFetchResult>(pullRequests.Count);
		var releasesByRepository = new Dictionary<string, IReadOnlyList<GitHubReleaseSnapshot>?>(StringComparer.OrdinalIgnoreCase);
		foreach (var pullRequest in pullRequests)
		{
			var result = await this._gitHub.FetchAsync(pullRequest, cancellationToken);
			if (result.Snapshot is { State: PullRequestState.Merged, MergedAt: { } mergedAt, MergeCommitSha: { Length: > 0 } mergeCommitSha })
			{
				var repositoryKey = $"{pullRequest.RepositoryOwner}/{pullRequest.RepositoryName}";
				if (!releasesByRepository.TryGetValue(repositoryKey, out var releases))
				{
					releases = await this._gitHub.GetRecentPublishedReleasesAsync(pullRequest.RepositoryOwner, pullRequest.RepositoryName, cancellationToken);
					releasesByRepository[repositoryKey] = releases;
				}

				if (releases is not null)
				{
					var discoveredRelease = await this._gitHub.FindEarliestReleaseContainingCommitAsync(
						pullRequest.RepositoryOwner,
						pullRequest.RepositoryName,
						mergeCommitSha,
						mergedAt,
						releases,
						cancellationToken);
					result = result with { DiscoveredRelease = discoveredRelease };
				}
			}

			results.Add(pullRequest.Id, result);
		}

		var changed = 0;
		var updatedFeatureIds = new HashSet<Guid>();
		await this._writes.RunExclusiveAsync(async () =>
		{
			if (revision != this._writes.Revision)
			{
				// This worker owns its DbContext. Reload the fetched PRs against the
				// current tracking mode, status, and release cycle before applying results.
				this._db.ChangeTracker.Clear();
				var polledIds = results.Keys.ToArray();
				pullRequests = await duePullRequests
					.Where(item => polledIds.Contains(item.Id))
					.OrderBy(item => item.LastCheckedAt)
					.ToListAsync(cancellationToken);
			}

			if (pullRequests.Count == 0)
				return;

			changed = this.ApplyPollResults(pullRequests, results, updatedFeatureIds, pollInterval);
			await this._db.SaveChangesAsync(cancellationToken);
			this._writes.RecordWrite();
		}, cancellationToken);

		foreach (var feature in pullRequests.Select(pullRequest => pullRequest.Implementation.Feature).Where(feature => updatedFeatureIds.Contains(feature.Id)).DistinctBy(feature => feature.Id))
			await this.InvalidateFeatureAsync(feature.Key, feature.Id, cancellationToken);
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

			RecalculateStatus(implementation, previousStatus, "github-poll", null);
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

	private async Task<FeatureImplementation?> LoadImplementationAsync(Guid implementationId, CancellationToken cancellationToken)
		=> await this._db.Implementations
			.Include(item => item.Feature)
			.Include(item => item.PullRequest)
			.Include(item => item.Releases)
			.FirstOrDefaultAsync(item => item.Id == implementationId, cancellationToken);

	private async Task<bool> ApplyGitHubSnapshotAsync(TrackedPullRequest pullRequest, CancellationToken cancellationToken)
	{
		var result = await this._gitHub.FetchAsync(pullRequest, cancellationToken);
		pullRequest.LastCheckedAt = result.CheckedAt;
		if (result.Snapshot is not { } snapshot)
			return false;

		pullRequest.Title = snapshot.Title;
		pullRequest.State = snapshot.State;
		pullRequest.IsDraft = snapshot.IsDraft;
		pullRequest.MergedAt = snapshot.MergedAt;
		pullRequest.ClosedAt = snapshot.ClosedAt;
		if (!string.IsNullOrWhiteSpace(snapshot.Url))
			pullRequest.Url = snapshot.Url;
		return true;
	}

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

	private static string GetStatusLabel(ImplementationStatus status)
		=> status switch
		{
			ImplementationStatus.NotStarted => "Not Started",
			ImplementationStatus.InProgress => "In Progress",
			ImplementationStatus.InReview => "In Review",
			ImplementationStatus.ReadyForRelease => "Ready For Release",
			ImplementationStatus.Released => "Released",
			_ => status.ToString()
		};

	private static string? BuildPublicPageUrl(string? publicHost, string featureKey)
	{
		if (string.IsNullOrWhiteSpace(publicHost) || Uri.CheckHostName(publicHost) == UriHostNameType.Unknown)
			return null;

		var pageUri = new UriBuilder(Uri.UriSchemeHttps, publicHost)
		{
			Path = $"/features/{Uri.EscapeDataString(featureKey)}",
			Query = string.Empty,
			Fragment = string.Empty
		};
		return pageUri.Uri.ToString();
	}

	public async Task<TrackedLibrary?> GetLibraryForImplementationAsync(Guid implementationId, CancellationToken cancellationToken = default)
		=> await this._db.Implementations.AsNoTracking().Where(item => item.Id == implementationId).Select(item => item.Library).FirstOrDefaultAsync(cancellationToken);

	public static bool TryParseGitHubCommitUrl(string? value, out string? normalizedUrl)
	{
		normalizedUrl = null;
		if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
			|| !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
			|| !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
			return false;

		var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
		if (segments.Length != 4
			|| !string.Equals(segments[2], "commit", StringComparison.OrdinalIgnoreCase)
			|| segments[0].Length > 100
			|| segments[1].Length > 100
			|| segments[3].Length is < 7 or > 40
			|| !segments[3].All(Uri.IsHexDigit))
			return false;

		normalizedUrl = $"https://github.com/{segments[0]}/{segments[1].Replace(".git", string.Empty, StringComparison.OrdinalIgnoreCase)}/commit/{segments[3]}";
		return true;
	}

	private static void AddAudit(FeatureImplementation implementation, string eventType, string summary, string? previousValue, string? newValue, string source, long? actorDiscordUserId, string? actorName)
		=> implementation.AuditEntries.Add(new ImplementationAuditEntry
		{
			EventType = eventType,
			Summary = summary,
			PreviousValue = previousValue,
			NewValue = newValue,
			Source = source,
			ActorDiscordUserId = actorDiscordUserId,
			ActorName = actorName
		});

	private async Task<T?> TryReadCacheAsync<T>(string key, CancellationToken cancellationToken)
	{
		try
		{
			var value = await this._cache.GetStringAsync(key, cancellationToken);
			return value is null ? default : JsonSerializer.Deserialize<T>(value, s_cacheOptions);
		}
		catch (Exception ex)
		{
			this._logger.LogDebug(ex, "Tracker read cache is unavailable for {CacheKey}; using PostgreSQL.", key);
			return default;
		}
	}

	private async Task TryWriteCacheAsync<T>(string key, T value, long revision, CancellationToken cancellationToken)
	{
		try
		{
			var payload = JsonSerializer.Serialize(value, s_cacheOptions);
			await this._writes.RunExclusiveAsync(async () =>
			{
				if (revision == this._writes.Revision)
					await this._cache.SetStringAsync(key, payload, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = s_cacheLifetime }, cancellationToken);
			}, cancellationToken);
		}
		catch (Exception ex)
		{
			this._logger.LogDebug(ex, "Tracker read cache is unavailable for {CacheKey}; continuing without Redis.", key);
		}
	}

	private static string GetFeatureDetailsCacheKey(string key, bool includeUnpublished)
		=> $"tracker:feature:{key}:{(includeUnpublished ? "all" : "public")}:v5";

	internal async Task InvalidateFeatureAsync(string featureKey, Guid featureId, CancellationToken cancellationToken)
	{
		string[] cacheKeys =
		[
			"tracker:features:all:v2", "tracker:features:public:v2",
			"tracker:pending-work:all:v1", "tracker:pending-work:public:v1",
			"public:catalogue:overview:v3", $"public:feature:{featureKey}:detail:v7",
			GetFeatureDetailsCacheKey(featureKey, includeUnpublished: true),
			GetFeatureDetailsCacheKey(featureKey, includeUnpublished: false),
			GetFeatureDetailsCacheKey(featureId.ToString("D"), includeUnpublished: true),
			GetFeatureDetailsCacheKey(featureId.ToString("D"), includeUnpublished: false),
			GetFeatureDetailsCacheKey(featureId.ToString("N"), includeUnpublished: true),
			GetFeatureDetailsCacheKey(featureId.ToString("N"), includeUnpublished: false)
		];
		foreach (var key in cacheKeys)
		{
			try
			{
				await this._cache.RemoveAsync(key, cancellationToken);
			}
			catch (Exception ex)
			{
				this._logger.LogDebug(ex, "Tracker read cache invalidation failed for {CacheKey}.", key);
			}
		}
		this._updates.Publish();
	}

	private async Task InvalidateAllFeaturesAsync(CancellationToken cancellationToken)
	{
		var features = await this._db.Features.AsNoTracking().Select(feature => new { feature.Key, feature.Id }).ToListAsync(cancellationToken);
		foreach (var feature in features)
			await this.InvalidateFeatureAsync(feature.Key, feature.Id, cancellationToken);
	}

	[GeneratedRegex("[^a-z0-9.+-]+")]
	private static partial Regex CleanNameRegex();
	[GeneratedRegex("[^a-z0-9.+-]+")]
	private static partial Regex CleanTitleREgex();

	private static (FeatureReferenceKind Kind, string Url)[] NormalizeFeatureReferences(IReadOnlyList<FeatureReferenceInput>? references)
	{
		if (references is null || references.Count == 0)
			return [];
		if (references.Select(reference => reference.Kind).Distinct().Count() != references.Count)
			throw new ArgumentException("A tracker can have only one link of each type.", nameof(references));

		var result = new List<(FeatureReferenceKind Kind, string Url)>(references.Count);
		foreach (var reference in references)
		{
			var value = reference.Url?.Trim();
			if (string.IsNullOrWhiteSpace(value) || value.Length > 500 || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
				|| uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
				throw new ArgumentException("Feature links must be valid HTTPS URLs without credentials, query strings, or fragments.", nameof(references));

			var path = uri.AbsolutePath;
			var valid = reference.Kind switch
			{
				FeatureReferenceKind.GremlinDocumentationCommit => uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
					&& CommitUrlRegex.IsMatch(path),
				FeatureReferenceKind.DocumentationPullRequest => uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
					&& PullRequestUrlRegex.IsMatch(path),
				FeatureReferenceKind.Announcement => new[] { "discord.com", "discordapp.com", "canary.discord.com", "ptb.discord.com" }
					.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)
					&& DiscordChannelAndMessageRegex.IsMatch(path),
				_ => false
			};
			if (!valid)
				throw new ArgumentException($"The URL is not a valid {reference.Kind} link.", nameof(references));
			result.Add((reference.Kind, uri.GetLeftPart(UriPartial.Path).TrimEnd('/')));
		}

		return [.. result];
	}

	private static string GetValidatedMediaExtension(string contentType, ReadOnlySpan<byte> content, out string normalizedContentType, out long maxSize)
	{
		if (contentType.Equals("image/png", StringComparison.OrdinalIgnoreCase) && content.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }))
		{
			normalizedContentType = "image/png";
			maxSize = 50L * 1024 * 1024;
			return ".png";
		}
		if (contentType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) && content.Length >= 3 && content[0] == 0xff && content[1] == 0xd8 && content[2] == 0xff)
		{
			normalizedContentType = "image/jpeg";
			maxSize = 50L * 1024 * 1024;
			return ".jpg";
		}
		if (contentType.Equals("image/webp", StringComparison.OrdinalIgnoreCase) && content.Length >= 12 && content[..4].SequenceEqual("RIFF"u8) && content[8..12].SequenceEqual("WEBP"u8))
		{
			normalizedContentType = "image/webp";
			maxSize = 50L * 1024 * 1024;
			return ".webp";
		}
		if (contentType.Equals("image/gif", StringComparison.OrdinalIgnoreCase) && (content.StartsWith("GIF87a"u8) || content.StartsWith("GIF89a"u8)))
		{
			normalizedContentType = "image/gif";
			maxSize = 50L * 1024 * 1024;
			return ".gif";
		}
		if (contentType.Equals("video/mp4", StringComparison.OrdinalIgnoreCase) && content.Length >= 12 && content[4..8].SequenceEqual("ftyp"u8))
		{
			normalizedContentType = "video/mp4";
			maxSize = 500L * 1024 * 1024;
			return ".mp4";
		}
		if (contentType.Equals("video/webm", StringComparison.OrdinalIgnoreCase) && content.Length >= 4 && content[..4].SequenceEqual(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 }))
		{
			normalizedContentType = "video/webm";
			maxSize = 500L * 1024 * 1024;
			return ".webm";
		}
		throw new ArgumentException("Upload a PNG, JPEG, WebP, or GIF image, or an MP4 or WebM video.", nameof(contentType));
	}

	private static FeatureMediaDto ToFeatureMediaDto(Guid featureId, TrackedFeatureMedia media)
		=> new(media.Id, media.Description, media.ContentType, media.SortOrder, $"/api/tracking/features/{featureId:D}/media/{media.Id:D}", media.IsPublic);

	[GeneratedRegex("^/[^/]+/[^/]+/commit/[0-9a-f]{7,40}/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex CommitUrlRegex { get; }

	[GeneratedRegex("^/[^/]+/[^/]+/pull/[1-9][0-9]*/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex PullRequestUrlRegex { get; }

	[GeneratedRegex("^/channels/[0-9]{17,20}/[0-9]{17,20}(?:/[0-9]{17,20})?/?$", RegexOptions.CultureInvariant)]
	private static partial Regex DiscordChannelAndMessageRegex { get; }
}

public sealed record FeatureSummaryDto(Guid Id, string Key, string CustomId, string Title, string? Description, string? Category, DateOnly? DiscordReleaseDate, int IncompleteCount, int ReleasedCount);
public sealed record FeatureVisibilityDto(Guid Id, string Title, string? Description, DateOnly? DiscordReleaseDate, bool IsActive, bool IsPublic, IReadOnlyList<FeatureReferenceDto> References, IReadOnlyList<FeatureMediaDto> Media);
public sealed record FeatureReferenceInput(FeatureReferenceKind Kind, string Url);
public sealed record FeatureReferenceDto(string Kind, string Url);
public sealed record FeatureMediaDto(Guid Id, string Description, string ContentType, int SortOrder, string Url, bool IsPublic);
public sealed record SetFeatureMediaPublicRequest(bool IsPublic);
public sealed record FeatureMediaFile(string Path, string ContentType);
public sealed record LibraryFeatureStatusDto(string FeatureTitle, string Status);
public sealed record FeatureDetailsDto(Guid Id, string Key, string CustomId, string Title, string? Description, string? Category, string? DocumentationUrl, DateTimeOffset UpdatedAt, string? PublicPageUrl, IReadOnlyList<StatusCountDto> StatusCounts, IReadOnlyList<LanguageCountDto> LanguageBreakdown, IReadOnlyList<ImplementationDto> Libraries, IReadOnlyList<FeatureReferenceDto> References, IReadOnlyList<FeatureMediaDto> Media);
public sealed record StatusCountDto(string Name, int Count);
public sealed record LanguageCountDto(string Language, IReadOnlyDictionary<string, int> StatusCounts);
public sealed record ImplementationDto(Guid Id, string LibraryKey, string Name, string Language, string? RepositoryUrl, string Status, string? Notes, bool ManualTracking, string? Version, string? ImplementationUrl, string? CommitUrl, IReadOnlyList<ReleaseDto> Releases, PullRequestDto? PullRequest, uint ImplementationRevision, uint LibraryRevision);
public sealed record LibraryCreationResult(string Name, string Language, string RepositoryUrl, int FeatureCount);
public sealed record TrackedLibraryOptionDto(string Key, string Name);
public sealed record LibraryRemovalResult(string Name, int FeatureCount);
public sealed record LibraryRepositoryUpdateResult(string Name, string? RepositoryUrl, int FeatureCount, bool Changed);
public sealed record ImplementationAuditDto(string EventType, string Summary, string? PreviousValue, string? NewValue, string Source, string? ActorDiscordUserId, string? ActorName, DateTimeOffset OccurredAt, string? ActorAvatarUrl = null);
public sealed record ReleaseDto(string Version, string? Url, DateTimeOffset ReleasedAt);
public sealed record PullRequestDto(string Url, string? Title, PullRequestState State, bool IsDraft, DateTimeOffset? MergedAt);
