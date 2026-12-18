// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.RegularExpressions;

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

public sealed partial class TrackerService
{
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
		var keyBase = CleanTitleRegex().Replace(cleanTitle.ToLowerInvariant(), "-").Trim('-');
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
		return new FeatureSummaryDto(feature.Id, feature.Key, $"feature-{feature.Id:N}".ToLowerInvariant(), feature.Title, feature.Description, feature.Category, feature.DiscordReleaseDate, feature.Implementations.Count, 0, feature.Version, feature.IsActive, feature.IsPublic);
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

	public async Task<uint> UpdateFeatureMetadataAsync(Guid featureId, string title, string? description, DateOnly? discordReleaseDate, bool isActive, bool isPublic, IReadOnlyList<FeatureReferenceInput>? references = null, uint? expectedVersion = null, CancellationToken cancellationToken = default)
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

	[GeneratedRegex("[^a-z0-9.+-]+")]
	private static partial Regex CleanTitleRegex();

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

	[GeneratedRegex("^/[^/]+/[^/]+/commit/[0-9a-f]{7,40}/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex CommitUrlRegex { get; }

	[GeneratedRegex("^/[^/]+/[^/]+/pull/[1-9][0-9]*/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex PullRequestUrlRegex { get; }

	[GeneratedRegex("^/channels/[0-9]{17,20}/[0-9]{17,20}(?:/[0-9]{17,20})?/?$", RegexOptions.CultureInvariant)]
	private static partial Regex DiscordChannelAndMessageRegex { get; }
}
