// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using System.Text.RegularExpressions;

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

public sealed partial class TrackerService
{
	public async Task<LibraryCreationResult> CreateLibraryAsync(string name, string repositoryUrl, long actorDiscordUserId, string actorName, string source = "discord-command", bool designPreview = false, CancellationToken cancellationToken = default)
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

		var primarySettings = await GuildRoleSettings.FindAsync(this._db, this._config.DiscordConfig.DiscordGuild, cancellationToken);
		var configuredRole = primarySettings?.LibraryRoles().FirstOrDefault(pair => string.Equals(pair.Value, cleanName, StringComparison.OrdinalIgnoreCase)).Key ?? 0;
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

	public async Task<LibraryRemovalResult> DeactivateLibraryAsync(string libraryKey, long actorDiscordUserId, string actorName, string source = "discord-command", Guid? expectedId = null, uint? expectedVersion = null, int? expectedTrackedFeatureCount = null, int? expectedActiveFeatureCount = null, CancellationToken cancellationToken = default)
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
		CancellationToken cancellationToken, bool requireActive = false)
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
		if (requireActive && !library.IsActive)
			throw new KeyNotFoundException("The active library was not found.");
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

	[GeneratedRegex("[^a-z0-9.+-]+")]
	private static partial Regex CleanNameRegex();
}
