// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

namespace AITSYS.Discord.LibraryDevelopmentTracking.Contracts;

public sealed record TestBotRegistryRow(string BotId, string[] MaintainerIds, string? Purpose,
	Guid? LibraryId, DateTimeOffset UpdatedAt, DateTimeOffset? RetiredAt, DateTimeOffset? LastSeenAt, uint Revision, string? RegistrationGuildId = null);

public sealed record TestBotRegistryMutation(string? GuildId, string? BotId, string?[]? MaintainerIds,
	string? Purpose, Guid? LibraryId, uint? ExpectedRevision, string? Action);

public sealed class TestBotRegistryException(int statusCode, string message) : Exception(message)
{
	public int StatusCode { get; } = statusCode;
}
