// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Data;

/// <summary>
/// Read-only projection for the unauthenticated public site. The database role
/// used by this context is granted access to the view only, never tracker tables.
/// </summary>
public sealed class PublicTrackerDbContext(DbContextOptions<PublicTrackerDbContext> options) : DbContext(options)
{
	public DbSet<PublicFeatureRow> Features => this.Set<PublicFeatureRow>();
	public DbSet<PublicFeatureReferenceRow> FeatureReferences => this.Set<PublicFeatureReferenceRow>();
	public DbSet<PublicFeatureMediaRow> FeatureMedia => this.Set<PublicFeatureMediaRow>();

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
		features.Property(row => row.PullRequestLink).HasColumnName("PullRequestLink").HasColumnType("jsonb");
		features.Property(row => row.CommitUrl).HasColumnName("CommitUrl");
		features.Property(row => row.DiscordReleaseDate).HasColumnName("DiscordReleaseDate").HasColumnType("date");

		var references = modelBuilder.Entity<PublicFeatureReferenceRow>();
		references.HasNoKey().ToView("public_feature_references", "public");
		references.Property(row => row.FeatureKey).HasColumnName("FeatureKey");
		references.Property(row => row.Kind).HasColumnName("Kind");
		references.Property(row => row.Url).HasColumnName("Url");
		references.Property(row => row.SortOrder).HasColumnName("SortOrder");

		var media = modelBuilder.Entity<PublicFeatureMediaRow>();
		media.HasNoKey().ToView("public_feature_media", "public");
		media.Property(row => row.FeatureKey).HasColumnName("FeatureKey");
		media.Property(row => row.MediaId).HasColumnName("MediaId");
		media.Property(row => row.StorageKey).HasColumnName("StorageKey");
		media.Property(row => row.ContentType).HasColumnName("ContentType");
		media.Property(row => row.Description).HasColumnName("Description");
		media.Property(row => row.SortOrder).HasColumnName("SortOrder");
	}
}
