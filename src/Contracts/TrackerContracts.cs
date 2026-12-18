// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Contracts;

public sealed record FeatureSummaryDto(Guid Id, string Key, string CustomId, string Title, string? Description, string? Category, DateOnly? DiscordReleaseDate, int IncompleteCount, int ReleasedCount, uint? Revision = null, bool IsActive = true, bool IsPublic = false);
public sealed record FeatureVisibilityDto(Guid Id, string Title, string? Description, DateOnly? DiscordReleaseDate, bool IsActive, bool IsPublic, IReadOnlyList<FeatureReferenceDto> References, IReadOnlyList<FeatureMediaDto> Media, uint Revision);
public sealed record FeatureReferenceInput(FeatureReferenceKind Kind, string Url);
public sealed record FeatureReferenceDto(string Kind, string Url);
public sealed record FeatureMediaDto(Guid Id, string Description, string ContentType, int SortOrder, string Url, bool IsPublic);
public sealed record SetFeatureMediaPublicRequest(bool IsPublic);
public sealed record FeatureMediaFile(string Path, string ContentType);
public sealed record LibraryListingsDto(IReadOnlyList<LibraryListingOptionDto> Libraries, IReadOnlyList<LibraryFeatureListingDto> Rows);
public sealed record LibraryListingOptionDto(Guid Id, string Key, string Name, string Language, string? RepositoryUrl, uint Version);
public sealed record LibraryFeatureListingDto(Guid LibraryId, string LibraryName, string Language, string LibraryKey, string? RepositoryUrl, string? LibraryRoleName, Guid FeatureId, string FeatureTitle, string Status, string? PullRequestUrl, int? PullRequestNumber, string? CommitUrl, bool HasNote, Guid ImplementationId);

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
