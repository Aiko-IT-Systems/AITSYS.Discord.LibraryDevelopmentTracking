// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Data.Common;

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal enum ShowcaseSurface { Message, Modal }

internal enum ShowcaseKind
{
	ComponentsV2, Collapsibles, OverflowMenus, ThumbnailSizes,
	StringSelect, EntitySelects, FileUpload, ChoiceGroups, FileFiltering, ColorPicker
}

internal sealed record ShowcaseDemo(ShowcaseKind Kind, ShowcaseSurface Surface, string Key, string Feature, string Title, bool Testing = false);

internal static class ShowcaseCatalog
{
	private static readonly ShowcaseDemo[] s_demos =
	[
		new(ShowcaseKind.ComponentsV2, ShowcaseSurface.Message, "components-v2", "Components V2", "Cat Café Noticeboard"),
		new(ShowcaseKind.Collapsibles, ShowcaseSurface.Message, "collapsibles", "Collapsible Component", "Familiar Adoption Centre", Testing: true),
		new(ShowcaseKind.OverflowMenus, ShowcaseSurface.Message, "overflow-menus", "Overflow Menus", "Fall Anime Watchlist", Testing: true),
		new(ShowcaseKind.ThumbnailSizes, ShowcaseSurface.Message, "thumbnail-sizes", "Thumbnail Sizing", "Five Sizes of Meow", Testing: true),
		new(ShowcaseKind.StringSelect, ShowcaseSurface.Modal, "string-select", "Select Menus in Modals", "Studio Reservation"),
		new(ShowcaseKind.EntitySelects, ShowcaseSurface.Modal, "entity-selects", "More Selects and Text Displays", "Screening Cast List"),
		new(ShowcaseKind.FileUpload, ShowcaseSurface.Modal, "file-upload", "File Uploads in Modals", "Sticker Drop"),
		new(ShowcaseKind.ChoiceGroups, ShowcaseSurface.Modal, "choice-groups", "Radio Groups, Checkbox Groups and Checkboxes", "Bento Box Order"),
		new(ShowcaseKind.FileFiltering, ShowcaseSurface.Modal, "file-type-filtering", "File Type Filtering", "Clip Check"),
		new(ShowcaseKind.ColorPicker, ShowcaseSurface.Modal, "color-picker", "Color Picker", "Magical Girl Palette Lab", Testing: true)
	];

	internal static IEnumerable<ShowcaseDemo> Available(ShowcaseSurface surface, bool enabled, ulong? guildId, bool ephemeral, bool testingAllowed = false)
		=> s_demos.Where(demo => demo.Surface == surface && IsAvailable(demo, enabled, guildId, ephemeral, testingAllowed));

	internal static ShowcaseDemo? Find(ShowcaseSurface surface, string key, bool enabled, ulong? guildId, bool ephemeral, bool testingAllowed = false)
		=> Available(surface, enabled, guildId, ephemeral, testingAllowed).FirstOrDefault(demo => string.Equals(demo.Key, key, StringComparison.OrdinalIgnoreCase));

	internal static async Task<ShowcaseDemo?> FindAsync(ShowcaseSurface surface, string key, DiscordConfig config, ulong? guildId, bool ephemeral,
		CancellationToken token = default)
	{
		var demo = Find(surface, key, config.ShowcaseEnabled, guildId, ephemeral, testingAllowed: true);
		return demo is { Testing: true } && !await TestingAllowedAsync(config, guildId, ephemeral, token) ? null : demo;
	}

	internal static async Task<bool> TestingAllowedAsync(DiscordConfig config, ulong? guildId, bool ephemeral, CancellationToken token)
	{
		if (!config.ShowcaseEnabled || !ephemeral || guildId is not ulong id || !BotRegistryRoutes.GetRegistryGuilds(config).Contains(id)
			|| DiscordBot.TrackerScopeFactory is not { } factory)
			return false;

		// If the database is unavailable, do not expose private demos or miss Discord's response deadline.
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
		timeout.CancelAfter(TimeSpan.FromSeconds(1));
		try
		{
			await using var scope = factory.CreateAsyncScope();
			return await ReadTestingGrantAsync(scope.ServiceProvider.GetRequiredService<TrackerDbContext>(), id, timeout.Token);
		}
		catch (Exception ex) when (ex is DbException or TimeoutException || (ex is OperationCanceledException && !token.IsCancellationRequested))
		{
			return false;
		}
	}

	internal static Task<bool> ReadTestingGrantAsync(TrackerDbContext db, ulong guildId, CancellationToken token)
	{
		var key = DiscordSnowflake.Format(guildId);
		return db.Set<GuildRoleSettings>().AsNoTracking().AnyAsync(row => row.GuildId == key && row.AllowTestingShowcases, token);
	}

	private static bool IsAvailable(ShowcaseDemo demo, bool enabled, ulong? guildId, bool ephemeral, bool testingAllowed)
		=> enabled && (!demo.Testing || (guildId is > 0 && ephemeral && testingAllowed));
}
