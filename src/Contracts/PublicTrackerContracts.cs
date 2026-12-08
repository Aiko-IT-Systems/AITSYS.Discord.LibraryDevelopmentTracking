// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.Json.Serialization;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Contracts;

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

public sealed record PublicFeatureDto(
	string Key,
	string Title,
	string? Description,
	string? Category,
	IReadOnlyList<PublicLibraryStatusDto> Libraries);

public sealed record PublicLibraryStatusDto(string Name, string Language, string? RepositoryUrl, string Status, string? Version, PublicPullRequestLink? PullRequest, string? CommitUrl);
public sealed record PublicPullRequestLink(string Url, int Number);
