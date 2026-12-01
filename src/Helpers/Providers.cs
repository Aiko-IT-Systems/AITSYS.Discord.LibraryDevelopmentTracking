// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using DisCatSharp.ApplicationCommands.Attributes;
using DisCatSharp.ApplicationCommands.Context;
using DisCatSharp.Entities;

using Microsoft.Extensions.DependencyInjection;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

public class NotionTrackingListProvider : IAutocompleteProvider
{
	public Task<IEnumerable<DiscordApplicationCommandAutocompleteChoice>> Provider(AutocompleteContext ctx)
	{
		IEnumerable<DiscordApplicationCommandAutocompleteChoice> options;

		if (ctx.FocusedOption.Value is null || string.IsNullOrWhiteSpace(ctx.FocusedOption.Value.ToString()))
		{
			options = DiscordBot.Configuration.NotionConfig.ImplementationTrackingConfig.Select(x => new DiscordApplicationCommandAutocompleteChoice(x.Name, x.PageId)).Take(25);
			return Task.FromResult(options.AsEnumerable());
		}

		var search = ctx.FocusedOption.Value.ToString()!.ToLowerInvariant();
		options = DiscordBot.Configuration.NotionConfig.ImplementationTrackingConfig
			.Where(x => x.Name.Contains(search, StringComparison.InvariantCultureIgnoreCase))
			.Select(x => new DiscordApplicationCommandAutocompleteChoice(x.Name, x.PageId))
			.Take(25);
		return Task.FromResult(options);
	}
}

public class FeatureTrackingListProvider : IAutocompleteProvider
{
	public async Task<IEnumerable<DiscordApplicationCommandAutocompleteChoice>> Provider(AutocompleteContext ctx)
	{
		var scopeFactory = DiscordBot.TrackerScopeFactory;
		if (scopeFactory is null)
			return [];

		await using var scope = scopeFactory.CreateAsyncScope();
		var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
		var features = await tracker.GetFeaturesAsync();
		var search = ctx.FocusedOption.Value?.ToString()?.Trim();
		return features
			.Where(feature => string.IsNullOrWhiteSpace(search) || feature.Title.Contains(search, StringComparison.OrdinalIgnoreCase))
			.Take(25)
			.Select(feature => new DiscordApplicationCommandAutocompleteChoice(feature.Title, feature.Id.ToString()));
	}
}

public class TrackedLibraryListProvider : IAutocompleteProvider
{
	public async Task<IEnumerable<DiscordApplicationCommandAutocompleteChoice>> Provider(AutocompleteContext ctx)
	{
		var scopeFactory = DiscordBot.TrackerScopeFactory;
		if (scopeFactory is null)
			return [];

		await using var scope = scopeFactory.CreateAsyncScope();
		var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
		var libraries = await tracker.GetActiveLibrariesForManagementAsync();
		var search = ctx.FocusedOption.Value?.ToString()?.Trim();
		return libraries
			.Where(library => string.IsNullOrWhiteSpace(search) || library.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
			.Take(25)
			.Select(library => new DiscordApplicationCommandAutocompleteChoice(library.Name, library.Key));
	}
}

public class DiscordLibraryListProvider : IAutocompleteProvider
{
	public Task<IEnumerable<DiscordApplicationCommandAutocompleteChoice>> Provider(AutocompleteContext ctx)
	{
		IEnumerable<DiscordApplicationCommandAutocompleteChoice> options;

		if (ctx.FocusedOption.Value is null || string.IsNullOrWhiteSpace(ctx.FocusedOption.Value.ToString()))
		{
			options = DiscordBot.Configuration.DiscordConfig.LibraryRoleMapping.Select(x => new DiscordApplicationCommandAutocompleteChoice(x.Value, x.Key.ToString())).Take(25);
			return Task.FromResult(options.AsEnumerable());
		}
		else
		{
			var search = ctx.FocusedOption.Value.ToString()!.ToLowerInvariant();
			options = DiscordBot.Configuration.DiscordConfig.LibraryRoleMapping
				.Where(x => x.Value.Contains(search, StringComparison.InvariantCultureIgnoreCase))
				.Select(x => new DiscordApplicationCommandAutocompleteChoice(x.Value, x.Key.ToString()))
				.Take(25);
		}
		return Task.FromResult(options);
	}
}

public class DiscordGuildListProvider : IAutocompleteProvider
{
	public Task<IEnumerable<DiscordApplicationCommandAutocompleteChoice>> Provider(AutocompleteContext ctx)
	{
		var config = DiscordBot.Configuration.DiscordConfig;
		var guildIds = config.DiscordGuilds
			.Append(config.DiscordGuild)
			.Distinct();
		var search = ctx.FocusedOption.Value?.ToString()?.Trim();

		var options = guildIds
			.Where(ctx.Client.Guilds.ContainsKey)
			.Select(guildId => ctx.Client.Guilds[guildId])
			.Where(guild => string.IsNullOrWhiteSpace(search)
				|| guild.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
				|| guild.Id.ToString().Contains(search, StringComparison.Ordinal))
			.Select(guild => new DiscordApplicationCommandAutocompleteChoice(guild.Name, guild.Id.ToString()))
			.Take(25);
		return Task.FromResult(options.AsEnumerable());
	}
}
