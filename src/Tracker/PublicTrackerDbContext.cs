// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

/// <summary>
/// Read-only projection for the unauthenticated public site. The database role
/// used by this context is granted access to the view only, never tracker tables.
/// </summary>
public sealed class PublicTrackerDbContext(DbContextOptions<PublicTrackerDbContext> options) : DbContext(options)
{
	public DbSet<PublicFeatureRow> Features => this.Set<PublicFeatureRow>();

	protected override void OnModelCreating(ModelBuilder modelBuilder)
	{
		var features = modelBuilder.Entity<PublicFeatureRow>();
		features.HasNoKey().ToView("public_feature_catalog", "public");
		features.Property(row => row.FeatureId).HasColumnName("FeatureId");
		features.Property(row => row.FeatureKey).HasColumnName("FeatureKey");
		features.Property(row => row.Title).HasColumnName("Title");
		features.Property(row => row.Description).HasColumnName("Description");
		features.Property(row => row.Category).HasColumnName("Category");
		features.Property(row => row.LibraryKey).HasColumnName("LibraryKey");
		features.Property(row => row.LibraryName).HasColumnName("LibraryName");
		features.Property(row => row.Language).HasColumnName("Language");
		features.Property(row => row.RepositoryUrl).HasColumnName("RepositoryUrl");
		features.Property(row => row.Status).HasColumnName("Status");
		features.Property(row => row.Version).HasColumnName("Version");
		features.Property(row => row.PullRequestLinks).HasColumnName("PullRequestLinks").HasColumnType("jsonb");
		features.Property(row => row.CommitUrl).HasColumnName("CommitUrl");
		features.Property(row => row.DiscordReleaseDate).HasColumnName("DiscordReleaseDate").HasColumnType("date");
	}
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
	public string? PullRequestLinks { get; set; }
	public string? CommitUrl { get; set; }
	public DateOnly? DiscordReleaseDate { get; set; }
}

public sealed record PublicFeatureDto(
	string Key,
	string Title,
	string? Description,
	string? Category,
	IReadOnlyList<PublicLibraryStatusDto> Libraries);

public sealed record PublicLibraryStatusDto(string Name, string Language, string? RepositoryUrl, string Status, string? Version, IReadOnlyList<PublicPullRequestLink> PullRequests, string? CommitUrl);
public sealed record PublicPullRequestLink(string Url, int Number);
