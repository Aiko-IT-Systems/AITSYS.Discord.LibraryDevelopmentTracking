// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

namespace AITSYS.Discord.LibraryDevelopmentTracking.Entities;

public sealed class PublicFeatureReferenceRow
{
	public required string FeatureKey { get; set; }
	public required string Kind { get; set; }
	public required string Url { get; set; }
	public int SortOrder { get; set; }
}

public sealed class PublicFeatureMediaRow
{
	public required string FeatureKey { get; set; }
	public Guid MediaId { get; set; }
	public required string StorageKey { get; set; }
	public required string ContentType { get; set; }
	public required string Description { get; set; }
	public int SortOrder { get; set; }
}

public sealed class PublicFeatureRow
{
	public Guid FeatureId { get; set; }
	public required string FeatureKey { get; set; }
	public required string Title { get; set; }
	public string? Description { get; set; }
	public string? Category { get; set; }
	public string? LibraryKey { get; set; }
	public string? LibraryName { get; set; }
	public string? Language { get; set; }
	public string? RepositoryUrl { get; set; }
	public string? Status { get; set; }
	public string? Version { get; set; }
	public string? PullRequestLink { get; set; }
	public string? CommitUrl { get; set; }
	public DateOnly? DiscordReleaseDate { get; set; }
}
