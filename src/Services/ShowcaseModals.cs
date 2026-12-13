// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal static class ShowcaseModals
{
	private static readonly DiscordColor s_defaultRibbon = new("#B796FF");
	private static readonly (string Key, string Name)[] s_sessions =
	[
		("illustration", "Illustration"), ("storyboarding", "Storyboarding"), ("animation", "Animation"),
		("compositing", "Compositing")
	];
	private static readonly (string Key, string Name)[] s_mains =
	[
		("teriyaki", "Chicken teriyaki"), ("salmon", "Salmon"), ("veggie", "Veggie")
	];
	private static readonly (string Key, string Name)[] s_sides =
	[
		("egg", "Tamago"), ("edamame", "Edamame"), ("pickles", "Pickles"), ("salad", "Potato salad")
	];

	internal static DiscordInteractionModalBuilder Create(ShowcaseDemo demo, string? customId = null)
	{
		var modal = new DiscordInteractionModalBuilder(demo.Title, customId);
		switch (demo.Kind)
		{
			case ShowcaseKind.StringSelect:
				modal.AddLabelComponent(new("Session", "Choose one studio session.",
					new DiscordStringSelectComponent("Pick a session", s_sessions.Select(item => new DiscordStringSelectComponentOption(item.Name, item.Key)),
						"session", minOptions: 1, required: true)));
				break;
			case ShowcaseKind.EntitySelects:
				modal.AddTextDisplayComponent(new("""
					### Before the screening
					Pick a **host** and a few *helpers* for a __pretend screening__.
					- Choose an audience role and a room like `#screening-room`.
					- ~~Real invites~~ Just a rehearsal.
					-# This won't ping anyone, change roles, or post in the room.
					"""));
				modal.AddLabelComponent(new("Host", component: new DiscordUserSelectComponent("Select a host", "host", required: true)));
				modal.AddLabelComponent(new("Helpers", component: new DiscordMentionableSelectComponent("Select users or roles", "helpers", minOptions: 0, maxOptions: 3, required: false)));
				modal.AddLabelComponent(new("Audience", component: new DiscordRoleSelectComponent("Select a role", "audience", minOptions: 0, required: false)));
				modal.AddLabelComponent(new("Room", component: new DiscordChannelSelectComponent("Select a text channel", [ChannelType.Text], "room", required: true)));
				break;
			case ShowcaseKind.FileUpload:
				modal.AddLabelComponent(new("Sample files", "Add one or two files. No file-type filter is applied.",
					new DiscordFileUploadComponent("files", minOptions: 1, maxOptions: 2)));
				break;
			case ShowcaseKind.ChoiceGroups:
				modal.AddLabelComponent(new("Main", component: new DiscordRadioGroupComponent(s_mains.Select(item => new DiscordRadioGroupComponentOption(item.Name, item.Key)), "main", required: true)));
				modal.AddLabelComponent(new("Sides", component: new DiscordCheckboxGroupComponent(s_sides.Select(item => new DiscordCheckboxGroupComponentOption(item.Name, item.Key)),
					"sides", minValues: 0, maxValues: 3, required: false)));
				modal.AddLabelComponent(new("Add a cat-shaped napkin?", component: new DiscordCheckboxComponent("napkin")));
				break;
			case ShowcaseKind.FileFiltering:
				modal.AddLabelComponent(new("Clip", "Add one video.", new DiscordFileUploadComponent("video", fileTypes: ["video"])));
				modal.AddLabelComponent(new("Stills", "Add one to three images.", new DiscordFileUploadComponent("stills", minOptions: 1, maxOptions: 3, fileTypes: ["image"])));
				break;
			case ShowcaseKind.ColorPicker:
				modal.AddLabelComponent(new("Ribbon", "Pick the main color.", new DiscordColorPickerComponent("accent", required: true, defaultColor: s_defaultRibbon)));
				modal.AddLabelComponent(new("Wand gem", "Leave this empty for a pearl gem.", new DiscordColorPickerComponent("secondary", required: false)));
				break;
			default:
				throw new ArgumentOutOfRangeException(nameof(demo));
		}
		return modal;
	}

	internal static DiscordContainerComponent[] Result(ShowcaseDemo demo, DiscordInteractionData data)
	{
		var fields = data.ModalComponents.OfType<DiscordLabelComponent>().Select(label => label.Component).OfType<DiscordComponent>().ToArray();
		T? Read<T>(string id) where T : DiscordComponent => fields.OfType<T>().FirstOrDefault(component => component.CustomId == id);
		string[] Selected(string id) => Read<DiscordBaseSelectComponent>(id)?.SelectedValues ?? [];
		var resolved = data.Resolved;
		string Name(string id)
		{
			return !ulong.TryParse(id, out var snowflake)
				? "Unknown selection"
				: (resolved?.Members?.GetValueOrDefault(snowflake)?.DisplayName
				?? resolved?.Users?.GetValueOrDefault(snowflake)?.Username
				?? resolved?.Roles?.GetValueOrDefault(snowflake)?.Name
				?? resolved?.Channels?.GetValueOrDefault(snowflake)?.Name ?? "Unavailable").Sanitize();
		}
		string Names(string id)
		{
			var names = Selected(id).Select(Name).ToArray();
			return names.Length is 0 ? "None selected" : string.Join(", ", names);
		}
		DiscordAttachment?[] Files(string id)
			=> [.. (Read<DiscordFileUploadComponent>(id)?.Values ?? [])
				.Select(value => ulong.TryParse(value, out var fileId) ? resolved?.Attachments?.GetValueOrDefault(fileId) : null)];
		return demo.Kind switch
		{
			ShowcaseKind.StringSelect => [ShowcaseMessages.Card(demo.Title, $"**Session:** {OptionName(s_sessions, Selected("session").FirstOrDefault())}\n-# Demo only. No studio was booked.")],
			ShowcaseKind.EntitySelects => [ShowcaseMessages.Card(demo.Title, $"**Host:** {Names("host")}\n**Helpers:** {Names("helpers")}\n**Audience:** {Names("audience")}\n**Room:** {Names("room")}\n-# No messages or pings were sent.")],
			ShowcaseKind.FileUpload => [UploadResult(demo.Title, ("Files", Files("files")))],
			ShowcaseKind.ChoiceGroups => [ShowcaseMessages.Card(demo.Title,
				$"**Main:** {OptionName(s_mains, Read<DiscordRadioGroupComponent>("main")?.SelectedValue)}\n**Sides:** {string.Join(", ", (Read<DiscordCheckboxGroupComponent>("sides")?.SelectedValues ?? []).Select(value => OptionName(s_sides, value)).DefaultIfEmpty("None"))}\n**Cat napkin:** {(Read<DiscordCheckboxComponent>("napkin")?.Value is true ? "Included" : "Skipped")}\n-# Demo only. No order was placed.")],
			ShowcaseKind.FileFiltering => [UploadResult(demo.Title, ("Video", Files("video")), ("Stills", Files("stills")))],
			_ => throw new ArgumentOutOfRangeException(nameof(demo))
		};
	}

	internal static DiscordContainerComponent UploadResult(string title, params (string Label, DiscordAttachment?[] Files)[] groups)
	{
		var components = new List<DiscordComponent>();
		foreach (var (label, files) in groups)
		{
			var names = files.Select(file => file?.Filename?.Sanitize() ?? "Unavailable file");
			var summary = files.Length is 0 ? "No files received" : $"{files.Length} · {string.Join(", ", names)}";
			components.Add(new DiscordTextDisplayComponent($"**{label}:** {summary}"));

			var previews = new List<DiscordMediaGalleryItem>();
			var downloads = new List<DiscordLinkButtonComponent>();
			for (var index = 0; index < files.Length; index++)
			{
				var file = files[index];
				if (file?.Url?.ToUri() is not { IsAbsoluteUri: true, Scheme: "https" } url
					|| url.Host is not ("cdn.discordapp.com" or "media.discordapp.net")
					|| !(url.AbsolutePath.StartsWith("/attachments/", StringComparison.Ordinal)
						|| url.AbsolutePath.StartsWith("/ephemeral-attachments/", StringComparison.Ordinal)))
					continue;

				if (file.ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) is true
					|| file.ContentType?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) is true)
					previews.Add(new(url.OriginalString, $"{label} · upload {index + 1}"));
				else
					downloads.Add(new(url.OriginalString, $"Open file {index + 1}"));
			}
			if (previews.Count > 0)
				components.Add(new DiscordMediaGalleryComponent(previews));
			if (downloads.Count > 0)
				components.Add(new DiscordActionRowComponent(downloads));
		}
		return ShowcaseMessages.Card(title, "-# These uploads are only shown to you. The bot doesn’t download or store them.", [.. components]);
	}

	internal static (DiscordColor Ribbon, DiscordColor? Gem) PaletteColors(DiscordInteractionData data)
	{
		var fields = data.ModalComponents.OfType<DiscordLabelComponent>().Select(label => label.Component).OfType<DiscordColorPickerComponent>();
		DiscordColor? ribbon = null, gem = null;
		foreach (var field in fields)
			switch (field.CustomId)
			{
				case "accent": ribbon = field.Value; break;
				case "secondary": gem = field.Value; break;
			}
		return (ribbon ?? s_defaultRibbon, gem);
	}

	internal static DiscordContainerComponent PaletteResult(DiscordColor ribbon, DiscordColor? gem)
		=> new([
			new DiscordTextDisplayComponent($"## Magical Girl Palette Lab\n**Ribbon:** {ColorLabel(ribbon)}\n**Wand gem:** {(gem is null ? "Not set (pearl)" : ColorLabel(gem))}"),
			new DiscordMediaGalleryComponent([new($"attachment://{ShowcasePaletteArtwork.FileName}", "Magical girl transformation card with your chosen ribbon and wand gem colors")])
		], accentColor: ribbon);

	internal static string ColorLabel(DiscordColor? color)
		=> color is { } selected ? $"`#{selected.Value:X6}` · RGB integer {selected.Value}" : "Not set";

	private static string OptionName(IEnumerable<(string Key, string Name)> options, string? key)
		=> options.FirstOrDefault(option => option.Key == key).Name ?? "None selected";
}
