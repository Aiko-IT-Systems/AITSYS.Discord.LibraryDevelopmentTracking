// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Net.Http.Headers;
using System.Net.Http.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using DisCatSharp;
using DisCatSharp.Enums;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Routes;

internal static partial class TestingAppChannelRoutes
{
	internal static (ulong Id, int Position)[]? PlanCategoryOrder(IEnumerable<(ulong Id, int Position)> categories,
		ulong defaultId, ulong anchorId, ulong createdId, IReadOnlySet<ulong> managedIds)
	{
		var ordered = categories.OrderBy(category => category.Position).ThenBy(category => category.Id).ToArray();
		var defaultIndex = Array.FindIndex(ordered, category => category.Id == defaultId);
		if (defaultIndex < 0 || !ordered.Any(category => category.Id == anchorId) || !ordered.Any(category => category.Id == createdId)
			|| defaultId == anchorId || defaultId == createdId || anchorId == createdId)
			return null;

		var defaults = ordered[defaultIndex];
		var custom = ordered.Where(category => category.Id != defaultId && category.Id != anchorId
			&& category.Id != createdId && managedIds.Contains(category.Id));
		var prior = ordered.Take(defaultIndex).Where(category => category.Id != anchorId && category.Id != createdId && !managedIds.Contains(category.Id));
		var later = ordered.Skip(defaultIndex + 1).Where(category => category.Id != anchorId && category.Id != createdId && !managedIds.Contains(category.Id));
		var afterDefault = custom.Select(category => category.Id).Append(createdId)
			.Concat(later.Select(category => category.Id)).Append(anchorId);
		return [.. prior, defaults, .. afterDefault.Select((id, index) => (id, defaults.Position + index + 1))];
	}

	private static async Task PlaceNewCategoryAsync(DiscordClient discord, Access access, ulong defaultId, ulong anchorId,
		ulong createdId, IReadOnlyDictionary<ulong, ManagedTestingChannel> managed, DiscordConfig config, string reason, CancellationToken token)
	{
		async Task<(ulong Id, int Position)[]> ReadCategoriesAsync()
			=> [.. (await access.Guild.GetChannelsAsync(token)).Where(channel => channel.Type == ChannelType.Category
				&& channel.GuildId == access.Guild.Id).Select(channel => (channel.Id, channel.Position))];

		var categories = await ReadCategoriesAsync();
		var plan = PlanCategoryOrder(categories, defaultId, anchorId, createdId,
			managed.Where(pair => pair.Value.ApplicationId is null).Select(pair => pair.Key).ToHashSet())
			?? throw new HttpRequestException("Discord did not return all configured placement categories.");
		var current = categories.ToDictionary(category => category.Id, category => category.Position);
		var changed = plan.Where(category => current[category.Id] != category.Position).ToArray();
		if (changed.Length is 0)
			return;

		// DCS's category move helper builds its payload from Gateway cache. For a newly
		// created category, submit one position-only patch from the fresh REST inventory.
		using var request = new HttpRequestMessage(HttpMethod.Patch,
			$"https://canary.discord.com/api/v10/guilds/{DiscordSnowflake.Format(access.Guild.Id)}/channels");
		request.Headers.Authorization = new AuthenticationHeaderValue("Bot", config.DiscordToken);
		request.Headers.Add("X-Audit-Log-Reason", Uri.EscapeDataString(reason));
		request.Content = JsonContent.Create(changed.Select(category => new
		{
			id = DiscordSnowflake.Format(category.Id),
			position = category.Position
		}).ToArray());
		using var response = await discord.RestClient.SendAsync(request, token);
		response.EnsureSuccessStatusCode();

		var verification = await ReadCategoriesAsync();
		if (!verification.OrderBy(category => category.Position).ThenBy(category => category.Id).Select(category => category.Id)
			.SequenceEqual(plan.Select(category => category.Id)))
			throw new HttpRequestException("Discord did not retain the requested category order.");
	}
}
