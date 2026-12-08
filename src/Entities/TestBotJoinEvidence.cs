// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

namespace AITSYS.Discord.LibraryDevelopmentTracking.Entities;

public sealed class TestBotJoinEvidence
{
	public required string GuildId { get; set; }
	public required string BotId { get; set; }
	public required string InstallerId { get; set; }
	public DateTimeOffset JoinedAt { get; set; }
}
