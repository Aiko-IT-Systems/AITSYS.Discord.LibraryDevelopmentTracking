// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text.RegularExpressions;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using DisCatSharp;
using DisCatSharp.Entities;
using DisCatSharp.Enums;

using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal sealed partial class BotRequestNotifications(DiscordConfig config, bool designPreview,
	Func<ulong, DiscordContainerComponent, CancellationToken, Task> send,
	Func<BotRegistrationRequest, string?, BotRequestNotifications.CardProfiles>? profiles = null)
{
	internal sealed record Profile(string Name, string? ImageUrl = null);
	internal sealed record CardProfiles(Profile Server, Profile Bot, Profile Reviewer);

	internal bool RequesterUpdatesEnabled => designPreview || config.BotRequestRequesterDms;

	internal static BotRequestNotifications Create(DiscordConfig config, bool designPreview, DiscordClient discord)
		=> new(config, designPreview, async (id, card, token) =>
		{
			var user = await discord.GetUserAsync(id, cancellationToken: token);
			if (user.IsBot)
				throw new InvalidOperationException("Bot request notifications are only sent to people.");
			await user.SendMessageAsync(BuildMessage(card), token);
		}, (request, reviewer) => ResolveProfiles(discord, request, reviewer));

	internal static DiscordMessageBuilder BuildMessage(DiscordContainerComponent card)
		=> new DiscordMessageBuilder().WithV2Components().WithAllowedMentions(Mentions.None).AddComponents(card);

	internal Task<string> NewRequestAsync(bool removal, int count, ILogger logger)
		=> config.BotRequestAdminDmUserId is ulong id && id != 0
			? DeliverAsync(id, () => new DiscordContainerComponent([
				new DiscordTextDisplayComponent(count == 1 ? "## New bot request" : $"## {count} new bot requests"),
				new DiscordTextDisplayComponent($"{RequestType(removal)}\nOpen **Admin → Bot Requests** to review.")
			]), logger)
			: Task.FromResult("disabled");

	internal Task<string> DecisionAsync(BotRegistrationRequest request, ILogger logger)
	{
		var approved = request.Decision == "approved";
		return ForRequesterAsync(request, approved ? "Request approved" : "Request denied", approved ? "Approved" : "Denied",
			request.ReviewReason, request.ReviewerId, logger);
	}

	internal Task<string> UpdateAsync(BotRegistrationRequest request, string update, string reviewer, ILogger logger)
		=> ForRequesterAsync(request, "Request update", "Notice", update, reviewer, logger);

	private static string RequestType(bool removal) => removal ? "Bot removal request" : "Bot addition request";

	private Task<string> ForRequesterAsync(BotRegistrationRequest request, string heading, string status, string? response,
		string? reviewer, ILogger logger)
		=> RequesterUpdatesEnabled && DiscordSnowflake.TryParse(request.RequesterId, out var id)
			? DeliverAsync(id, () => BuildResponse(request, heading, status, response, profiles?.Invoke(request, reviewer)
				?? new(new("Test server"), new("Test bot"), new("Tracker staff"))), logger)
			: Task.FromResult("disabled");

	private static DiscordContainerComponent BuildResponse(BotRegistrationRequest request, string heading, string status,
		string? response, CardProfiles profiles)
	{
		var serverName = Escape(profiles.Server.Name);
		var kind = RequestType(request.Kind == BotRegistrationRequest.RemovalKind);
		var reason = string.IsNullOrWhiteSpace(request.Purpose) ? " No reason provided." : $"\n{CodeBlock(request.Purpose)}";
		var details = $"**Bot ID:** `{request.BotId}`\n**What:** {kind}\n**Where:** {serverName}"
			+ $"\n**When:** <t:{request.CreatedAt.ToUnixTimeSeconds()}:f>\n**Reason:**{reason}";
		var responseText = string.IsNullOrWhiteSpace(response)
			? status == "Approved" ? "Your request was approved." : "Your request was denied."
			: CodeBlock(response);

		return new([
			.. WithProfile(profiles.Server, ThumbnailSize.MediumResponsive, new(serverName), new($"## {heading}")).Cast<DiscordComponent>(),
			new DiscordCollapsibleComponent([
				new("Request details", [
					.. WithProfile(profiles.Bot, ThumbnailSize.Small, new DiscordTextDisplayComponent($"**{Escape(profiles.Bot.Name)}**")),
					new DiscordTextDisplayComponent(details)
				], kind, expanded: false),
				new("Staff response", WithProfile(profiles.Reviewer, ThumbnailSize.Small,
					new DiscordTextDisplayComponent($"**{Escape(profiles.Reviewer.Name)}**\n{responseText}")), status, expanded: true)
			])
		]);
	}

	private static ICollapsibleItemComponent[] WithProfile(Profile profile, ThumbnailSize size, params DiscordTextDisplayComponent[] text)
		=> profile.ImageUrl is { Length: > 0 } url
			? [new DiscordSectionComponent(text).WithThumbnailComponent(url, size: size)]
			: [.. text];

	private static CardProfiles ResolveProfiles(DiscordClient discord, BotRegistrationRequest request, string? reviewer)
	{
		var guild = DiscordSnowflake.TryParse(request.GuildId, out var guildId) ? discord.Guilds.GetValueOrDefault(guildId) : null;
		Profile? FindUser(string? id, bool isBot)
		{
			if (!DiscordSnowflake.TryParse(id, out var userId))
				return null;
			if (guild?.Members.GetValueOrDefault(userId) is { } member && member.IsBot == isBot)
				return new(member.DisplayName, member.AvatarUrl);
			if (discord.UserCache.GetValueOrDefault(userId) is { } user && user.IsBot == isBot)
				return new(string.IsNullOrWhiteSpace(user.GlobalName) ? user.Username : user.GlobalName, user.AvatarUrl);
			return null;
		}

		return new(new(guild?.Name ?? "Test server", guild?.IconUrl), FindUser(request.BotId, true) ?? new("Test bot"),
			FindUser(reviewer, false) ?? new("Tracker staff"));
	}

	[GeneratedRegex(@"[\\`*_~|>#\[\]()]")]
	private static partial Regex DiscordMarkdown();
	private static string Escape(string text) => DiscordMarkdown().Replace(text.Replace("<", "<\u200B", StringComparison.Ordinal), @"\$0");

	// Keep pasted backticks from closing the surrounding Discord code block.
	private static string CodeBlock(string text) => $"```\n{text.Replace("``", "`\u200B`", StringComparison.Ordinal)}\n```";

	private async Task<string> DeliverAsync(ulong id, Func<DiscordContainerComponent> buildCard, ILogger logger)
	{
		if (designPreview)
			return "preview";

		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		try
		{
			await send(id, buildCard(), timeout.Token);
			return "sent";
		}
		catch (Exception ex)
		{
			// Don't log the recipient, outbound text or Discord's response body.
			logger.LogWarning("A bot request DM could not be confirmed ({ExceptionType}).", ex.GetType().Name);
			return "unconfirmed";
		}
	}
}
