// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Services;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Entities;

public enum ImplementationStatus
{
	NotStarted,
	InProgress,
	InReview,
	ReadyForRelease,
	Released
}

public enum PullRequestState
{
	Open,
	Closed,
	Merged
}

public sealed class TrackedFeature
{
	public uint Version { get; set; }
	public Guid Id { get; set; } = Guid.NewGuid();
	public required string Key { get; set; }
	public required string Title { get; set; }
	public string? Description { get; set; }
	public string? Category { get; set; }
	public DateOnly? DiscordReleaseDate { get; set; }
	public string? DocumentationUrl { get; set; }
	public string? ExternalReference { get; set; }
	public bool IsPublic { get; set; }
	public int SortOrder { get; set; }
	public bool IsActive { get; set; } = true;
	public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
	public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
	public List<FeatureImplementation> Implementations { get; set; } = [];
	public List<TrackedFeatureReference> References { get; set; } = [];
	public List<TrackedFeatureMedia> Media { get; set; } = [];
}

public enum FeatureReferenceKind
{
	GremlinDocumentationCommit,
	DocumentationPullRequest,
	Announcement
}

public sealed class TrackedFeatureReference
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public Guid FeatureId { get; set; }
	public TrackedFeature Feature { get; set; } = null!;
	public FeatureReferenceKind Kind { get; set; }
	public required string Url { get; set; }
	public int SortOrder { get; set; }
}

public sealed class TrackedFeatureMedia
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public Guid FeatureId { get; set; }
	public TrackedFeature Feature { get; set; } = null!;
	public required string StorageKey { get; set; }
	public required string ContentType { get; set; }
	public required string Description { get; set; }
	public bool IsPublic { get; set; }
	public int SortOrder { get; set; }
	public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class TrackedLibrary
{
	public uint Version { get; set; }
	public Guid Id { get; set; } = Guid.NewGuid();
	public required string Key { get; set; }
	public required string Name { get; set; }
	public required string Language { get; set; }
	public string? RepositoryUrl { get; set; }
	public string? DiscordRoleId { get; set; }
	public int SortOrder { get; set; }
	public bool IsActive { get; set; } = true;
	public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
	public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
	public List<FeatureImplementation> Implementations { get; set; } = [];
}

public sealed class FeatureImplementation
{
	public uint Version { get; set; }
	public Guid Id { get; set; } = Guid.NewGuid();
	public Guid FeatureId { get; set; }
	public TrackedFeature Feature { get; set; } = null!;
	public Guid LibraryId { get; set; }
	public TrackedLibrary Library { get; set; } = null!;
	public ImplementationStatus Status { get; set; } = ImplementationStatus.NotStarted;
	public string? Notes { get; set; }
	public string? ReferenceUrl { get; set; }
	public bool ManualTracking { get; set; }
	public long? UpdatedByDiscordUserId { get; set; }
	public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
	public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
	public TrackedPullRequest? PullRequest { get; set; }
	public List<TrackedRelease> Releases { get; set; } = [];
	public List<ImplementationStatusEvent> StatusEvents { get; set; } = [];
	public List<ImplementationAuditEntry> AuditEntries { get; set; } = [];
}

public sealed class TrackedPullRequest
{
	public uint Version { get; set; }
	public Guid Id { get; set; } = Guid.NewGuid();
	public Guid ImplementationId { get; set; }
	public FeatureImplementation Implementation { get; set; } = null!;
	public required string RepositoryOwner { get; set; }
	public required string RepositoryName { get; set; }
	public int Number { get; set; }
	public required string Url { get; set; }
	public string? Title { get; set; }
	public PullRequestState State { get; set; } = PullRequestState.Open;
	public bool IsDraft { get; set; }
	public DateTimeOffset? LastCheckedAt { get; set; }
	public DateTimeOffset? NextCheckAt { get; set; }
	public DateTimeOffset? LastSuccessfulCheckAt { get; set; }
	public GitHubSyncOutcome? LastSyncOutcome { get; set; }
	public DateTimeOffset? MergedAt { get; set; }
	public DateTimeOffset? ClosedAt { get; set; }
	public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class TrackedRelease
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public Guid ImplementationId { get; set; }
	public FeatureImplementation Implementation { get; set; } = null!;
	public required string Version { get; set; }
	public string? ReleaseUrl { get; set; }
	public long? RecordedByDiscordUserId { get; set; }
	public DateTimeOffset ReleasedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ImplementationStatusEvent
{
	public long Id { get; set; }
	public Guid ImplementationId { get; set; }
	public FeatureImplementation Implementation { get; set; } = null!;
	public ImplementationStatus? PreviousStatus { get; set; }
	public ImplementationStatus NewStatus { get; set; }
	public required string Source { get; set; }
	public long? ActorDiscordUserId { get; set; }
	public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class ImplementationAuditEntry
{
	public long Id { get; set; }
	public Guid ImplementationId { get; set; }
	public FeatureImplementation Implementation { get; set; } = null!;
	public required string EventType { get; set; }
	public required string Summary { get; set; }
	public string? PreviousValue { get; set; }
	public string? NewValue { get; set; }
	public required string Source { get; set; }
	public long? ActorDiscordUserId { get; set; }
	public string? ActorName { get; set; }
	public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
}
