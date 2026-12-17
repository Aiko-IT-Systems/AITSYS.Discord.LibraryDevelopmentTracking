// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Handlers;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Data;

public sealed class TrackerDbContext(DbContextOptions<TrackerDbContext> options) : DbContext(options)
{
	public DbSet<TrackedFeature> Features => this.Set<TrackedFeature>();
	public DbSet<TrackedFeatureReference> FeatureReferences => this.Set<TrackedFeatureReference>();
	public DbSet<TrackedFeatureMedia> FeatureMedia => this.Set<TrackedFeatureMedia>();
	public DbSet<TrackedLibrary> Libraries => this.Set<TrackedLibrary>();
	public DbSet<FeatureImplementation> Implementations => this.Set<FeatureImplementation>();
	public DbSet<TrackedPullRequest> PullRequests => this.Set<TrackedPullRequest>();
	public DbSet<TrackedRelease> Releases => this.Set<TrackedRelease>();
	public DbSet<ImplementationStatusEvent> StatusEvents => this.Set<ImplementationStatusEvent>();
	public DbSet<ImplementationAuditEntry> AuditEntries => this.Set<ImplementationAuditEntry>();

	// Feature/library creation both populate the same cross-product. Serialize that workflow
	// at the database, not just in one bot process, and lock before reading either side.
	internal Task<IDbContextTransaction> BeginCatalogWriteAsync(CancellationToken cancellationToken)
		=> this.BeginLockedWriteAsync($"SELECT pg_advisory_xact_lock({1948352171}, {1})", cancellationToken);

	internal Task<IDbContextTransaction> BeginDocsSelectionWriteAsync(CancellationToken cancellationToken)
		=> this.BeginLockedWriteAsync($"SELECT pg_advisory_xact_lock({1948352171}, {2})", cancellationToken);

	internal Task<IDbContextTransaction> BeginGalleryWriteAsync(Guid featureId, CancellationToken cancellationToken)
		=> this.BeginLockedWriteAsync(GalleryLockCommand(featureId), cancellationToken);

	internal Task<int> LockGalleryAsync(Guid featureId, CancellationToken cancellationToken)
		=> this.Database.ExecuteSqlAsync(GalleryLockCommand(featureId), cancellationToken);

	private static FormattableString GalleryLockCommand(Guid featureId)
		=> $"SELECT pg_advisory_xact_lock(hashtextextended({featureId.ToString("D")}, 1948352171))";

	private async Task<IDbContextTransaction> BeginLockedWriteAsync(FormattableString lockCommand, CancellationToken cancellationToken)
	{
		var transaction = await this.Database.BeginTransactionAsync(cancellationToken);
		try
		{
			await this.Database.ExecuteSqlAsync(lockCommand, cancellationToken);
			return transaction;
		}
		catch
		{
			await transaction.DisposeAsync();
			throw;
		}
	}

	protected override void OnModelCreating(ModelBuilder modelBuilder)
	{
		modelBuilder.ConfigureBotRegistry();
		modelBuilder.ConfigureBotJoinEvidence();
		BotRegistrationRequest.Configure(modelBuilder);
		GuildRoleSettings.Configure(modelBuilder);
		ManagedTestingChannel.Configure(modelBuilder);
		ObservedTestingChannel.Configure(modelBuilder);

		var features = modelBuilder.Entity<TrackedFeature>();
		features.HasKey(entity => entity.Id);
		features.Property<uint>("Version").HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
		features.HasIndex(entity => entity.Key).IsUnique();
		features.HasIndex(entity => entity.ExternalReference).IsUnique().HasFilter("\"ExternalReference\" IS NOT NULL");
		features.Property(entity => entity.Key).HasMaxLength(120).IsRequired();
		features.Property(entity => entity.Title).HasMaxLength(200).IsRequired();
		features.Property(entity => entity.Category).HasMaxLength(120);
		features.Property(entity => entity.DiscordReleaseDate).HasColumnType("date");
		features.Property(entity => entity.ExternalReference).HasMaxLength(200);
		features.HasMany(entity => entity.References).WithOne(entity => entity.Feature).HasForeignKey(entity => entity.FeatureId).OnDelete(DeleteBehavior.Cascade);
		features.HasMany(entity => entity.Media).WithOne(entity => entity.Feature).HasForeignKey(entity => entity.FeatureId).OnDelete(DeleteBehavior.Cascade);

		var featureReferences = modelBuilder.Entity<TrackedFeatureReference>();
		featureReferences.HasKey(entity => entity.Id);
		featureReferences.Property<uint>("Version").HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
		featureReferences.HasIndex(entity => new { entity.FeatureId, entity.Kind }).IsUnique();
		featureReferences.Property(entity => entity.Kind).HasConversion<string>().HasMaxLength(32);
		featureReferences.Property(entity => entity.Url).HasMaxLength(500).IsRequired();

		var featureMedia = modelBuilder.Entity<TrackedFeatureMedia>();
		featureMedia.HasKey(entity => entity.Id);
		featureMedia.Property<uint>("Version").HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
		featureMedia.HasIndex(entity => new { entity.FeatureId, entity.SortOrder });
		featureMedia.Property(entity => entity.StorageKey).HasMaxLength(80).IsRequired();
		featureMedia.Property(entity => entity.ContentType).HasMaxLength(32).IsRequired();
		featureMedia.Property(entity => entity.Description).HasMaxLength(300).IsRequired();

		var libraries = modelBuilder.Entity<TrackedLibrary>();
		libraries.HasKey(entity => entity.Id);
		libraries.Property(entity => entity.Version).HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
		libraries.HasIndex(entity => entity.Key).IsUnique();
		libraries.Property(entity => entity.Key).HasMaxLength(120).IsRequired();
		libraries.Property(entity => entity.Name).HasMaxLength(160).IsRequired();
		libraries.Property(entity => entity.Language).HasMaxLength(80).IsRequired();
		libraries.Property(entity => entity.DiscordRoleId).HasMaxLength(24);

		var implementations = modelBuilder.Entity<FeatureImplementation>();
		implementations.HasKey(entity => entity.Id);
		implementations.Property(entity => entity.Version).HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
		implementations.HasIndex(entity => new { entity.FeatureId, entity.LibraryId }).IsUnique();
		implementations.Property(entity => entity.Status).HasConversion<string>().HasMaxLength(32);
		implementations.Property(entity => entity.ReferenceUrl).HasMaxLength(500);
		implementations.HasIndex(entity => new { entity.ManualTracking, entity.Status });
		implementations.HasOne(entity => entity.Feature).WithMany(entity => entity.Implementations).HasForeignKey(entity => entity.FeatureId).OnDelete(DeleteBehavior.Cascade);
		implementations.HasOne(entity => entity.Library).WithMany(entity => entity.Implementations).HasForeignKey(entity => entity.LibraryId).OnDelete(DeleteBehavior.Restrict);

		var pullRequests = modelBuilder.Entity<TrackedPullRequest>();
		pullRequests.HasKey(entity => entity.Id);
		pullRequests.Property<uint>("Version").HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
		pullRequests.HasIndex(entity => entity.ImplementationId).IsUnique();
		pullRequests.HasIndex(entity => new { entity.State, entity.LastCheckedAt });
		pullRequests.HasIndex(entity => new { entity.State, entity.NextCheckAt });
		pullRequests.Property(entity => entity.RepositoryOwner).HasMaxLength(100).IsRequired();
		pullRequests.Property(entity => entity.RepositoryName).HasMaxLength(100).IsRequired();
		pullRequests.Property(entity => entity.Url).HasMaxLength(500).IsRequired();
		pullRequests.Property(entity => entity.Title).HasMaxLength(500);
		pullRequests.Property(entity => entity.State).HasConversion<string>().HasMaxLength(24);
		pullRequests.HasOne(entity => entity.Implementation).WithOne(entity => entity.PullRequest).HasForeignKey<TrackedPullRequest>(entity => entity.ImplementationId).OnDelete(DeleteBehavior.Cascade);

		var releases = modelBuilder.Entity<TrackedRelease>();
		releases.HasKey(entity => entity.Id);
		releases.Property<uint>("RowVersion").HasColumnName("xmin").HasColumnType("xid").IsRowVersion();
		releases.HasIndex(entity => new { entity.ImplementationId, entity.ReleasedAt });
		releases.Property(entity => entity.Version).HasMaxLength(100).IsRequired();
		releases.Property(entity => entity.ReleaseUrl).HasMaxLength(500);
		releases.HasOne(entity => entity.Implementation).WithMany(entity => entity.Releases).HasForeignKey(entity => entity.ImplementationId).OnDelete(DeleteBehavior.Cascade);

		var events = modelBuilder.Entity<ImplementationStatusEvent>();
		events.HasKey(entity => entity.Id);
		events.HasIndex(entity => new { entity.ImplementationId, entity.OccurredAt });
		events.Property(entity => entity.PreviousStatus).HasConversion<string>().HasMaxLength(32);
		events.Property(entity => entity.NewStatus).HasConversion<string>().HasMaxLength(32);
		events.Property(entity => entity.Source).HasMaxLength(40).IsRequired();
		events.HasOne(entity => entity.Implementation).WithMany(entity => entity.StatusEvents).HasForeignKey(entity => entity.ImplementationId).OnDelete(DeleteBehavior.Cascade);

		var audit = modelBuilder.Entity<ImplementationAuditEntry>();
		audit.HasKey(entity => entity.Id);
		audit.HasIndex(entity => new { entity.ImplementationId, entity.OccurredAt });
		audit.Property(entity => entity.EventType).HasMaxLength(40).IsRequired();
		audit.Property(entity => entity.Summary).HasMaxLength(300).IsRequired();
		audit.Property(entity => entity.Source).HasMaxLength(40).IsRequired();
		audit.Property(entity => entity.ActorName).HasMaxLength(100);
		audit.HasOne(entity => entity.Implementation).WithMany(entity => entity.AuditEntries).HasForeignKey(entity => entity.ImplementationId).OnDelete(DeleteBehavior.Cascade);
	}
}
