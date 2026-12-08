// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;
using System.Text;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Net.Serialization;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal static class ShowcaseSources
{
	internal const string EmojiName = "showcase_json";
	internal const string WatchlistKey = "overflow-menus";
	private const string Prefix = "tracker-showcase:source:";

	internal static DiscordActionRowComponent Button(ShowcaseDemo demo, DiscordClient client)
		=> Button(demo.Surface, demo.Key, client.Emojis.Values.FirstOrDefault(x => x.Name == EmojiName)?.Id);

	internal static DiscordActionRowComponent WatchlistButton(DiscordClient client, int page, int saved)
		=> Button(ShowcaseSurface.Message, WatchlistKey, client.Emojis.Values.FirstOrDefault(x => x.Name == EmojiName)?.Id, page, saved);

	internal static DiscordActionRowComponent Button(ShowcaseSurface surface, string key, ulong? emojiId = null, int page = 0, int saved = 0)
	{
		var id = Prefix + (surface is ShowcaseSurface.Modal ? "modal:" : "message:") + key;
		if (surface is ShowcaseSurface.Message && key == WatchlistKey)
			id += FormattableString.Invariant($":{page}:{saved}");

		return new([emojiId is > 0
			? new DiscordButtonComponent(ButtonStyle.Secondary, id, "View Source", emoji: new DiscordComponentEmoji(emojiId.Value))
			: new DiscordButtonComponent(ButtonStyle.Secondary, id, "View Source")]);
	}

	internal static bool TryParse(string customId, out ShowcaseSurface surface, out string key, out int page, out int saved)
	{
		surface = default;
		key = "";
		page = saved = 0;
		if (!customId.StartsWith(Prefix, StringComparison.Ordinal))
			return false;

		var parts = customId[Prefix.Length..].Split(':');
		if (parts.Length < 2 || parts[0] is not ("modal" or "message") || parts[1].Length is 0)
			return false;

		surface = parts[0] == "modal" ? ShowcaseSurface.Modal : ShowcaseSurface.Message;
		key = parts[1];
		return surface is ShowcaseSurface.Message && key == WatchlistKey
			? parts.Length == 4 && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out page)
				&& int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out saved)
				&& page < ShowcaseMessages.WatchlistCount && saved < (1 << ShowcaseMessages.WatchlistCount)
			: parts.Length == 2;
	}

	internal static async Task HandleInteractionAsync(DiscordInteraction interaction, DiscordConfig config, CancellationToken token)
	{
		if (interaction.Data?.CustomId is not string customId || !customId.StartsWith(Prefix, StringComparison.Ordinal))
			return;

		var response = new DiscordInteractionResponseBuilder().AsEphemeral().WithAllowedMentions(Mentions.None);
		if (!TryParse(customId, out var surface, out var key, out var page, out var saved)
			|| await ShowcaseCatalog.FindAsync(surface, key, config, interaction.GuildId, ephemeral: true, token) is not { } demo)
		{
			await interaction.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource,
				response.WithContent("This showcase source is unavailable here."), cancellationToken: token);
			return;
		}

		var pages = InlinePages(Annotated(Payload(demo, page, saved), demo.Surface));
		await interaction.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource,
			response.WithV2Components().AddComponents(pages[0]), cancellationToken: token);
		foreach (var pageContainer in pages.Skip(1))
			await interaction.CreateFollowupMessageAsync(new DiscordFollowupMessageBuilder()
				.AsEphemeral().WithV2Components().WithAllowedMentions(Mentions.None).AddComponents(pageContainer), cancellationToken: token);
	}

	internal static IReadOnlyList<DiscordContainerComponent> InlinePages(string jsonc)
	{
		const string opening = "```jsonc\n";
		const string closing = "\n```";
		const int textLimit = 4000;

		// Literal Markdown fences can occur inside JSON strings. Escape the backticks as JSON characters.
		jsonc = jsonc.TrimEnd('\n').Replace("```", "\\u0060\\u0060\\u0060", StringComparison.Ordinal);

		var pages = new List<DiscordContainerComponent>();
		var budget = textLimit - opening.Length - closing.Length;
		for (var start = 0; start < jsonc.Length;)
		{
			var length = Math.Min(budget, jsonc.Length - start);
			if (start + length < jsonc.Length)
			{
				var lineEnd = jsonc.LastIndexOf('\n', start + length - 1, length);
				if (lineEnd >= start)
					length = lineEnd - start + 1;
				else if (char.IsHighSurrogate(jsonc[start + length - 1]))
					length--;
			}
			var block = opening + jsonc.Substring(start, length) + closing;
			pages.Add(new([new DiscordTextDisplayComponent(block)]));
			start += length;
		}
		return pages;
	}

	internal static JObject Payload(ShowcaseDemo demo, int page = 0, int saved = 0)
	{
		if (demo.Surface is ShowcaseSurface.Modal)
		{
			var modal = ShowcaseModals.Create(demo, $"showcase:{demo.Key}");
			return JObject.Parse(DiscordJson.SerializeObject(new
			{
				type = InteractionResponseType.Modal,
				data = new { custom_id = modal.CustomId, title = modal.Title, components = modal.Components }
			}));
		}

		// In the webhook PATCH, only IsComponentsV2 is set; an ephemeral flag is sent on the earlier defer.
		// Use the message builders, not a received message (Discord can enrich its attachment and component data).
		var container = demo.Kind is ShowcaseKind.OverflowMenus
			? ShowcaseMessages.Watchlist(0, page, saved)
			: ShowcaseMessages.Create(demo.Kind, 0);
		var attachments = ShowcaseMessages.AttachmentNames(demo.Kind);
		var payload = new JObject();
		if (attachments.Count is > 0)
			payload["attachments"] = JArray.FromObject(attachments.Select((filename, id) => new { filename, id }));
		payload["components"] = JArray.Parse(DiscordJson.SerializeObject(new[] { container }));
		payload["flags"] = (long)MessageFlags.IsComponentsV2;

		foreach (var file in payload.Descendants().OfType<JObject>().Where(obj => (int?)obj["type"] == (int)ComponentType.File && obj["file"] is JObject).ToArray())
		{
			if ((int?)file["size"] is 0)
				file.Remove("size");
			((JObject)file["file"]!).Remove("flags");
			((JObject)file["file"]!).Remove("loading_state");
		}
		return payload;
	}

	internal static string Annotated(JObject payload, ShowcaseSurface surface)
	{
		var output = new StringBuilder();
		using var writer = new StringWriter(output, CultureInfo.InvariantCulture) { NewLine = "\n" };
		Write(payload, 0);
		writer.WriteLine();
		return output.ToString();

		void Write(JToken value, int depth)
		{
			var (open, close) = value is JObject ? ('{', '}') : ('[', ']');
			if (value is not (JObject or JArray))
			{
				writer.Write(value.ToString(Formatting.None));
				return;
			}

			writer.Write(open);
			var items = value.Children().ToArray();
			for (var i = 0; i < items.Length; i++)
			{
				writer.WriteLine();
				writer.Write(new string(' ', (depth + 1) * 2));
				var child = items[i];
				if (child is JProperty property)
				{
					writer.Write(JsonConvert.ToString(property.Name));
					writer.Write(": ");
					child = property.Value;
				}

				Write(child, depth + 1);
				if (i < items.Length - 1)
					writer.Write(',');
				if (Comment(child, surface) is { } comment)
					writer.Write(" // " + comment);
			}
			if (items.Length > 0)
			{
				writer.WriteLine();
				writer.Write(new string(' ', depth * 2));
			}
			writer.Write(close);
		}
	}

	private static string? Comment(JToken token, ShowcaseSurface surface)
	{
		if (token.Type is not JTokenType.Integer || token.Value<long>() is < 0 or > int.MaxValue)
			return null;

		var number = token.Value<int>();
		if (token.Parent is JArray { Parent: JProperty { Name: "channel_types" } })
			return Describe<ChannelType>(number);
		if (token.Parent is not JProperty { Parent: JObject owner } field)
			return null;

		var type = (ComponentType?)((int?)owner["type"]);
		return field.Name switch
		{
			"type" when owner.Parent is null && surface is ShowcaseSurface.Modal => Describe<InteractionResponseType>(number),
			"type" => Describe<ComponentType>(number),
			"style" when type is ComponentType.Button => Describe<ButtonStyle>(number),
			"style" when type is ComponentType.MenuActionItem => Describe<MenuActionItemStyle>(number),
			"size" when type is ComponentType.Thumbnail => Describe<ThumbnailSize>(number),
			"spacing" when type is ComponentType.Separator => Describe<SeparatorSpacingSize>(number),
			"flags" when owner.Parent is null && number == (int)MessageFlags.IsComponentsV2 => "MessageFlags.IsComponentsV2",
			"flags" when number is 0 && owner.Parent is JProperty { Name: "media" } => "UnfurledMediaFlags.None",
			"loading_state" => Describe<LoadingState>(number),
			"default" when type is ComponentType.ColorPicker => $"RGB #{number:X6}",
			_ => null
		};

		static string? Describe<T>(int value) where T : struct, Enum
			=> Enum.GetName((T)Enum.ToObject(typeof(T), value)) is { } name ? $"{typeof(T).Name}.{name}" : null;
	}
}
