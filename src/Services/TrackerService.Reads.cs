// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

public sealed partial class TrackerService
{
	private static readonly string[] s_statusLabels = [.. Enum.GetValues<ImplementationStatus>().Select(GetStatusLabel)];
	private static readonly TimeSpan s_cacheLifetime = TimeSpan.FromMinutes(2);
	private static readonly JsonSerializerOptions s_cacheOptions = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
	public async Task<IReadOnlyList<FeatureSummaryDto>> GetFeaturesAsync(bool includeUnpublished = true, bool includeDisabled = false, CancellationToken cancellationToken = default)
	{
		var cacheKey = $"tracker:features:{(includeUnpublished ? "all" : "public")}:{(includeDisabled ? "with-disabled" : "active")}:v5";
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
				feature.IsActive ? feature.Implementations.Count(implementation => implementation.Library.IsActive && implementation.Status != ImplementationStatus.Released) : 0,
				feature.IsActive ? feature.Implementations.Count(implementation => implementation.Library.IsActive && implementation.Status == ImplementationStatus.Released) : 0,
				null, feature.IsActive, feature.IsPublic))
			.ToListAsync(cancellationToken);
		await this._cache.WriteAsync(cacheKey, features, generation, s_cacheLifetime, s_cacheOptions, cancellationToken);
		return features;
	}

	internal async Task<(Guid Id, string Name)[]> ResolveLibrariesAsync(IReadOnlyDictionary<ulong, string> roleMapping, IEnumerable<ulong> roleIds,
		CancellationToken cancellationToken = default)
	{
		var roles = roleIds.Distinct().Where(roleMapping.ContainsKey)
			.Select(roleId => (Id: roleId.ToString(CultureInfo.InvariantCulture), Target: roleMapping[roleId])).ToArray();
		if (roles.Length is 0)
			return [];

		var legacy = roles.Where(role => !Guid.TryParse(role.Target, out _)).ToArray();
		var ids = legacy.Select(role => role.Id).ToArray();
		var names = legacy.Select(role => role.Target.ToLowerInvariant()).ToArray();
		var explicitIds = roles.Where(role => Guid.TryParse(role.Target, out _)).Select(role => Guid.Parse(role.Target)).Distinct().ToArray();
		var libraries = await this._db.Libraries.AsNoTracking()
			.Where(item => explicitIds.Contains(item.Id) || (item.DiscordRoleId != null ? ids.Contains(item.DiscordRoleId) : names.Contains(item.Name.ToLower())))
			.Select(item => new { item.Id, item.Name, item.DiscordRoleId }).ToArrayAsync(cancellationToken);

		// Once a library is bound to the role, its display name is no longer an authorization key.
		return [.. roles.SelectMany(role =>
		{
			if (Guid.TryParse(role.Target, out var target))
				return libraries.Where(item => item.Id == target).Select(item => (item.Id, item.Name));
			var bound = libraries.Where(item => item.DiscordRoleId == role.Id).Select(item => (item.Id, item.Name)).ToArray();
			return bound.Length is not 0 ? bound : libraries.Where(item => item.DiscordRoleId is null
				&& string.Equals(item.Name, role.Target, StringComparison.OrdinalIgnoreCase)).Select(item => (item.Id, item.Name));
		}).DistinctBy(item => item.Id)];
	}

	public async Task<IReadOnlyList<LibraryFeatureStatusDto>> GetLibraryStatusesAsync(string libraryName, bool includeUnpublished, CancellationToken cancellationToken = default)
	{
		var normalizedName = libraryName.ToLowerInvariant();
		var rows = await this._db.Implementations.AsNoTracking()
			.Where(implementation => implementation.Feature.IsActive && (includeUnpublished || implementation.Feature.IsPublic) && implementation.Library.IsActive
				&& implementation.Library.Name.ToLower() == normalizedName)
			.OrderBy(implementation => implementation.Feature.SortOrder)
			.ThenBy(implementation => implementation.Feature.Title)
			.Select(implementation => new { implementation.Feature.Title, implementation.Status })
			.ToListAsync(cancellationToken);
		return [.. rows.Select(row => new LibraryFeatureStatusDto(row.Title, GetStatusLabel(row.Status)))];
	}

	internal async Task<LibraryListingsDto> GetLibraryFeatureListingsAsync(bool includeUnpublished, CancellationToken cancellationToken)
	{
		var libraries = await this._db.Libraries.AsNoTracking()
			.Where(library => library.IsActive)
			.OrderBy(library => library.Name)
			.ThenBy(library => library.Key)
			.Select(library => new LibraryListingOptionDto(library.Id, library.Key, library.Name, library.Language, library.RepositoryUrl, library.Version))
			.ToListAsync(cancellationToken);
		var rows = await this._db.Implementations.AsNoTracking()
			.Where(item => item.Library.IsActive && item.Feature.IsActive && (includeUnpublished || item.Feature.IsPublic))
			.OrderBy(item => item.Library.Name)
			.ThenByDescending(item => item.Feature.DiscordReleaseDate ?? DateOnly.FromDateTime(item.Feature.CreatedAt.UtcDateTime))
			.ThenByDescending(item => item.Feature.SortOrder)
			.ThenBy(item => item.Feature.Title)
			.Select(item => new { item.Id, item.LibraryId, item.Library.Name, item.Library.Language, item.Library.Key, item.Library.RepositoryUrl, item.Library.DiscordRoleId, item.FeatureId, item.Feature.Title, item.Status,
				Url = item.PullRequest == null ? null : item.PullRequest.Url, Number = item.PullRequest == null ? (int?)null : item.PullRequest.Number, item.ReferenceUrl,
				HasNote = item.Notes != null && item.Notes != "" })
			.ToListAsync(cancellationToken);
		var roleMappings = await GuildRoleSettings.ReadLibraryRolesAsync(this._db, this._config.DiscordConfig, cancellationToken);
		return new LibraryListingsDto(libraries, [.. rows.Select(row => new LibraryFeatureListingDto(row.LibraryId, row.Name, row.Language, row.Key, row.RepositoryUrl,
			GetLibraryRoleName(row.DiscordRoleId, roleMappings), row.FeatureId, row.Title,
			GetStatusLabel(row.Status), GitHubPullRequestClient.TryParsePullRequestUrl(row.Url, out _) ? row.Url : null, row.Number,
			TryParseGitHubCommitUrl(row.ReferenceUrl, out var commitUrl) ? commitUrl : null, row.HasNote, row.Id))]);
	}

	public async Task<FeatureDetailsDto?> GetFeatureAsync(string key, bool includeUnpublished = true, CancellationToken cancellationToken = default)
	{
		var cacheKey = GetFeatureDetailsCacheKey(key, includeUnpublished);
		var featureId = Guid.TryParse(key, out var parsedFeatureId) ? parsedFeatureId : Guid.Empty;
		var query = this._db.Features.AsNoTracking()
			.Where(item => item.IsActive && (includeUnpublished || item.IsPublic) && (item.Key == key || item.Id == featureId));
		if (!await query.AnyAsync(cancellationToken))
			return null;

		// Do not return an active cached detail after disablement or deletion.
		var generation = includeUnpublished ? await this._cache.GetGenerationAsync(cancellationToken) : null;
		var cached = await this._cache.ReadAsync<FeatureDetailsDto>(cacheKey, generation, s_cacheOptions, cancellationToken);
		if (cached is not null)
			return cached;
		var feature = await query.AsSplitQuery()
			.Include(item => item.References)
			.Include(item => item.Media)
			.Include(item => item.Implementations.Where(implementation => implementation.Library.IsActive)).ThenInclude(item => item.Library)
			.Include(item => item.Implementations).ThenInclude(item => item.PullRequest)
			.Include(item => item.Implementations).ThenInclude(item => item.Releases)
			.FirstOrDefaultAsync(cancellationToken);
		if (feature is null)
			return null;

		var roleMappings = await GuildRoleSettings.ReadLibraryRolesAsync(this._db, this._config.DiscordConfig, cancellationToken);
		var libraries = feature.Implementations.OrderBy(implementation => implementation.Library.Name)
			.Select(implementation => ToImplementationDto(implementation, roleMappings)).ToList();
		var breakdown = TrackerStatusBreakdown.Count(libraries.Select(library => (library.Language, library.Status)));
		var statusCounts = s_statusLabels.Select(status => new StatusCountDto(status, breakdown.Total(status))).ToList();
		var languageCounts = breakdown.Languages(s_statusLabels).Select(language => new LanguageCountDto(language.Language, language.Counts)).ToList();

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

		var cacheKey = $"tracker:pending-work:{(includeUnpublished ? "all" : "public")}:v2";
		var generation = await this._cache.GetGenerationAsync(cancellationToken);
		var pending = await this._cache.ReadAsync<Dictionary<string, string[]>>(cacheKey, generation, s_cacheOptions, cancellationToken);
		if (pending is null)
		{
			var rows = await this._db.Implementations.AsNoTracking()
				.Where(item => item.Feature.IsActive && item.Library.IsActive && (includeUnpublished || item.Feature.IsPublic)
					&& (item.Status == ImplementationStatus.NotStarted || item.Status == ImplementationStatus.InProgress || item.Status == ImplementationStatus.InReview))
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

	private static ImplementationDto ToImplementationDto(FeatureImplementation implementation, IReadOnlyDictionary<ulong, string> roleMappings)
	{
		var releases = implementation.Releases.OrderByDescending(release => release.ReleasedAt)
			.Select(release => new ReleaseDto(release.Version, release.ReleaseUrl, release.ReleasedAt)).ToArray();
		return new ImplementationDto(
			implementation.Id,
			implementation.Library.Key,
			implementation.Library.Name,
			implementation.Library.Language,
			implementation.Library.RepositoryUrl,
			GetStatusLabel(implementation.Status),
			implementation.Notes,
			implementation.ManualTracking,
			releases.FirstOrDefault()?.Version,
			implementation.PullRequest?.Url ?? implementation.ReferenceUrl,
			TryParseGitHubCommitUrl(implementation.ReferenceUrl, out var commitUrl) ? commitUrl : null,
			releases,
			implementation.PullRequest is { } pullRequest
				? new PullRequestDto(pullRequest.Url, pullRequest.Title, pullRequest.State, pullRequest.IsDraft, pullRequest.MergedAt)
				: null,
			implementation.Version,
			implementation.Library.Version,
			implementation.Library.IsActive,
			GetLibraryRoleName(implementation.Library.DiscordRoleId, roleMappings));
	}

	private static string? GetLibraryRoleName(string? roleId, IReadOnlyDictionary<ulong, string> roleMappings)
		=> ulong.TryParse(roleId, out var id) && roleMappings.TryGetValue(id, out var target) && !Guid.TryParse(target, out _) ? target : null;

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

	private static string GetFeatureDetailsCacheKey(string key, bool includeUnpublished)
		=> $"tracker:feature:{key}:{(includeUnpublished ? "all" : "public")}:v9";
}
