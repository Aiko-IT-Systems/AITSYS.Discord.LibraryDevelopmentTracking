// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal enum ShowcaseSurface { Message, Modal }

internal enum ShowcaseKind
{
	ComponentsV2, Collapsibles, OverflowMenus, ThumbnailSizes,
	StringSelect, EntitySelects, FileUpload, ChoiceGroups, FileFiltering, ColorPicker
}

internal sealed record ShowcaseDemo(ShowcaseKind Kind, ShowcaseSurface Surface, string Key, string Feature, string Title, bool GuildOnly = false);

internal static class ShowcaseCatalog
{
	private static readonly ShowcaseDemo[] s_demos =
	[
		new(ShowcaseKind.ComponentsV2, ShowcaseSurface.Message, "components-v2", "Components V2", "Cat Café Noticeboard"),
		new(ShowcaseKind.Collapsibles, ShowcaseSurface.Message, "collapsibles", "Collapsible Component", "Familiar Adoption Centre", GuildOnly: true),
		new(ShowcaseKind.OverflowMenus, ShowcaseSurface.Message, "overflow-menus", "Overflow Menus", "Fall Anime Watchlist", GuildOnly: true),
		new(ShowcaseKind.ThumbnailSizes, ShowcaseSurface.Message, "thumbnail-sizes", "Thumbnail Sizing", "Five Sizes of Meow", GuildOnly: true),
		new(ShowcaseKind.StringSelect, ShowcaseSurface.Modal, "string-select", "Select Menus in Modals", "Studio Reservation"),
		new(ShowcaseKind.EntitySelects, ShowcaseSurface.Modal, "entity-selects", "More Selects and Text Displays", "Screening Cast List"),
		new(ShowcaseKind.FileUpload, ShowcaseSurface.Modal, "file-upload", "File Uploads in Modals", "Sticker Drop"),
		new(ShowcaseKind.ChoiceGroups, ShowcaseSurface.Modal, "choice-groups", "Radio Groups, Checkbox Groups and Checkboxes", "Bento Box Order"),
		new(ShowcaseKind.FileFiltering, ShowcaseSurface.Modal, "file-type-filtering", "File Type Filtering", "Clip Check"),
		new(ShowcaseKind.ColorPicker, ShowcaseSurface.Modal, "color-picker", "Color Picker", "Magical Girl Palette Lab", GuildOnly: true)
	];

	internal static IEnumerable<ShowcaseDemo> Available(ShowcaseSurface surface, bool enabled, ulong? guildId)
		=> s_demos.Where(demo => enabled && demo.Surface == surface && (!demo.GuildOnly || guildId is > 0));

	internal static ShowcaseDemo? Find(ShowcaseSurface surface, string key, bool enabled, ulong? guildId)
		=> Available(surface, enabled, guildId).FirstOrDefault(demo => string.Equals(demo.Key, key, StringComparison.OrdinalIgnoreCase));
}
