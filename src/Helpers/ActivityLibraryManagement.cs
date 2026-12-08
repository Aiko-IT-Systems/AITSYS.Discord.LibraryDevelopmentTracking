// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;
using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

internal static class ActivityLibraryManagement
{
	private const int MaxRows = 100;

	internal static async Task<Catalog> ReadAsync(TrackerDbContext db, string? search, bool? active, CancellationToken cancellationToken)
	{
		var query = db.Libraries.AsNoTracking();
		if (active is { } isActive)
			query = query.Where(item => item.IsActive == isActive);

		if (!string.IsNullOrWhiteSpace(search))
		{
			var value = search.Trim().ToLowerInvariant();
			if (value.Length > 160)
				value = value[..160];

			query = query.Where(item => item.Name.ToLower().Contains(value)
				|| item.Language.ToLower().Contains(value)
				|| (item.RepositoryUrl != null && item.RepositoryUrl.ToLower().Contains(value)));
		}

		var libraries = await query.OrderByDescending(item => item.IsActive).ThenBy(item => item.Name).ThenBy(item => item.Id)
			.Select(item => new Library(item.Id, item.Key, item.Name, item.Language, item.RepositoryUrl, item.IsActive, item.Version,
				item.Implementations.Count, item.Implementations.Count(implementation => implementation.Feature.IsActive)))
			.Take(MaxRows + 1).ToArrayAsync(cancellationToken);
		return new([.. libraries.Take(MaxRows).Select(item => item with { RepositoryUrl = SafeRepositoryUrl(item.RepositoryUrl) })],
			libraries.Length > MaxRows);
	}

	internal static async Task<Usage> ReadUsageAsync(TrackerDbContext db, Guid id, CancellationToken cancellationToken)
	{
		// Project counts, version and detail in the same SQL statement so the archive preview is one snapshot.
		var usage = await db.Libraries.AsNoTracking().Where(item => item.Id == id)
			.Select(item => new
			{
				Library = new Library(item.Id, item.Key, item.Name, item.Language, item.RepositoryUrl, item.IsActive, item.Version,
					item.Implementations.Count, item.Implementations.Count(implementation => implementation.Feature.IsActive)),
				Trackers = item.Implementations.OrderByDescending(implementation => implementation.Feature.IsActive)
					.ThenBy(implementation => implementation.Feature.Title).ThenBy(implementation => implementation.FeatureId)
					.Select(implementation => new UsageRow(implementation.FeatureId, implementation.Feature.Title,
						implementation.Feature.IsActive, implementation.Status))
					.Take(MaxRows).ToArray()
			}).SingleOrDefaultAsync(cancellationToken) ?? throw new KeyNotFoundException("The library was not found.");

		return new(usage.Library with { RepositoryUrl = SafeRepositoryUrl(usage.Library.RepositoryUrl) }, usage.Trackers);
	}

	internal static Task<LibraryCreationResult> CreateAsync(TrackerService tracker, CreateRequest request, long actorId, string actorName, bool designPreview, CancellationToken cancellationToken)
	{
		var repositoryUrl = SafeRepositoryUrl(request.RepositoryUrl?.Trim())
			?? throw new ArgumentException("Enter a valid https://github.com/{owner}/{repository} URL.");
		return tracker.CreateLibraryAsync(request.Name ?? string.Empty, repositoryUrl, actorId, actorName, source: "activity", designPreview: designPreview, cancellationToken: cancellationToken);
	}

	internal static async Task<LibraryRemovalResult> ArchiveAsync(TrackerDbContext db, TrackerService tracker, Guid id, ArchiveRequest request, long actorId, string actorName, CancellationToken cancellationToken)
	{
		if (request.ExpectedVersion is not uint version || request.ExpectedTrackedFeatureCount is not int trackedCount
			|| request.ExpectedActiveFeatureCount is not int activeCount || activeCount < 0 || trackedCount < activeCount)
			throw new ArgumentException("Preview the library's archive impact before applying it.");

		var key = await db.Libraries.AsNoTracking().Where(item => item.Id == id).Select(item => item.Key)
			.SingleOrDefaultAsync(cancellationToken) ?? throw new KeyNotFoundException("The library was not found.");
		return await tracker.DeactivateLibraryAsync(key, actorId, actorName, source: "activity", expectedId: id,
			expectedVersion: version, expectedTrackedFeatureCount: trackedCount, expectedActiveFeatureCount: activeCount, cancellationToken: cancellationToken);
	}

	internal static Task<LibraryRemovalResult> ChangeArchivedAsync(TrackerService tracker, Guid id, ArchiveRequest request, bool delete,
		long actorId, string actorName, CancellationToken cancellationToken)
	{
		return request.ExpectedVersion is not uint version || version is 0 || request.ExpectedTrackedFeatureCount is not int trackedCount
			|| request.ExpectedActiveFeatureCount is not int activeCount || activeCount < 0 || trackedCount < activeCount
			? throw new ArgumentException("Open a fresh library confirmation before applying the change.")
			: tracker.ChangeArchivedLibraryAsync(id, version, trackedCount, activeCount, delete, actorId, actorName, cancellationToken);
	}

	internal static Task<Library> EditAsync(TrackerService tracker, Guid id, EditRequest request, IReadOnlyDictionary<ulong, string> roleMapping,
		long actorId, string actorName, CancellationToken cancellationToken)
	{
		if (request.ExpectedVersion is not uint version || version is 0)
			throw new ArgumentException("Reload the library before editing it.");

		var repositoryUrl = string.IsNullOrWhiteSpace(request.RepositoryUrl) ? null : SafeRepositoryUrl(request.RepositoryUrl.Trim())
			?? throw new ArgumentException("Enter a valid https://github.com/{owner}/{repository} URL.");
		return tracker.EditLibraryAsync(id, request.Name ?? string.Empty, request.Language ?? string.Empty, repositoryUrl, version,
			roleMapping, actorId, actorName, cancellationToken);
	}

	private static string? SafeRepositoryUrl(string? value)
		=> GitHubPullRequestClient.TryParseRepositoryUrl(value, out var repository) && repository is not null
			&& repository.Owner.All(character => char.IsAsciiLetterOrDigit(character) || character is '-')
			&& repository.Name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.')
			&& repository.Name is not "." and not ".." ? repository.Url : null;

	internal sealed record EditRequest(string? Name, string? RepositoryUrl, string? Language, uint? ExpectedVersion);
	internal sealed record CreateRequest(string? Name, string? RepositoryUrl);
	internal sealed record ArchiveRequest(uint? ExpectedVersion, int? ExpectedTrackedFeatureCount, int? ExpectedActiveFeatureCount);
	internal sealed record Catalog(Library[] Libraries, bool Truncated);
	internal sealed record Usage(Library Library, UsageRow[] Trackers);
	internal sealed record Library(Guid Id, string Key, string Name, string Language, string? RepositoryUrl, bool IsActive, uint Version,
		int TrackedFeatureCount, int ActiveFeatureCount);
	internal sealed record UsageRow(Guid Id, string Title, bool IsActive, ImplementationStatus Status);
}
