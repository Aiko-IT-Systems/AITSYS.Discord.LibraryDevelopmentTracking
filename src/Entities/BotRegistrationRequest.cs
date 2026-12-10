// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Microsoft.EntityFrameworkCore;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Entities;

public sealed class BotRegistrationRequest
{
	internal const string RegistrationKind = "registration";
	internal const string RemovalKind = "removal";
	public Guid Id { get; set; } = Guid.NewGuid();
	public required string GuildId { get; set; }
	public required string BotId { get; set; }
	public required string RequesterId { get; set; }
	public string? Purpose { get; set; }
	public string Kind { get; set; } = RegistrationKind;
	public DateTimeOffset CreatedAt { get; set; }
	public string? Decision { get; set; }
	public string? ReviewReason { get; set; }
	public DateTimeOffset? ReviewedAt { get; set; }
	public DateTimeOffset? UpdateReadAt { get; set; }
	public string? ReviewerId { get; set; }

	internal static void Configure(ModelBuilder modelBuilder)
	{
		var requests = modelBuilder.Entity<BotRegistrationRequest>();
		requests.ToTable("TestBotRegistrationRequests");
		requests.HasKey(row => row.Id);
		requests.Property(row => row.GuildId).HasMaxLength(20);
		requests.Property(row => row.BotId).HasMaxLength(20);
		requests.Property(row => row.RequesterId).HasMaxLength(20);
		requests.Property(row => row.Purpose).HasMaxLength(500);
		requests.Property(row => row.Kind).HasMaxLength(12).HasDefaultValue(RegistrationKind);
		requests.Property(row => row.Decision).HasMaxLength(12);
		requests.Property(row => row.ReviewReason).HasMaxLength(500);
		requests.Property(row => row.ReviewerId).HasMaxLength(20);
		requests.HasIndex(row => new { row.GuildId, row.BotId, row.RequesterId }).IsUnique().HasFilter("\"Decision\" IS NULL");
		requests.HasIndex(row => new { row.Decision, row.CreatedAt });
		requests.HasIndex(row => new { row.RequesterId, row.CreatedAt });
	}
}
