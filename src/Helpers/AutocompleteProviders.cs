// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp.ApplicationCommands.Attributes;
using DisCatSharp.ApplicationCommands.Context;
using DisCatSharp.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

public class FeatureTrackingListProvider : IAutocompleteProvider
{
	public async Task<IEnumerable<DiscordApplicationCommandAutocompleteChoice>> Provider(AutocompleteContext ctx)
	{
		var scopeFactory = DiscordBot.TrackerScopeFactory;
		if (scopeFactory is null)
			return [];

		await using var scope = scopeFactory.CreateAsyncScope();
		var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
		var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
		var includeUnpublished = ctx.User.IsStaff || ctx.User.Id is 856780995629154305
			|| await GuildRoleSettings.CanViewUnpublishedTrackersAsync(db, DiscordBot.Configuration.DiscordConfig, ctx.Client, ctx.User.Id, null);
		var features = await tracker.GetFeaturesAsync(includeUnpublished);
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
	public async Task<IEnumerable<DiscordApplicationCommandAutocompleteChoice>> Provider(AutocompleteContext ctx)
	{
		if (DiscordBot.TrackerScopeFactory is not { } factory)
			return [];

		await using var scope = factory.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
		var config = DiscordBot.Configuration.DiscordConfig;
		var guildId = ctx.Guild?.Id is ulong id && BotRegistryRoutes.GetRegistryGuilds(config).Contains(id) ? id : config.DiscordGuild;
		var mapping = (await GuildRoleSettings.FindAsync(db, guildId))?.LibraryRoles() ?? [];
		var libraries = (await db.Libraries.AsNoTracking().ToArrayAsync()).ToDictionary(library => library.Id);
		var search = ctx.FocusedOption.Value?.ToString();
		return [.. mapping.Select(pair =>
			{
				var parsed = Guid.TryParse(pair.Value, out var libraryId);
				var label = parsed ? libraries.GetValueOrDefault(libraryId)?.Name : pair.Value;
				return (Role: pair.Key, Label: label);
			})
			.Where(pair => pair.Label is not null && (string.IsNullOrWhiteSpace(search) || pair.Label.Contains(search, StringComparison.OrdinalIgnoreCase)))
			.Take(25).Select(pair => new DiscordApplicationCommandAutocompleteChoice(pair.Label!, DiscordSnowflake.Format(pair.Role)))];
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

// Showcase autocomplete uses the same visibility rule as execution.
public class MessageShowcaseProvider : IAutocompleteProvider
{
	public Task<IEnumerable<DiscordApplicationCommandAutocompleteChoice>> Provider(AutocompleteContext ctx)
		=> ShowcaseAutocomplete.Choices(ctx, ShowcaseSurface.Message);
}

public class ModalShowcaseProvider : IAutocompleteProvider
{
	public Task<IEnumerable<DiscordApplicationCommandAutocompleteChoice>> Provider(AutocompleteContext ctx)
		=> ShowcaseAutocomplete.Choices(ctx, ShowcaseSurface.Modal);
}

internal static class ShowcaseAutocomplete
{
	internal static async Task<IEnumerable<DiscordApplicationCommandAutocompleteChoice>> Choices(AutocompleteContext ctx, ShowcaseSurface surface)
	{
		var ephemeral = ctx.Options.FirstOrDefault(option => option.Name == "ephemeral")?.Value is not false;
		var search = ctx.FocusedOption.Value?.ToString()?.Trim() ?? string.Empty;
		var config = DiscordBot.Configuration.DiscordConfig;
		var guildId = ctx.Interaction.GuildId;
		var testingAllowed = await ShowcaseCatalog.TestingAllowedAsync(config, guildId, ephemeral, DiscordBot.Shutdown.Token);
		return ShowcaseCatalog.Available(surface, config.ShowcaseEnabled, guildId, ephemeral, testingAllowed)
			.Where(demo => demo.Feature.Contains(search, StringComparison.OrdinalIgnoreCase)
				|| demo.Title.Contains(search, StringComparison.OrdinalIgnoreCase) || demo.Key.Contains(search, StringComparison.OrdinalIgnoreCase))
			.Select(demo => new DiscordApplicationCommandAutocompleteChoice($"{demo.Feature} · {demo.Title}", demo.Key));
	}
}
