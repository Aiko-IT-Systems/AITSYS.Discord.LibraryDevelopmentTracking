// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

namespace AITSYS.Discord.LibraryDevelopmentTracking.Entities;

public sealed class TestBotRegistryEntry
{
	public required string GuildId { get; set; }
	public required string BotId { get; set; }
	public required string[] MaintainerIds { get; set; }
	public string? Purpose { get; set; }
	public Guid? LibraryId { get; set; }
	public DateTimeOffset UpdatedAt { get; set; }
	public DateTimeOffset? RetiredAt { get; set; }
	public uint Revision { get; set; }
	public TestBotRegistryObservation? Observation { get; set; }
}

public sealed class TestBotRegistryObservation
{
	public required string GuildId { get; set; }
	public required string BotId { get; set; }
	public DateTimeOffset LastSeenAt { get; set; }
}

public sealed class TestBotRegistryAuditEntry
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public required string GuildId { get; set; }
	public required string BotId { get; set; }
	public required string ActorId { get; set; }
	public required string Action { get; set; }
	public DateTimeOffset OccurredAt { get; set; }
}
