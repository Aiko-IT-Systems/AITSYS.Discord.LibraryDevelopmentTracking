// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Commands;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp.ApplicationCommands.Attributes;
using DisCatSharp.Entities;
using DisCatSharp.Enums;

using Newtonsoft.Json.Linq;

using SkiaSharp;

internal static class ShowcaseSmoke
{
	internal static void Verify()
	{
		var module = typeof(ShowcaseCommands);
		var group = (SlashCommandGroupAttribute)Attribute.GetCustomAttribute(module, typeof(SlashCommandGroupAttribute))!;
		Expect(group.IntegrationTypes!.SequenceEqual([ApplicationCommandIntegrationTypes.GuildInstall, ApplicationCommandIntegrationTypes.UserInstall])
			&& group.AllowedContexts!.SequenceEqual([InteractionContextType.Guild, InteractionContextType.BotDm, InteractionContextType.PrivateChannel]),
			"showcase registration supports both installs and all contexts");

		var allOption = module.GetMethod(nameof(ShowcaseCommands.AllAsync))!.GetParameters()[1];
		Expect(allOption.Name == "ephemeral" && allOption.ParameterType == typeof(bool)
			&& allOption.DefaultValue is true && Attribute.IsDefined(allOption, typeof(OptionAttribute)),
			"showcase all registers an optional ephemeral boolean defaulting to true");

		var config = new DiscordConfig { ShowcaseEnabled = true };
		ShowcaseDemo[] Available(ShowcaseSurface surface, ulong? guild)
			=> [.. ShowcaseCatalog.Available(surface, config.ShowcaseEnabled, guild)];
		Expect(Available(ShowcaseSurface.Message, 101).Length == 4 && Available(ShowcaseSurface.Modal, 101).Length == 6,
			"a server without a testing grant can discover all ten standalone demos");
		Expect(ShowcaseCatalog.Find(ShowcaseSurface.Message, "overflow-menus", config.ShowcaseEnabled, 101) is { GuildOnly: true }
			&& ShowcaseCatalog.Find(ShowcaseSurface.Modal, "color-picker", config.ShowcaseEnabled, 101) is { GuildOnly: true },
			"typed keys and component callbacks can use the released showcases in regular servers");
		Expect(Available(ShowcaseSurface.Modal, null).Length == 5 && Available(ShowcaseSurface.Message, null).Length == 1
			&& ShowcaseCatalog.Find(ShowcaseSurface.Modal, "color-picker", config.ShowcaseEnabled, null) is null
			&& ShowcaseCatalog.Find(ShowcaseSurface.Message, "overflow-menus", config.ShowcaseEnabled, 0) is null,
			"the new showcases stay out of DMs until that rollout is ready");
		Expect(!ShowcaseCatalog.Available(ShowcaseSurface.Message, new DiscordConfig().ShowcaseEnabled, 101).Any()
			&& ShowcaseCatalog.Find(ShowcaseSurface.Message, "overflow-menus", false, 101) is null, "showcases default to off");

		foreach (var demo in Available(ShowcaseSurface.Message, 100).Concat(Available(ShowcaseSurface.Modal, 100)))
		{
			var payload = ShowcaseSources.Payload(demo);
			var annotated = ShowcaseSources.Annotated(payload, demo.Surface);
			Expect(JToken.DeepEquals(payload, JObject.Parse(annotated)) && annotated.Contains(" // ComponentType.", StringComparison.Ordinal),
				$"{demo.Key} JSONC adds enum names without changing the source");
			var pages = ShowcaseSources.InlinePages(annotated);
			var blocks = pages.Select(container => (string)JObject.FromObject(container)["components"]![0]!["content"]!).ToArray();
			const string openingFence = "```jsonc\n";
			const string closingFence = "\n```";
			Expect(blocks.Length > 0 && blocks.All(block => block.Length <= 4000
				&& block.StartsWith(openingFence, StringComparison.Ordinal) && block.EndsWith(closingFence, StringComparison.Ordinal))
				&& string.Concat(blocks.Select(block => block[openingFence.Length..^closingFence.Length])) == annotated.TrimEnd('\n'),
				$"{demo.Key} renders complete inline JSONC in containers within Discord's per-message limit");
			var media = payload.Descendants().OfType<JProperty>()
				.Where(property => property.Name is "media" or "file").Select(property => property.Value).OfType<JObject>().ToArray();
			Expect(media.All(item => item["url"] is not null && item["loading_state"] is null && item["flags"] is null),
				$"{demo.Key} keeps media URLs but omits receive-only media fields");
			var row = JObject.FromObject(ShowcaseSources.Button(demo.Surface, demo.Key, 123));
			var button = row["components"]![0]!;
			var customId = (string)button["custom_id"]!;
			Expect((int)row["type"]! == (int)ComponentType.ActionRow && (string?)button["label"] == "View Source" && (ulong?)button["emoji"]!["id"] == 123,
				$"{demo.Key} source button uses its own row and the app emoji");
			Expect(ShowcaseSources.TryParse(customId, out var surface, out var key, out _, out _) && surface == demo.Surface && key == demo.Key
				&& !payload.ToString().Contains("tracker-showcase:source:", StringComparison.Ordinal),
				$"{demo.Key} source address is routable but not included in the exported payload");
			if (demo.Surface is ShowcaseSurface.Modal)
				Expect((int)payload["type"]! == (int)InteractionResponseType.Modal && (string?)payload["data"]!["custom_id"] == $"showcase:{demo.Key}"
					&& (string?)payload["data"]!["title"] == demo.Title, "modal source has a reusable callback, not a submission");
			else
				Expect((long)payload["flags"]! == (long)MessageFlags.IsComponentsV2
					&& (payload["attachments"]?.Select(x => (string)x["filename"]!) ?? [])
						.SequenceEqual(ShowcaseMessages.AttachmentNames(demo.Kind)), "message source keeps the PATCH flags and upload order");
		}

		var longSource = string.Join("\n", Enumerable.Repeat("  // Sample source line", 200));
		Expect(ShowcaseSources.InlinePages(longSource).Count > 1, "source exceeding the limit spills into another message instead of truncating");

		var cafeSource = ShowcaseSources.Payload(Available(ShowcaseSurface.Message, 100).Single(x => x.Kind is ShowcaseKind.ComponentsV2));
		var sourceFile = cafeSource["components"]![0]!["components"]!.Single(x => (int)x["type"]! == (int)ComponentType.File);
		Expect(sourceFile["size"] is null && sourceFile["file"]!["flags"] is null && sourceFile["file"]!["loading_state"] is null
			&& cafeSource["attachments"]!.Select(x => (int)x["id"]!).SequenceEqual([0, 1, 2, 3])
			&& cafeSource["attachments"]!.All(x => x["flags"] is null && x["loading_state"] is null),
			"source removes only the unused file data and preserves upload IDs");
		var thumbsSource = ShowcaseSources.Payload(Available(ShowcaseSurface.Message, 100).Single(x => x.Kind is ShowcaseKind.ThumbnailSizes));
		Expect(thumbsSource["components"]![0]!["components"]!.Skip(1).Select(c => (int)c["accessory"]!["size"]!).SequenceEqual([0, 1, 2, 3, 4]),
			"thumbnail size zero is meaningful and remains in the source");
		var watchSource = Available(ShowcaseSurface.Message, 100).Single(x => x.Kind is ShowcaseKind.OverflowMenus);
		var watchButton = JObject.FromObject(ShowcaseSources.Button(watchSource.Surface, watchSource.Key, page: 1, saved: 2));
		var watchId = (string)watchButton["components"]![0]!["custom_id"]!;
		Expect(ShowcaseSources.TryParse(watchId, out _, out _, out var page, out var saved) && page is 1 && saved is 2
			&& !ShowcaseSources.TryParse(watchId[..^3] + "3:8", out _, out _, out _, out _)
			&& ShowcaseSources.Payload(watchSource, page, saved).ToString() is var watchJson
			&& watchJson.Contains("Magic Knight Rayearth", StringComparison.Ordinal) && watchJson.Contains("Next pick", StringComparison.Ordinal)
			&& watchJson.Contains("2 of 3", StringComparison.Ordinal), "watchlist source follows the page and saved mask without dropping real controls");

		JArray Form(string key) => JArray.FromObject(ShowcaseModals.Create(ShowcaseCatalog.Find(ShowcaseSurface.Modal, key, config.ShowcaseEnabled, 100)!).Components!);
		JArray Layout(ShowcaseKind kind) => (JArray)JObject.FromObject(ShowcaseMessages.Create(kind, 200))["components"]!;
		var cafe = Layout(ShowcaseKind.ComponentsV2);
		Expect(cafe.Select(component => (int)component["type"]!).SequenceEqual([10, 9, 14, 12, 13])
			&& cafe[1]["accessory"]!["size"]?.Type is null or JTokenType.Null,
			"the Components V2 release has the baseline layout only");
		var cafeArtwork = new[] { (string)cafe[1]["accessory"]!["media"]!["url"]! }
			.Concat(cafe[3]["items"]!.Select(item => (string)item["media"]!["url"]!));
		Expect(cafeArtwork.SequenceEqual(ShowcaseMessages.CafeArtworkNames.Select(name => $"attachment://{name}"))
			&& (string?)cafe[4]["file"]!["url"] == $"attachment://{ShowcaseMessages.CafeMenuName}",
			"the cafe uses three attached illustrations and keeps its downloadable menu");
		foreach (var name in ShowcaseMessages.CafeArtworkNames)
		{
			using var artwork = ShowcaseMessages.OpenArtwork(name);
			Expect(artwork.ReadByte() == 0x89, "each cafe illustration is embedded as a PNG");
		}
		var thumbnailSamples = Layout(ShowcaseKind.ThumbnailSizes).Skip(1).ToArray();
		Expect(thumbnailSamples.Select(sample => (int)sample["accessory"]!["size"]!).SequenceEqual([0, 1, 2, 3, 4])
			&& thumbnailSamples.Select(sample => (string)sample["accessory"]!["media"]!["url"]!)
				.SequenceEqual(ShowcaseMessages.ThumbnailArtworkNames.Select(name => $"attachment://{name}"))
			&& thumbnailSamples.Select(sample => ((string)sample["components"]![0]!["content"]!).Split('\n')[1]).Distinct().Count() == 5,
			"the thumbnail demo uses all five sizes with distinct attached portraits and captions");
		foreach (var name in ShowcaseMessages.ThumbnailArtworkNames)
		{
			using var artwork = ShowcaseMessages.OpenArtwork(name);
			Expect(artwork.ReadByte() == 0xFF && artwork.ReadByte() == 0xD8,
				"each approved illustration is embedded as a JPEG");
		}
		var profiles = (JArray)Layout(ShowcaseKind.Collapsibles)[1]["items"]!;
		var portraits = profiles.Select(item => item["components"]![0]!["accessory"]!).ToArray();
		Expect(profiles.Count == 3 && portraits.All(portrait => (int)portrait["type"]! == 11
				&& (portrait["size"]?.Type is null or JTokenType.Null))
			&& portraits.Select(portrait => (string)portrait["media"]!["url"]!)
				.SequenceEqual(ShowcaseMessages.AdoptionPortraitNames.Select(name => $"attachment://{name}")),
			"all three collapsible profiles reference their corresponding attached portrait");
		foreach (var name in ShowcaseMessages.AdoptionPortraitNames)
		{
			using var portrait = ShowcaseMessages.OpenArtwork(name);
			Expect(portrait.Length > 0 && portrait.ReadByte() == 0x89, "each approved PNG is embedded in the build");
		}
		var watchlist = Layout(ShowcaseKind.OverflowMenus);
		Expect(watchlist.Select(component => (int)component["type"]!).SequenceEqual([10, 9, 12, 1, 14, 10])
			&& (int)watchlist[1]["accessory"]!["type"]! == 25
			&& watchlist[1]["accessory"]!["groups"]?.Count() == 2
			&& watchlist[1]["accessory"]!["groups"]!.SelectMany(group => group["components"]!).Count() == 4,
			"the watchlist keeps four actions in overflow and puts Next pick below the gallery");
		VerifyWatchlistPicks(watchlist);

		static int[] LabelTypes(JArray form) => [.. form.Where(field => (int)field["type"]! == 18).Select(field => (int)field["component"]!["type"]!)];
		Expect(Form("string-select").Count == 1 && LabelTypes(Form("string-select")).SequenceEqual([3]), "Studio Reservation demonstrates only String Select in Label");
		var castForm = Form("entity-selects");
		Expect(castForm.Count == 5 && (int)castForm[0]["type"]! == 10 && LabelTypes(castForm).SequenceEqual([5, 7, 6, 8]),
			"Screening Cast List covers Text Display and each later select");
		var castMarkdown = (string)castForm[0]["content"]!;
		Expect(castMarkdown.StartsWith("### Before the screening\n", StringComparison.Ordinal) &&
			castMarkdown.Contains("**host**", StringComparison.Ordinal) && castMarkdown.Contains("*helpers*", StringComparison.Ordinal) &&
			castMarkdown.Contains("__pretend screening__", StringComparison.Ordinal) && castMarkdown.Contains("`#screening-room`", StringComparison.Ordinal) &&
			castMarkdown.Contains("- ~~Real invites~~", StringComparison.Ordinal) && castMarkdown.Contains("-# This won't ping anyone", StringComparison.Ordinal),
			"modal Text Display preserves the illustrative Discord Markdown on the wire");
		Expect(LabelTypes(Form("choice-groups")).SequenceEqual([21, 22, 23]), "Bento covers the three choice controls");
		Expect(LabelTypes(Form("color-picker")).SequenceEqual([28, 28]), "Color Picker uses two labeled inputs");

		var upload = Form("file-upload")[0]["component"]!;
		Expect((int)upload["type"]! == 19 && upload["file_types"]?.Type is null or JTokenType.Null, "Sticker Drop is not filtered");
		var filter = Form("file-type-filtering");
		var clip = filter[0]["component"]!;
		var stills = filter[1]["component"]!;
		Expect((int)clip["min_values"]! == 1 && (int)clip["max_values"]! == 1 && clip["file_types"]!.Values<string>().SequenceEqual(["video"])
			&& (int)stills["min_values"]! == 1 && (int)stills["max_values"]! == 3 && (bool)stills["required"]!
			&& stills["file_types"]!.Values<string>().SequenceEqual(["image"]), "Clip Check requires one video and one to three images");
		VerifyUploadEchoes();
		VerifyPaletteArtwork();
		Expect(ShowcaseModals.ColorLabel(new DiscordColor(0)) == "`#000000` · RGB integer 0" && ShowcaseModals.ColorLabel(null) == "Not set",
			"Color Picker distinguishes explicit black from unset");
		Console.WriteLine("Passed: ten standalone showcases, visibility gates, release boundaries, and modal wire payloads.");
	}

	private static void VerifyPaletteArtwork()
	{
		static DiscordInteractionData Submission(string gemValue) => JObject.Parse("""
			{"components":[
			  {"type":18,"component":{"type":28,"custom_id":"accent","value":9597403}},
			  {"type":18,"component":{"type":28,"custom_id":"secondary","value":GEM_VALUE}}
			]}
			""".Replace("GEM_VALUE", gemValue, StringComparison.Ordinal)).ToObject<DiscordInteractionData>()!;

		var (ribbon, blank) = ShowcaseModals.PaletteColors(Submission("null"));
		var (_, black) = ShowcaseModals.PaletteColors(Submission("0"));
		Expect(ribbon.Value == 0x9271DB && blank is null && black?.Value == 0,
			"the submitted picker values distinguish a blank gem from explicit black");
		using var source = ShowcaseMessages.OpenArtwork("palette-base.png");
		using var original = SKBitmap.Decode(source);
		using var pearl = ShowcasePaletteArtwork.Render(ribbon, blank);
		using var dark = ShowcasePaletteArtwork.Render(ribbon, black);
		using var mint = ShowcasePaletteArtwork.Render(ribbon, new DiscordColor("#54CFA9"));
		using var pearlBitmap = SKBitmap.Decode(pearl);
		using var darkBitmap = SKBitmap.Decode(dark);
		using var mintBitmap = SKBitmap.Decode(mint);

		SKColor Pixel(SKBitmap image, int x, int y) => image.GetPixel(x * original.Width / 660, y * original.Height / 440);
		var gem = Pixel(darkBitmap, 193, 52);
		var mintGem = Pixel(mintBitmap, 193, 52);
		var tintedRibbon = Pixel(pearlBitmap, 310, 196);
		Expect(Pixel(pearlBitmap, 193, 52) == Pixel(original, 193, 52) && gem.Red < 100 && gem.Red == gem.Green && gem.Green == gem.Blue,
			"a blank gem preserves the original pearl while explicit black produces dark shading");
		Expect(tintedRibbon.Blue > tintedRibbon.Red && mintGem.Green > mintGem.Red
			&& tintedRibbon == Pixel(mintBitmap, 310, 196) && Pixel(mintBitmap, 520, 80) == Pixel(original, 520, 80),
			"each picker recolors only its own region");
		var card = JObject.FromObject(ShowcaseModals.PaletteResult(ribbon, black));
		Expect((string?)card["components"]![1]!["items"]![0]!["media"]!["url"] == $"attachment://{ShowcasePaletteArtwork.FileName}"
			&& ((string)card["components"]![0]!["content"]!).Contains("#000000", StringComparison.Ordinal),
			"the modal returns the combined transformation card with exact color values");
	}

	private static void VerifyUploadEchoes()
	{
		const string video = "https://cdn.discordapp.com/ephemeral-attachments/10/20/clip.mp4?ex=123&is=456&hm=abc";
		const string still = "https://cdn.discordapp.com/ephemeral-attachments/10/21/cat.png?ex=123&is=456&hm=def";
		const string file = "https://cdn.discordapp.com/ephemeral-attachments/10/22/notes.txt?ex=123&is=456&hm=012";
		var submission = JObject.Parse($$$"""
			{
			  "components": [
				{"type":18,"component":{"type":19,"custom_id":"video","values":["20"]}},
				{"type":18,"component":{"type":19,"custom_id":"stills","values":["21","23"]}},
				{"type":18,"component":{"type":19,"custom_id":"files","values":["21","22"]}}
			  ],
			  "resolved": {"attachments":{
				"20":{"id":"20","filename":"clip.mp4","content_type":"video/mp4","url":"{{{video}}}","size":1},
				"21":{"id":"21","filename":"cat.png","content_type":"image/png","url":"{{{still}}}","size":1},
				"22":{"id":"22","filename":"notes.txt","content_type":"text/plain","url":"{{{file}}}","size":1},
				"23":{"id":"23","filename":"rejected.png","content_type":"image/png","url":"https://example.com/rejected.png","size":1}
			  }}
			}
			""").ToObject<DiscordInteractionData>()!;
		var filtered = new ShowcaseDemo(ShowcaseKind.FileFiltering, ShowcaseSurface.Modal, "file-type-filtering", "File Type Filtering", "Clip Check");
		var plain = new ShowcaseDemo(ShowcaseKind.FileUpload, ShowcaseSurface.Modal, "file-upload", "File Uploads", "Sticker Drop");
		JArray Layout(ShowcaseDemo demo) => (JArray)JObject.FromObject(ShowcaseModals.Result(demo, submission)[0])["components"]!;
		static IEnumerable<string?> PreviewUrls(JArray layout)
			=> layout.Where(item => (int)item["type"]! == 12).SelectMany(g => g["items"]!).Select(item => (string?)item["media"]!["url"]);

		Expect(PreviewUrls(Layout(filtered)).SequenceEqual([video, still]), "Clip Check renders signed video and still URLs in separate galleries and ignores a non-Discord URL");
		var sticker = Layout(plain);
		Expect(PreviewUrls(sticker).SequenceEqual([still])
			&& (string?)sticker.Last!["components"]![0]!["url"] == file, "Sticker Drop previews images and links to other uploads");
	}

	private static void VerifyWatchlistPicks(JArray first)
	{
		var titles = new[] { "The Apothecary Diaries", "Magic Knight Rayearth", "The World’s Strongest Witch" };
		for (var index = 0; index < titles.Length; index++)
		{
			var layout = index is 0 ? first : (JArray)JObject.FromObject(ShowcaseMessages.Watchlist(200, index, 1))["components"]!;
			var button = layout[3]["components"]![0]!;
			Expect((int)button["type"]! == 2 && (string?)button["label"] == "Next pick"
				&& (string?)button["custom_id"] == $"tracker-showcase:watch:200:{index}:{(index is 0 ? 0 : 1)}:roll"
				&& ((string)layout[1]["components"]![0]!["content"]!).Contains($"Pick {index + 1} of {titles.Length}", StringComparison.Ordinal),
				"each pick exposes its page number and the owner-scoped Next pick button");
			var artworkLink = layout[1]["accessory"]!["groups"]![1]!["components"]![1]!;
			var mediaUrl = (string?)layout[2]["items"]![0]!["media"]!["url"];
			Expect(((string)layout[1]["components"]![0]!["content"]!).Contains(titles[index], StringComparison.Ordinal)
				&& Uri.TryCreate(mediaUrl, UriKind.Absolute, out var media) && media.Scheme == "https"
				&& (media.AbsolutePath.EndsWith(".jpg", StringComparison.Ordinal) || media.AbsolutePath.EndsWith(".webp", StringComparison.Ordinal))
				&& (string?)artworkLink["label"] == "Official artwork source"
				&& Uri.TryCreate((string?)artworkLink["url"], UriKind.Absolute, out var url) && url.Scheme == "https",
				"each watchlist pick uses an HTTPS gallery image and keeps its official source link");
		}
	}

	private static void Expect(bool condition, string message)
	{
		if (!condition)
			throw new InvalidOperationException($"Failed: {message}.");
	}
}
