// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

using DisCatSharp;
using DisCatSharp.Entities;

using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

internal sealed class BotRequestNotifications(DiscordConfig config, bool designPreview, Func<ulong, string, CancellationToken, Task> send)
{
	internal bool RequesterUpdatesEnabled => designPreview || config.BotRequestRequesterDms;

	internal static BotRequestNotifications Create(DiscordConfig config, bool designPreview, DiscordClient discord)
		=> new(config, designPreview, async (id, message, token) =>
		{
			var user = await discord.GetUserAsync(id, cancellationToken: token);
			if (user.IsBot)
				throw new InvalidOperationException("Bot request notifications are only sent to people.");
			await user.SendMessageAsync(new DiscordMessageBuilder().WithContent(message).WithAllowedMentions(Mentions.None).SuppressEmbeds(), token);
		});

	internal Task<string> NewRequestAsync(bool removal, int count, ILogger logger)
		=> config.BotRequestAdminDmUserId is ulong id && id != 0
			? DeliverAsync(id, $"Tracker: {count} new bot {(removal ? "removal" : "registration")} request(s). Open Admin → Bot Requests to review.", logger)
			: Task.FromResult("disabled");

	internal Task<string> DecisionAsync(BotRegistrationRequest request, ILogger logger)
		=> ForRequesterAsync(request, $"Tracker: your bot {Kind(request)} request was {request.Decision}. Open Manage Apps for request history.", logger);

	internal Task<string> UpdateAsync(BotRegistrationRequest request, string update, ILogger logger)
		=> ForRequesterAsync(request, $"Tracker: staff sent an update about your bot {Kind(request)} request.\n\n{update}", logger);

	private static string Kind(BotRegistrationRequest request)
		=> request.Kind == BotRegistrationRequest.RemovalKind ? "removal" : "registration";

	private Task<string> ForRequesterAsync(BotRegistrationRequest request, string message, ILogger logger)
		=> RequesterUpdatesEnabled && DiscordSnowflake.TryParse(request.RequesterId, out var id)
			? DeliverAsync(id, message, logger)
			: Task.FromResult("disabled");

	private async Task<string> DeliverAsync(ulong id, string message, ILogger logger)
	{
		if (designPreview)
			return "preview";

		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		try
		{
			await send(id, message, timeout.Token);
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
