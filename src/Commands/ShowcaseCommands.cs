// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Text;

using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp.ApplicationCommands;
using DisCatSharp.ApplicationCommands.Attributes;
using DisCatSharp.ApplicationCommands.Context;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Exceptions;
using DisCatSharp.Interactivity.Extensions;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Commands;

[ApplicationCommandRequireTeamMember]
[SlashCommandGroup("showcase", "Try Discord component features", integrationTypes: [ApplicationCommandIntegrationTypes.GuildInstall, ApplicationCommandIntegrationTypes.UserInstall],
	allowedContexts: [InteractionContextType.Guild, InteractionContextType.BotDm, InteractionContextType.PrivateChannel])]
public class ShowcaseCommands : ApplicationCommandsModule
{
	private const string EphemeralDescription = "Show the response only to you. Defaults to true.";
	private const string Unavailable = "That showcase isn’t available with these options. Try an available demo or set ephemeral to true.";

	[SlashCommand("all", "Try the full component showcase")]
	public Task<DiscordInteractionCallbackResponse> AllAsync(InteractionContext ctx,
		[Option("ephemeral", EphemeralDescription)] bool ephemeral = true)
		=> ExplainAsync(ctx, "Not implemented yet.");

	[SlashCommand("message", "Try a message component showcase")]
	public async Task MessageAsync(InteractionContext ctx,
		[Autocomplete(typeof(MessageShowcaseProvider)), Option("feature", "Message feature to try", true)] string feature,
		[Option("ephemeral", EphemeralDescription)] bool ephemeral = true)
	{
		var config = DiscordBot.Configuration.DiscordConfig;
		if (await ShowcaseCatalog.FindAsync(ShowcaseSurface.Message, feature, config, ctx.GuildId, ephemeral, DiscordBot.Shutdown.Token) is not { } demo)
		{
			await ExplainAsync(ctx, Unavailable);
			return;
		}

		await ctx.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource,
			ephemeral ? new DiscordInteractionResponseBuilder().AsEphemeral() : null);
		var message = new DiscordWebhookBuilder().WithV2Components().WithAllowedMentions(Mentions.None)
			.AddComponents(ShowcaseMessages.Create(demo.Kind, ctx.UserId));
		using var menu = demo.Kind is ShowcaseKind.ComponentsV2
			? new MemoryStream(Encoding.UTF8.GetBytes(ShowcaseMessages.CafeMenu))
			: null;
		if (menu is not null)
			message.AddFile(ShowcaseMessages.CafeMenuName, menu);

		var artworkNames = demo.Kind switch
		{
			ShowcaseKind.ComponentsV2 => ShowcaseMessages.CafeArtworkNames,
			ShowcaseKind.Collapsibles => ShowcaseMessages.AdoptionPortraitNames,
			ShowcaseKind.ThumbnailSizes => ShowcaseMessages.ThumbnailArtworkNames,
			_ => []
		};
		var artworkStreams = new List<Stream>(artworkNames.Count);
		try
		{
			foreach (var name in artworkNames)
			{
				var artwork = ShowcaseMessages.OpenArtwork(name);
				artworkStreams.Add(artwork);
				message.AddFile(name, artwork);
			}
			await ctx.EditResponseAsync(message);
		}
		catch (BadRequestException) when (demo.Testing)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent("Discord didn’t accept this test component here. Try again in an approved test server using a supported client."));
		}
		finally
		{
			foreach (var artwork in artworkStreams)
				artwork.Dispose();
		}
	}

	[SlashCommand("modal", "Try a modal component showcase")]
	public async Task ModalAsync(InteractionContext ctx,
		[Autocomplete(typeof(ModalShowcaseProvider)), Option("feature", "Modal feature to try", true)] string feature,
		[Option("ephemeral", EphemeralDescription)] bool ephemeral = true)
	{
		var config = DiscordBot.Configuration.DiscordConfig;
		if (await ShowcaseCatalog.FindAsync(ShowcaseSurface.Modal, feature, config, ctx.GuildId, ephemeral, DiscordBot.Shutdown.Token) is not { } demo)
		{
			await ExplainAsync(ctx, Unavailable);
			return;
		}

		var modal = ShowcaseModals.Create(demo);
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(DiscordBot.Shutdown.Token);
		timeout.CancelAfter(DiscordBot.InteractivityTimeout);
		var submission = ctx.Client.GetInteractivity().WaitForModalAsync(modal.CustomId, timeout.Token);
		try
		{
			await ctx.CreateModalResponseAsync(modal);
		}
		catch (BadRequestException) when (demo.Testing)
		{
			await timeout.CancelAsync();
			await submission;
			await ExplainAsync(ctx, "Discord didn’t accept this test modal here.");
			return;
		}
		catch
		{
			await timeout.CancelAsync();
			await submission;
			throw;
		}

		var result = await submission;
		if (result.TimedOut)
			return;

		var interaction = result.Result.Interaction;
		if (interaction.User.Id != ctx.UserId || interaction.GuildId != ctx.GuildId || interaction.ChannelId != ctx.Interaction.ChannelId
			|| await ShowcaseCatalog.FindAsync(ShowcaseSurface.Modal, feature, config, interaction.GuildId, ephemeral, DiscordBot.Shutdown.Token) is null)
		{
			await interaction.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource,
				new DiscordInteractionResponseBuilder().AsEphemeral().WithContent(Unavailable));
			return;
		}

		if (demo.Kind is ShowcaseKind.ColorPicker)
		{
			await interaction.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource,
				ephemeral ? new DiscordInteractionResponseBuilder().AsEphemeral() : null);
			var (ribbon, gem) = ShowcaseModals.PaletteColors(interaction.Data);
			using var artwork = ShowcasePaletteArtwork.Render(ribbon, gem);
			await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().WithAllowedMentions(Mentions.None)
				.AddFile(ShowcasePaletteArtwork.FileName, artwork).AddComponents(ShowcaseModals.PaletteResult(ribbon, gem)));
			return;
		}

		var cards = ShowcaseModals.Result(demo, interaction.Data);
		var hasPrivateDetails = demo.Kind is ShowcaseKind.EntitySelects or ShowcaseKind.FileUpload or ShowcaseKind.FileFiltering;
		var response = new DiscordInteractionResponseBuilder().WithV2Components().WithAllowedMentions(Mentions.None);
		if (ephemeral)
			response.AsEphemeral();
		response.AddComponents(!ephemeral && hasPrivateDetails
			? [ShowcaseMessages.Card(demo.Title, "Demo complete. The submitter received the details privately.")]
			: cards);
		await interaction.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource, response);
		if (!ephemeral && hasPrivateDetails)
			await interaction.CreateFollowupMessageAsync(new DiscordFollowupMessageBuilder().AsEphemeral().WithV2Components().WithAllowedMentions(Mentions.None).AddComponents(cards));
	}

	private static Task<DiscordInteractionCallbackResponse> ExplainAsync(InteractionContext ctx, string message)
		=> ctx.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource,
			new DiscordInteractionResponseBuilder().AsEphemeral().WithContent(message));
}
