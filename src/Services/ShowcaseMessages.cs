// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal static class ShowcaseMessages
{
	private const string IdPrefix = "tracker-showcase:watch:";
	private static readonly (string Title, string Description, string Link, string OfficialSite, string Artwork)[] s_anime =
	[
		("The Apothecary Diaries · Season 3", "Maomao follows another mystery.", "https://www.crunchyroll.com/news/seasonal-lineup/2026/9/15/fall-anime-2026-crunchyroll",
			"https://kusuriyanohitorigoto.jp/news/2623/",
			"https://kusuriyanohitorigoto.jp/kh/wp-content/uploads/2026/08/%E3%83%AA%E3%82%B5%E3%82%A4%E3%82%BA%E3%80%90%E8%96%AC%E5%B1%8B%E3%80%913%E6%9C%9FKV%E3%83%9D%E3%82%B9%E3%82%BF%E3%83%BC.jpg"),
		("Magic Knight Rayearth (2026)", "Three girls get summoned to Cephiro.", "https://www.crunchyroll.com/watch/GE00385877JAJP/a-dream-that-will-never-come-true",
			"https://rayearth-anime.com/",
			"https://rayearth-anime.com/assets/img/kv_04.webp"),
		("The World’s Strongest Witch", "Lorna makes very good use of an unusual skill: the Internet.", "https://www.crunchyroll.com/series/GT00384009",
			"https://sekamajo-anime.com/",
			"https://sekamajo-anime.com/assets/img/home/img_kv02.webp")
	];
	private static readonly (ThumbnailSize Size, string Label, string FileName, string Caption, string Description)[] s_thumbnailSamples =
	[
		(ThumbnailSize.LargeResponsive, "Large Responsive", "five-sizes-nap.jpg", "The nap inspector has checked every cushion in the house. The one you were about to sit on is the only one that passed, so it’s under feline supervision until further notice.", "A cream cat asleep on a sage patchwork cushion"),
		(ThumbnailSize.Large, "Large", "five-sizes-snack.jpg", "Official snack critic. The fish-shaped biscuits passed.", "A ginger tabby nibbling a fish-shaped treat"),
		(ThumbnailSize.MediumResponsive, "Medium Responsive", "five-sizes-hunt.jpg", "The night-shift familiar has been stalking that mouse for ten minutes. Nobody tell him it’s stuffed.", "A charcoal kitten stalking a cloth mouse"),
		(ThumbnailSize.Medium, "Medium", "five-sizes-box.jpg", "These eyes have never seen a crime. Allegedly.", "A stern calico peering over the rim of a cardboard box"),
		(ThumbnailSize.Small, "Small", "five-sizes-mew.jpg", "mew.", "A tiny apricot kitten with its mouth open in a mew")
	];

	internal static IReadOnlyList<string> ThumbnailArtworkNames { get; } = [.. s_thumbnailSamples.Select(sample => sample.FileName)];

	internal const string CafeMenuName = "cat-cafe-menu.txt";
	internal const string CafeMenu = "Cat Café Menu\n\nPaw-print latte: vanilla espresso with a cocoa paw in the foam. Oat milk available.\nStrawberry shortcake: whipped cream and fresh berries between layers of sponge.\nCat-shaped pancakes: served with maple syrup and a pat of butter.\n";

	internal static IReadOnlyList<string> CafeArtworkNames { get; } = ["cat-cafe-yuzu.png", "cat-cafe-latte.png", "cat-cafe-cake.png"];
	internal static IReadOnlyList<string> AdoptionPortraitNames { get; } = ["mochi.png", "sesame.png", "ume.png"];

	internal static int WatchlistCount => s_anime.Length;

	internal static IReadOnlyList<string> AttachmentNames(ShowcaseKind kind) => kind switch
	{
		ShowcaseKind.ComponentsV2 => [CafeMenuName, .. CafeArtworkNames],
		ShowcaseKind.Collapsibles => AdoptionPortraitNames,
		ShowcaseKind.ThumbnailSizes => ThumbnailArtworkNames,
		_ => []
	};

	internal static Stream OpenArtwork(string fileName)
		=> typeof(ShowcaseMessages).Assembly.GetManifestResourceStream($"Showcase.{fileName}")
			?? throw new InvalidOperationException($"Missing showcase artwork: {fileName}");

	private static string ArtworkUrl(string fileName) => $"attachment://{fileName}";

	internal static DiscordContainerComponent Create(ShowcaseKind kind, ulong owner)
		=> kind switch
		{
			ShowcaseKind.ComponentsV2 => Card("Cat Café Noticeboard", "Come in and grab a window seat. The first shortcakes are out, and Yuzu has already claimed the warmest spot on the counter.",
				new DiscordSectionComponent([new("**Meet Yuzu**\nOur chief nap inspector wears a sage bandana and keeps one eye open for the milk steamer."),
					new("**Today’s specials**\n**Paw-print latte:** Vanilla espresso with a cocoa paw dusted over the foam.\n**Strawberry shortcake:** Soft sponge, whipped cream, and fresh berries. The corner slice is the best one.")])
					.WithThumbnailComponent(ArtworkUrl(CafeArtworkNames[0]), "Sleepy orange tabby Yuzu in a sage bandana"),
				new DiscordSeparatorComponent(),
				new DiscordMediaGalleryComponent([new(ArtworkUrl(CafeArtworkNames[1]), "Paw-print latte in a dusty pink cup"),
					new(ArtworkUrl(CafeArtworkNames[2]), "A slice of strawberry shortcake with whipped cream")]),
				new DiscordFileDisplayComponent(ArtworkUrl(CafeMenuName), spoiler: null)),
			ShowcaseKind.Collapsibles => Card("Familiar Adoption Centre", "One profile is open. Pick any of the others to expand it.",
				new DiscordCollapsibleComponent([
					new("Mochi", [new DiscordSectionComponent([new("**4 years old · Gentle lap cat**\n**Ideal home:** A quiet place with a sunny windowsill.\n**Quirk:** Kneads her blanket three times before settling in.")])
						.WithThumbnailComponent(ArtworkUrl("mochi.png"), "Illustrated portrait of Mochi")], "Sofa familiar", expanded: true),
					new("Sesame", [new DiscordSectionComponent([new("**2 years old · Playful night owl**\n**Ideal home:** Someone who can do a wand-toy session before bed.\n**Quirk:** Stashes toy mice under the doormat.")])
						.WithThumbnailComponent(ArtworkUrl("sesame.png"), "Illustrated portrait of Sesame")], "Night familiar"),
					new("Ume", [new DiscordSectionComponent([new("**6 years old · Shy at first, curious once settled**\n**Ideal home:** A calm household with a good window perch.\n**Quirk:** Chirps at birds, then checks whether you saw them too.")])
						.WithThumbnailComponent(ArtworkUrl("ume.png"), "Illustrated portrait of Ume")], "Window familiar")
				])),
			ShowcaseKind.OverflowMenus => Watchlist(owner, 0, 0),
			ShowcaseKind.ThumbnailSizes => Card("Five Sizes of Meow", "Five cats, five thumbnail sizes. Resize Discord to see how the responsive ones change.",
				[.. s_thumbnailSamples.Select(sample => new DiscordSectionComponent([new($"**{sample.Label}**\n{sample.Caption}")])
					.WithThumbnailComponent(ArtworkUrl(sample.FileName), sample.Description, size: sample.Size))]),
			_ => throw new ArgumentOutOfRangeException(nameof(kind))
		};

	internal static async Task HandleInteractionAsync(DiscordClient client, DiscordInteraction interaction, DiscordConfig config, CancellationToken token)
	{
		if (interaction.Data?.CustomId is not string customId || !customId.StartsWith(IdPrefix, StringComparison.Ordinal))
			return;

		var fields = customId[IdPrefix.Length..].Split(':');
		if (fields.Length != 4 || !ulong.TryParse(fields[0], out var owner) || owner != interaction.User.Id
			|| !int.TryParse(fields[1], out var index) || index < 0 || index >= s_anime.Length
			|| !int.TryParse(fields[2], out var saved) || saved < 0 || saved >= (1 << s_anime.Length)
			|| fields[3] is not ("save" or "roll" or "remove")
			|| await ShowcaseCatalog.FindAsync(ShowcaseSurface.Message, ShowcaseSources.WatchlistKey, config, interaction.GuildId, ephemeral: true, token) is null)
		{
			await interaction.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource,
				new DiscordInteractionResponseBuilder().AsEphemeral().WithContent("This showcase is unavailable to you."), cancellationToken: token);
			return;
		}

		switch (fields[3])
		{
			case "save": saved |= 1 << index; break;
			case "remove": saved &= ~(1 << index); break;
			case "roll": index = (index + 1) % s_anime.Length; break;
		}
		await interaction.CreateResponseAsync(InteractionResponseType.DeferredMessageUpdate, cancellationToken: token);
		await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().WithAllowedMentions(Mentions.None)
			.AddComponents(Watchlist(owner, index, saved), ShowcaseSources.WatchlistButton(client, index, saved)), cancellationToken: token);
	}

	internal static DiscordContainerComponent Watchlist(ulong owner, int index, int saved)
	{
		var (title, description, link, officialSite, artwork) = s_anime[index];
		var isSaved = (saved & (1 << index)) != 0;
		string Action(string action) => $"{IdPrefix}{owner}:{index}:{saved}:{action}";
		var menu = new DiscordOverflowMenuComponent([
			new([new(MenuActionItemStyle.Default, "Save to watchlist", Action("save"), disabled: isSaved)], "Watchlist"),
			new([new(MenuActionItemStyle.Link, "View on Crunchyroll", url: link),
				new(MenuActionItemStyle.Link, "Official artwork source", url: officialSite),
				new(MenuActionItemStyle.Danger, "Remove from list", Action("remove"), disabled: !isSaved)], "More")
		]);
		var savedTitles = s_anime.Where((_, i) => (saved & (1 << i)) != 0).Select(item => $"• {item.Title}");
		return Card("Fall Anime Watchlist", "Three picks from Fall 2026. Saves stay on this demo card.",
			new DiscordSectionComponent([new($"**{title}**\n{description}\n-# Pick {index + 1} of {s_anime.Length}")]).WithOverflowMenuComponent(menu),
			new DiscordMediaGalleryComponent([new(artwork, $"Official key visual for {title}")]),
			new DiscordActionRowComponent([new DiscordButtonComponent(ButtonStyle.Primary, Action("roll"), "Next pick")]),
			new DiscordSeparatorComponent(), new DiscordTextDisplayComponent(saved is 0 ? "**Saved picks**\nNothing saved yet." : $"**Saved picks**\n{string.Join("\n", savedTitles)}"));
	}

	internal static DiscordContainerComponent Card(string title, string body, params DiscordComponent[] rest)
		=> new([new DiscordTextDisplayComponent($"## {title}\n{body}"), .. rest], accentColor: new DiscordColor("#A591F0"));
}
