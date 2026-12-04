// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Globalization;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public sealed partial class TrackerService(TrackerDbContext db, GitHubPullRequestClient gitHub, TrackerReadCache cache, ILogger<TrackerService> logger, Config config, TrackerUpdates updates, FeatureMediaStore mediaStore)
{
	private static readonly TimeSpan s_cacheLifetime = TimeSpan.FromMinutes(2);
	private static readonly JsonSerializerOptions s_cacheOptions = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
	private readonly TrackerDbContext _db = db;
	private readonly GitHubPullRequestClient _gitHub = gitHub;
	private readonly TrackerReadCache _cache = cache;
	private readonly ILogger<TrackerService> _logger = logger;
	private readonly Config _config = config;
	private readonly TrackerUpdates _updates = updates;
	private readonly FeatureMediaStore _mediaStore = mediaStore;

	private async Task CommitWriteAsync(IDbContextTransaction transaction, CancellationToken cancellationToken)
	{
		await this._db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
	}

	public async Task<IReadOnlyList<FeatureSummaryDto>> GetFeaturesAsync(bool includeUnpublished = true, CancellationToken cancellationToken = default, bool includeDisabled = false)
	{
		var cacheKey = $"tracker:features:{(includeUnpublished ? "all" : "public")}:{(includeDisabled ? "with-disabled" : "active")}:v3";
		var generation = await this._cache.GetGenerationAsync(cancellationToken);
		var cached = await this._cache.ReadAsync<IReadOnlyList<FeatureSummaryDto>>(cacheKey, generation, s_cacheOptions, cancellationToken);
		if (cached is not null)
			return cached;
		var features = await this._db.Features.AsNoTracking()
			.Where(feature => feature.IsActive ? includeUnpublished || feature.IsPublic : includeDisabled)
			.OrderByDescending(feature => feature.IsActive)
			.ThenByDescending(feature => feature.DiscordReleaseDate ?? DateOnly.FromDateTime(feature.CreatedAt.UtcDateTime))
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
				feature.IsActive ? feature.Implementations.Count(implementation => implementation.Status != ImplementationStatus.Released) : 0,
				feature.IsActive ? feature.Implementations.Count(implementation => implementation.Status == ImplementationStatus.Released) : 0,
				null, feature.IsActive))
			.ToListAsync(cancellationToken);
		await this._cache.WriteAsync(cacheKey, features, generation, s_cacheLifetime, s_cacheOptions, cancellationToken);
		return features;
	}

	internal async Task<(Guid Id, string Name)[]> ResolveLibrariesAsync(IReadOnlyDictionary<ulong, string> roleMapping, IEnumerable<ulong> roleIds,
		CancellationToken cancellationToken = default)
	{
		var roles = roleIds.Distinct().Where(roleMapping.ContainsKey)
			.Select(roleId => (Id: roleId.ToString(CultureInfo.InvariantCulture), Name: roleMapping[roleId])).ToArray();
		if (roles.Length is 0)
			return [];

		var ids = roles.Select(role => role.Id).ToArray();
		var names = roles.Select(role => role.Name.ToLowerInvariant()).ToArray();
		var libraries = await this._db.Libraries.AsNoTracking()
			.Where(item => item.DiscordRoleId != null ? ids.Contains(item.DiscordRoleId) : names.Contains(item.Name.ToLower()))
			.Select(item => new { item.Id, item.Name, item.DiscordRoleId }).ToArrayAsync(cancellationToken);

		// Once a library is bound to the role, its display name is no longer an authorization key.
		return roles.SelectMany(role =>
		{
			var bound = libraries.Where(item => item.DiscordRoleId == role.Id).Select(item => (item.Id, item.Name)).ToArray();
			return bound.Length is not 0 ? bound : libraries.Where(item => item.DiscordRoleId is null
				&& string.Equals(item.Name, role.Name, StringComparison.OrdinalIgnoreCase)).Select(item => (item.Id, item.Name));
		}).DistinctBy(item => item.Id).ToArray();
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
		if (!await this._db.Features.AsNoTracking().AnyAsync(
			item => item.IsActive && (includeUnpublished || item.IsPublic) && (item.Key == key || item.Id == featureId),
			cancellationToken))
			return null;

		// Do not return an active cached detail after disablement or deletion.
		var generation = includeUnpublished ? await this._cache.GetGenerationAsync(cancellationToken) : null;
		var cached = await this._cache.ReadAsync<FeatureDetailsDto>(cacheKey, generation, s_cacheOptions, cancellationToken);
		if (cached is not null)
			return cached;
		var feature = await this._db.Features.AsNoTracking()
			.AsSplitQuery()
			.Include(item => item.References)
			.Include(item => item.Media)
			.Include(item => item.Implementations).ThenInclude(item => item.Library)
			.Include(item => item.Implementations).ThenInclude(item => item.PullRequest)
			.Include(item => item.Implementations).ThenInclude(item => item.Releases)
			.FirstOrDefaultAsync(item => item.IsActive && (includeUnpublished || item.IsPublic) && (item.Key == key || item.Id == featureId), cancellationToken);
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
				implementation.Library.Version,
				implementation.Library.IsActive,
				ulong.TryParse(implementation.Library.DiscordRoleId, out var roleId)
					? this._config.DiscordConfig.LibraryRoleMapping?.GetValueOrDefault(roleId) : null))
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
		await this._cache.WriteAsync(cacheKey, details, generation, s_cacheLifetime, s_cacheOptions, cancellationToken);
		return details;
	}

	public async Task<IReadOnlyDictionary<string, string[]>> GetPendingWorkAsync(IEnumerable<string> allowedLibraries, bool includeUnpublished, CancellationToken cancellationToken = default)
	{
		var libraryFilter = allowedLibraries.ToHashSet(StringComparer.OrdinalIgnoreCase);
		if (libraryFilter.Count == 0)
			return new Dictionary<string, string[]>();

		var cacheKey = $"tracker:pending-work:{(includeUnpublished ? "all" : "public")}:v1";
		var generation = await this._cache.GetGenerationAsync(cancellationToken);
		var pending = await this._cache.ReadAsync<Dictionary<string, string[]>>(cacheKey, generation, s_cacheOptions, cancellationToken);
		if (pending is null)
		{
			var rows = await this._db.Implementations.AsNoTracking()
				.Where(item => item.Feature.IsActive && item.Library.IsActive && item.Status != ImplementationStatus.Released && (includeUnpublished || item.Feature.IsPublic))
				.Select(item => new { item.FeatureId, item.Library.Name })
				.ToListAsync(cancellationToken);
			pending = rows.GroupBy(item => item.FeatureId.ToString())
				.ToDictionary(group => group.Key, group => group.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
			await this._cache.WriteAsync(cacheKey, pending, generation, s_cacheLifetime, s_cacheOptions, cancellationToken);
		}

		return pending.Where(entry => entry.Value.Any(libraryFilter.Contains))
			.ToDictionary(entry => entry.Key, entry => entry.Value.Where(libraryFilter.Contains).ToArray());
	}

	internal async Task<FeatureDetailsDto?> GetDisabledFeatureAsync(string key, CancellationToken cancellationToken)
	{
		var id = Guid.TryParse(key, out var parsedId) ? parsedId : Guid.Empty;
		var feature = await this._db.Features.AsNoTracking().AsSplitQuery()
			.Include(item => item.References)
			.Include(item => item.Media)
			.FirstOrDefaultAsync(item => !item.IsActive && (item.Id == id || item.Key == key), cancellationToken);

		return feature is null ? null : new FeatureDetailsDto(feature.Id, feature.Key, $"feature-{feature.Id:N}", feature.Title, feature.Description,
			feature.Category, feature.DocumentationUrl, feature.UpdatedAt, null, [], [], [],
			[.. feature.References.OrderBy(reference => reference.SortOrder).Select(reference => new FeatureReferenceDto(reference.Kind.ToString(), reference.Url))],
			[.. feature.Media.OrderBy(media => media.SortOrder).Select(media => ToFeatureMediaDto(feature.Id, media))], IsActive: false);
	}

	public Task<bool> IsImplementationVisibleAsync(Guid implementationId, bool includeUnpublished, CancellationToken cancellationToken = default)
	{
		return this._db.Implementations.AsNoTracking().AnyAsync(implementation =>
			implementation.Id == implementationId
			&& implementation.Feature.IsActive
			&& implementation.Library.IsActive
			&& (includeUnpublished || implementation.Feature.IsPublic), cancellationToken);
	}

	public async Task<LibraryCreationResult> CreateLibraryAsync(string name, string repositoryUrl, long actorDiscordUserId, string actorName, CancellationToken cancellationToken = default, string source = "discord-command", bool designPreview = false)
	{
		var cleanName = name.Trim();
		if (string.IsNullOrWhiteSpace(cleanName) || cleanName.Length > 160)
			throw new ArgumentException("A library name of 1–160 characters is required.", nameof(name));

		GitHubRepositoryInfo repository;
		if (designPreview)
		{
			if (!GitHubPullRequestClient.TryParseRepositoryUrl(repositoryUrl, out var parsed) || parsed is null)
				throw new ArgumentException("Enter a valid GitHub repository URL.", nameof(repositoryUrl));

			repository = new(parsed.Url, "Unknown");
		}
		else
			repository = await this._gitHub.GetRepositoryInfoAsync(repositoryUrl, cancellationToken);
		await using var transaction = await this._db.BeginCatalogWriteAsync(cancellationToken);
		var normalizedName = cleanName.ToLowerInvariant();
		if (await this._db.Libraries.AnyAsync(library => library.Name.ToLower() == normalizedName, cancellationToken))
			throw new InvalidOperationException("A library with that name is already tracked.");

		var configuredRole = this._config.DiscordConfig.LibraryRoleMapping?.FirstOrDefault(pair => string.Equals(pair.Value, cleanName, StringComparison.OrdinalIgnoreCase)).Key ?? 0;
		var configuredRoleId = configuredRole is 0 ? null : configuredRole.ToString(CultureInfo.InvariantCulture);
		if (configuredRoleId is not null && await this._db.Libraries.AnyAsync(item => item.DiscordRoleId == configuredRoleId, cancellationToken))
			throw new InvalidOperationException("That name is reserved for a configured library role already assigned to another library.");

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
			DiscordRoleId = configuredRoleId,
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
				Source = source,
				ActorDiscordUserId = actorDiscordUserId,
				ActorName = actorName
			});
			library.Implementations.Add(implementation);
		}

		this._db.Libraries.Add(library);
		await this.CommitWriteAsync(transaction, cancellationToken);
		await this.InvalidateTrackerAsync();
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

	public async Task<LibraryRemovalResult> DeactivateLibraryAsync(string libraryKey, long actorDiscordUserId, string actorName, CancellationToken cancellationToken = default, string source = "discord-command", Guid? expectedId = null, uint? expectedVersion = null, int? expectedTrackedFeatureCount = null, int? expectedActiveFeatureCount = null)
	{
		await using var transaction = await this._db.BeginCatalogWriteAsync(cancellationToken);
		var library = await this._db.Libraries
			.Include(item => item.Implementations)
			.FirstOrDefaultAsync(item => item.Key == libraryKey, cancellationToken)
			?? throw new KeyNotFoundException("The library was not found.");

		if ((expectedId is { } id && library.Id != id)
			|| (expectedVersion is { } version && library.Version != version)
			|| (expectedTrackedFeatureCount is { } tracked && library.Implementations.Count != tracked)
			|| (expectedActiveFeatureCount is { } active
				&& await this._db.Implementations.CountAsync(item => item.LibraryId == library.Id && item.Feature.IsActive, cancellationToken) != active))
			throw new DbUpdateConcurrencyException("Library archive preview is stale.");

		if (!library.IsActive)
			throw new InvalidOperationException("That library is already inactive.");

		library.IsActive = false;
		library.UpdatedAt = DateTimeOffset.UtcNow;
		foreach (var implementation in library.Implementations)
			AddAudit(implementation, "library-deactivated", "Removed library from active tracking", "Active", "Inactive", source, actorDiscordUserId, actorName);

		await this.CommitWriteAsync(transaction, cancellationToken);
		await this.InvalidateTrackerAsync();
		return new LibraryRemovalResult(library.Name, library.Implementations.Count);
	}

	internal async Task<LibraryRemovalResult> ChangeArchivedLibraryAsync(Guid libraryId, uint expectedVersion, int expectedTrackedCount,
		int expectedActiveCount, bool delete, long actorId, string actorName, CancellationToken cancellationToken)
	{
		await using var transaction = await this._db.BeginCatalogWriteAsync(cancellationToken);
		var library = await this._db.Libraries.FirstOrDefaultAsync(item => item.Id == libraryId, cancellationToken)
			?? throw new KeyNotFoundException("The library was not found.");
		if (library.IsActive)
			throw new InvalidOperationException("Archive this library before restoring or deleting it.");

		var implementations = this._db.Implementations.Where(item => item.LibraryId == libraryId);
		if (library.Version != expectedVersion || await implementations.CountAsync(cancellationToken) != expectedTrackedCount
			|| await implementations.CountAsync(item => item.Feature.IsActive, cancellationToken) != expectedActiveCount)
			throw new DbUpdateConcurrencyException("The library preview is stale.");

		var featureCount = expectedTrackedCount;
		if (delete)
		{
			// Tracker rows remain; dependent implementation history cascades, and registry links are cleared by the foreign key.
			await implementations.ExecuteDeleteAsync(cancellationToken);
			this._db.Libraries.Remove(library);
		}
		else
		{
			library.IsActive = true;
			library.UpdatedAt = DateTimeOffset.UtcNow;
			var existingIds = await implementations.Select(item => item.Id).ToArrayAsync(cancellationToken);
			this._db.AuditEntries.AddRange(existingIds.Select(id => CreateAudit(id, "library-restored",
				"Restored library to active tracking", "Inactive", "Active", "activity", actorId, actorName)));

			// Features created while this library was archived didn't get implementations for it.
			var missingFeatureIds = await this._db.Features.Where(feature => !feature.Implementations.Any(item => item.LibraryId == libraryId))
				.Select(feature => feature.Id).ToArrayAsync(cancellationToken);
			foreach (var featureId in missingFeatureIds)
			{
				var implementation = new FeatureImplementation { FeatureId = featureId, LibraryId = libraryId };
				implementation.StatusEvents.Add(new() { NewStatus = ImplementationStatus.NotStarted, Source = "library-restored", ActorDiscordUserId = actorId });
				AddAudit(implementation, "library-restored", "Added missing implementation when the library was restored", null, "Not Started", "activity", actorId, actorName);
				this._db.Implementations.Add(implementation);
			}
			featureCount += missingFeatureIds.Length;
		}

		await this.CommitWriteAsync(transaction, cancellationToken);
		await this.InvalidateTrackerAsync();
		return new LibraryRemovalResult(library.Name, featureCount);
	}

	internal async Task<ActivityLibraryManagement.Library> EditLibraryAsync(Guid libraryId, string name, string language,
		string? repositoryUrl, uint expectedVersion, IReadOnlyDictionary<ulong, string> roleMapping, long actorId, string actorName,
		CancellationToken cancellationToken)
	{
		var cleanName = name.Trim();
		if (cleanName.Length is 0 or > 160)
			throw new ArgumentException("A library name of 1–160 characters is required.", nameof(name));
		var cleanLanguage = language.Trim();
		if (cleanLanguage.Length is 0 or > 80)
			throw new ArgumentException("A language of 1–80 characters is required.", nameof(language));

		await using var transaction = await this._db.BeginCatalogWriteAsync(cancellationToken);
		var library = await this._db.Libraries.FirstOrDefaultAsync(item => item.Id == libraryId, cancellationToken)
			?? throw new KeyNotFoundException("The library was not found.");
		if (library.Version != expectedVersion)
			throw new DbUpdateConcurrencyException("The library preview is stale.");

		var normalizedName = cleanName.ToLowerInvariant();
		if (await this._db.Libraries.AnyAsync(item => item.Id != libraryId && item.Name.ToLower() == normalizedName, cancellationToken))
			throw new InvalidOperationException("A library with that name is already tracked.");
		if (repositoryUrl is not null)
		{
			var normalizedUrl = repositoryUrl.ToLowerInvariant();
			if (await this._db.Libraries.AnyAsync(item => item.Id != libraryId && item.RepositoryUrl != null
				&& item.RepositoryUrl.ToLower() == normalizedUrl, cancellationToken))
				throw new InvalidOperationException("That GitHub repository is already assigned to another library.");
		}

		var previousName = library.Name;
		var previousLanguage = library.Language;
		var previousRepositoryUrl = library.RepositoryUrl;
		var nameChanged = !string.Equals(previousName, cleanName, StringComparison.Ordinal);
		var languageChanged = !string.Equals(previousLanguage, cleanLanguage, StringComparison.Ordinal);
		var repositoryChanged = !string.Equals(previousRepositoryUrl, repositoryUrl, StringComparison.OrdinalIgnoreCase);
		if (nameChanged)
		{
			var previousRoleId = roleMapping.FirstOrDefault(pair => string.Equals(pair.Value, previousName, StringComparison.OrdinalIgnoreCase)).Key;
			var nextRoleId = roleMapping.FirstOrDefault(pair => string.Equals(pair.Value, cleanName, StringComparison.OrdinalIgnoreCase)).Key;
			var boundRoleId = library.DiscordRoleId;
			if (boundRoleId is null && previousRoleId is not 0)
			{
				var candidateRoleId = previousRoleId.ToString(CultureInfo.InvariantCulture);
				if (!await this._db.Libraries.AnyAsync(item => item.DiscordRoleId == candidateRoleId, cancellationToken))
					boundRoleId = candidateRoleId;
			}
			if (nextRoleId is not 0 && nextRoleId.ToString(CultureInfo.InvariantCulture) != boundRoleId)
				throw new InvalidOperationException("That name is reserved for a different configured library role.");
			library.DiscordRoleId = boundRoleId;
		}

		var implementations = await this._db.Implementations.AsNoTracking().Where(item => item.LibraryId == libraryId)
			.Select(item => new { item.Id, item.Feature.IsActive }).ToArrayAsync(cancellationToken);
		if (nameChanged || languageChanged || repositoryChanged)
		{
			library.Name = cleanName;
			library.Language = cleanLanguage;
			if (repositoryChanged)
				library.RepositoryUrl = repositoryUrl;
			library.UpdatedAt = DateTimeOffset.UtcNow;
			foreach (var implementation in implementations)
			{
				if (nameChanged)
					this._db.AuditEntries.Add(CreateAudit(implementation.Id, "library-name-updated", "Updated library name", previousName, cleanName, "activity", actorId, actorName));
				if (languageChanged)
					this._db.AuditEntries.Add(CreateAudit(implementation.Id, "library-language-updated", "Updated library language", previousLanguage, cleanLanguage, "activity", actorId, actorName));
				if (repositoryChanged)
					this._db.AuditEntries.Add(CreateAudit(implementation.Id, "library-repository-updated", "Updated library GitHub repository URL", previousRepositoryUrl, repositoryUrl, "activity", actorId, actorName));
			}
			await this.CommitWriteAsync(transaction, cancellationToken);
			await this.InvalidateTrackerAsync();
		}

		return new(library.Id, library.Key, library.Name, library.Language, repositoryUrl, library.IsActive, library.Version,
			implementations.Length, implementations.Count(item => item.IsActive));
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
		await this.InvalidateTrackerAsync();
		return new FeatureSummaryDto(feature.Id, feature.Key, $"feature-{feature.Id:N}".ToLowerInvariant(), feature.Title, feature.Description, feature.Category, feature.DiscordReleaseDate, feature.Implementations.Count, 0, feature.Version);
	}

	public async Task<IReadOnlyList<FeatureVisibilityDto>> GetFeatureVisibilityAsync(CancellationToken cancellationToken = default)
	{
		var features = await this._db.Features.AsNoTracking().AsSplitQuery()
			.Include(feature => feature.References)
			.Include(feature => feature.Media)
			.OrderByDescending(feature => feature.DiscordReleaseDate ?? DateOnly.FromDateTime(feature.CreatedAt.UtcDateTime))
			.ThenByDescending(feature => feature.SortOrder)
			.ThenBy(feature => feature.Title)
			.ToListAsync(cancellationToken);
		return [.. features.Select(feature => new FeatureVisibilityDto(feature.Id, feature.Title, feature.Description, feature.DiscordReleaseDate, feature.IsActive, feature.IsPublic,
			[.. feature.References.OrderBy(reference => reference.SortOrder).Select(reference => new FeatureReferenceDto(reference.Kind.ToString(), reference.Url))],
			[.. feature.Media.OrderBy(media => media.SortOrder).Select(media => ToFeatureMediaDto(feature.Id, media))], feature.Version))];
	}

	internal async Task<int> DeleteFeatureAsync(Guid featureId, uint expectedVersion, CancellationToken cancellationToken)
	{
		List<string> mediaKeys;
		await using (var transaction = await this._db.BeginCatalogWriteAsync(cancellationToken))
		{
			await this._db.LockGalleryAsync(featureId, cancellationToken);
			var feature = await this._db.Features.FirstOrDefaultAsync(item => item.Id == featureId, cancellationToken)
				?? throw new KeyNotFoundException("The tracker was not found.");
			if (feature.Version != expectedVersion)
				throw new DbUpdateConcurrencyException("This tracker changed after you opened the confirmation.");

			mediaKeys = await this._db.FeatureMedia.Where(item => item.FeatureId == featureId)
				.Select(item => item.StorageKey).ToListAsync(cancellationToken);
			this._db.Features.Remove(feature);
			await this.CommitWriteAsync(transaction, cancellationToken);
		}

		var cleanupFailures = 0;
		foreach (var key in mediaKeys)
		{
			try
			{
				await this._mediaStore.DeleteAsync(key);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				++cleanupFailures;
				this._logger.LogWarning(ex, "Could not delete tracker media {StorageKey} after deleting tracker {FeatureId}", key, featureId);
			}
		}

		await this.InvalidateTrackerAsync();
		return cleanupFailures;
	}

	public async Task<uint> UpdateFeatureMetadataAsync(Guid featureId, string title, string? description, DateOnly? discordReleaseDate, bool isActive, bool isPublic, IReadOnlyList<FeatureReferenceInput>? references = null, CancellationToken cancellationToken = default, uint? expectedVersion = null)
	{
		var cleanTitle = title.Trim();
		if (string.IsNullOrWhiteSpace(cleanTitle) || cleanTitle.Length > 200)
			throw new ArgumentException("A feature title of 1–200 characters is required.", nameof(title));
		if (description?.Length > 5000)
			throw new ArgumentException("Feature descriptions cannot exceed 5,000 characters.", nameof(description));
		var normalizedReferences = references is null ? null : NormalizeFeatureReferences(references);

		var feature = await this._db.Features.Include(item => item.References).FirstOrDefaultAsync(item => item.Id == featureId, cancellationToken)
			?? throw new KeyNotFoundException("The feature was not found.");
		if (expectedVersion is { } version && feature.Version != version)
			throw new DbUpdateConcurrencyException("This tracker changed while you were editing it.");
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

		await this.InvalidateTrackerAsync();
		return feature.Version;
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
		await this.InvalidateTrackerAsync();
		return ToFeatureMediaDto(featureId, media);
	}

	public async Task DeleteFeatureMediaAsync(Guid featureId, Guid mediaId, CancellationToken cancellationToken = default)
	{
		var media = await this._db.FeatureMedia.Include(item => item.Feature)
			.FirstOrDefaultAsync(item => item.Id == mediaId && item.FeatureId == featureId, cancellationToken)
			?? throw new KeyNotFoundException("The tracker media item was not found.");
		this._db.FeatureMedia.Remove(media);
		await this._db.SaveChangesAsync(cancellationToken);
		await this.InvalidateTrackerAsync();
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
		await this._db.SaveChangesAsync(cancellationToken);
		await this.InvalidateTrackerAsync();
	}

	public async Task<FeatureMediaFile?> GetFeatureMediaAsync(Guid featureId, Guid mediaId, bool includeUnpublished, CancellationToken cancellationToken = default, bool disabledOnly = false)
	{
		var media = await this._db.FeatureMedia.AsNoTracking()
			.Where(item => item.Id == mediaId && item.FeatureId == featureId && (disabledOnly ? !item.Feature.IsActive : item.Feature.IsActive && (includeUnpublished || (item.IsPublic && item.Feature.IsPublic))))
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
		await this._db.SaveChangesAsync(cancellationToken);
		await this.InvalidateTrackerAsync();
	}

	public async Task SetFeatureActiveAsync(Guid featureId, bool isActive, CancellationToken cancellationToken = default)
	{
		var feature = await this._db.Features.FirstOrDefaultAsync(item => item.Id == featureId, cancellationToken)
			?? throw new KeyNotFoundException("The feature was not found.");
		feature.IsActive = isActive;
		feature.UpdatedAt = DateTimeOffset.UtcNow;
		await this._db.SaveChangesAsync(cancellationToken);
		await this.InvalidateTrackerAsync();
	}

	public async Task AddPullRequestAsync(Guid implementationId, string url, long? actorDiscordUserId, string? actorName = null, string source = "activity", CancellationToken cancellationToken = default,
		uint? expectedVersion = null, bool replaceNotes = false, string? notes = null)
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
				await this._db.SaveChangesAsync(cancellationToken);
				await this.InvalidateTrackerAsync();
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
			{
				existingPullRequest.Url = pullRequest.Url;
				existingPullRequest.Title = pullRequest.Title;
				existingPullRequest.State = pullRequest.State;
				existingPullRequest.IsDraft = pullRequest.IsDraft;
				existingPullRequest.LastCheckedAt = pullRequest.LastCheckedAt;
				existingPullRequest.NextCheckAt = pullRequest.NextCheckAt;
				existingPullRequest.LastSuccessfulCheckAt = pullRequest.LastSuccessfulCheckAt;
				existingPullRequest.LastSyncOutcome = pullRequest.LastSyncOutcome;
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
			existingPullRequest.LastSuccessfulCheckAt = pullRequest.LastSuccessfulCheckAt;
			existingPullRequest.LastSyncOutcome = pullRequest.LastSyncOutcome;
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
		if (replaceNotes)
			ApplyConfirmedNotes(implementation, notes, actorDiscordUserId, actorName, source);
		await this._db.SaveChangesAsync(cancellationToken);

		await this.InvalidateTrackerAsync();
	}

	public async Task RecordReleaseAsync(Guid implementationId, string version, string? releaseUrl, long? actorDiscordUserId, string? actorName = null, string source = "activity", CancellationToken cancellationToken = default,
		uint? expectedVersion = null, bool replaceNotes = false, string? notes = null)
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
		await this._db.SaveChangesAsync(cancellationToken);

		await this.InvalidateTrackerAsync();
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

		await this.InvalidateTrackerAsync();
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
		if (notes?.Length > 4000)
			throw new ArgumentException("Notes cannot exceed 4,000 characters.", nameof(notes));

		var previous = implementation.Notes;
		implementation.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
		if (!string.Equals(previous, implementation.Notes, StringComparison.Ordinal))
			AddAudit(implementation, "notes-updated", "Updated the private implementation note", previous, implementation.Notes, source, actorId, actorName);
	}

	public async Task UpdateNotesAsync(Guid implementationId, string? notes, long? actorDiscordUserId, string? actorName = null, string source = "activity", CancellationToken cancellationToken = default,
		uint? expectedVersion = null)
	{
		if (notes?.Length > 4000)
			throw new ArgumentException("Notes cannot exceed 4,000 characters.", nameof(notes));

		var implementation = await this.LoadImplementationAsync(implementationId, cancellationToken)
			?? throw new KeyNotFoundException("The implementation was not found.");
		CheckImplementationVersion(implementation, expectedVersion);
		var previousNotes = implementation.Notes;
		implementation.Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
		implementation.UpdatedByDiscordUserId = actorDiscordUserId;
		implementation.UpdatedAt = DateTimeOffset.UtcNow;
		if (!string.Equals(previousNotes, implementation.Notes, StringComparison.Ordinal))
			AddAudit(implementation, "notes-updated", "Updated the private implementation note", previousNotes, implementation.Notes, source, actorDiscordUserId, actorName);
		await this._db.SaveChangesAsync(cancellationToken);

		await this.InvalidateTrackerAsync();
	}

	public async Task SetManualImplementationAsync(Guid implementationId, ImplementationStatus status, string? version, string? commitUrl, long? actorDiscordUserId, string? actorName, string source = "activity", CancellationToken cancellationToken = default,
		uint? expectedVersion = null, bool replaceNotes = false, string? notes = null)
	{

		var implementation = await this.LoadImplementationAsync(implementationId, cancellationToken)
			?? throw new KeyNotFoundException("The implementation was not found.");
		CheckImplementationVersion(implementation, expectedVersion);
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

		if (replaceNotes)
			ApplyConfirmedNotes(implementation, notes, actorDiscordUserId, actorName, source);
		await this._db.SaveChangesAsync(cancellationToken);

		await this.InvalidateTrackerAsync();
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
					var releaseCheck = await this._gitHub.CheckReleaseContainmentAsync(
						pullRequest.RepositoryOwner,
						pullRequest.RepositoryName,
						mergeCommitSha,
						mergedAt,
						releases,
						token);
					result = result with
					{
						DiscoveredRelease = releaseCheck.Release,
						Outcome = releaseCheck.Release is not null ? GitHubSyncOutcome.ReleaseFound
							: releaseCheck.Complete ? GitHubSyncOutcome.WaitingForRelease : GitHubSyncOutcome.ReleaseCheckFailed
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
		pullRequest.LastSyncOutcome = result.Outcome;
		if (result.Snapshot is not { } snapshot)
			return false;

		pullRequest.LastSuccessfulCheckAt = result.CheckedAt;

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

	private static string GetFeatureDetailsCacheKey(string key, bool includeUnpublished)
		=> $"tracker:feature:{key}:{(includeUnpublished ? "all" : "public")}:v7";

	internal Task InvalidateTrackerAsync()
		=> this._updates.PublishAsync();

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

public sealed record FeatureSummaryDto(Guid Id, string Key, string CustomId, string Title, string? Description, string? Category, DateOnly? DiscordReleaseDate, int IncompleteCount, int ReleasedCount, uint? Revision = null, bool IsActive = true);
public sealed record FeatureVisibilityDto(Guid Id, string Title, string? Description, DateOnly? DiscordReleaseDate, bool IsActive, bool IsPublic, IReadOnlyList<FeatureReferenceDto> References, IReadOnlyList<FeatureMediaDto> Media, uint Revision);
public sealed record FeatureReferenceInput(FeatureReferenceKind Kind, string Url);
public sealed record FeatureReferenceDto(string Kind, string Url);
public sealed record FeatureMediaDto(Guid Id, string Description, string ContentType, int SortOrder, string Url, bool IsPublic);
public sealed record SetFeatureMediaPublicRequest(bool IsPublic);
public sealed record FeatureMediaFile(string Path, string ContentType);
public sealed record LibraryFeatureStatusDto(string FeatureTitle, string Status);
public sealed record FeatureDetailsDto(Guid Id, string Key, string CustomId, string Title, string? Description, string? Category, string? DocumentationUrl, DateTimeOffset UpdatedAt, string? PublicPageUrl, IReadOnlyList<StatusCountDto> StatusCounts, IReadOnlyList<LanguageCountDto> LanguageBreakdown, IReadOnlyList<ImplementationDto> Libraries, IReadOnlyList<FeatureReferenceDto> References, IReadOnlyList<FeatureMediaDto> Media, bool IsActive = true);
public sealed record StatusCountDto(string Name, int Count);
public sealed record LanguageCountDto(string Language, IReadOnlyDictionary<string, int> StatusCounts);
public sealed record ImplementationDto(Guid Id, string LibraryKey, string Name, string Language, string? RepositoryUrl, string Status, string? Notes, bool ManualTracking, string? Version, string? ImplementationUrl, string? CommitUrl, IReadOnlyList<ReleaseDto> Releases, PullRequestDto? PullRequest, uint ImplementationRevision, uint LibraryRevision, bool IsLibraryActive = true, string? LibraryRoleName = null);
public sealed record LibraryCreationResult(string Name, string Language, string RepositoryUrl, int FeatureCount);
public sealed record TrackedLibraryOptionDto(string Key, string Name);
public sealed record LibraryRemovalResult(string Name, int FeatureCount);
public sealed record ImplementationAuditDto(string EventType, string Summary, string? PreviousValue, string? NewValue, string Source, string? ActorDiscordUserId, string? ActorName, DateTimeOffset OccurredAt, string? ActorAvatarUrl = null);
public sealed record ReleaseDto(string Version, string? Url, DateTimeOffset ReleasedAt);
public sealed record PullRequestDto(string Url, string? Title, PullRequestState State, bool IsDraft, DateTimeOffset? MergedAt);
