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
			.AddComponents(ShowcaseMessages.Create(demo.Kind, ctx.UserId), ShowcaseSources.Button(demo, ctx.Client));
		var names = ShowcaseMessages.AttachmentNames(demo.Kind);
		var streams = new List<Stream>(names.Count);
		try
		{
			foreach (var name in names)
			{
				var file = name == ShowcaseMessages.CafeMenuName
					? new MemoryStream(Encoding.UTF8.GetBytes(ShowcaseMessages.CafeMenu))
					: ShowcaseMessages.OpenArtwork(name);
				streams.Add(file);
				message.AddFile(name, file);
			}
			await ctx.EditResponseAsync(message);
		}
		catch (BadRequestException) when (demo.Testing || demo.Kind is ShowcaseKind.Collapsibles or ShowcaseKind.OverflowMenus or ShowcaseKind.ThumbnailSizes)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent("Discord didn’t accept this component here. If you’re in a DM, try it in a server."));
		}
		finally
		{
			foreach (var stream in streams)
				stream.Dispose();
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
		catch (BadRequestException) when (demo.Testing || demo.Kind is ShowcaseKind.ColorPicker)
		{
			await timeout.CancelAsync();
			await submission;
			await ExplainAsync(ctx, "Discord didn’t accept this modal here. If you’re in a DM, try it in a server.");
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

		var source = ShowcaseSources.Button(demo, ctx.Client);
		if (demo.Kind is ShowcaseKind.ColorPicker)
		{
			await interaction.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource,
				ephemeral ? new DiscordInteractionResponseBuilder().AsEphemeral() : null);
			var (ribbon, gem) = ShowcaseModals.PaletteColors(interaction.Data);
			using var artwork = ShowcasePaletteArtwork.Render(ribbon, gem);
			await interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithV2Components().WithAllowedMentions(Mentions.None)
				.AddFile(ShowcasePaletteArtwork.FileName, artwork).AddComponents(ShowcaseModals.PaletteResult(ribbon, gem), source));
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
		response.AddComponents(source);
		await interaction.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource, response);
		if (!ephemeral && hasPrivateDetails)
			await interaction.CreateFollowupMessageAsync(new DiscordFollowupMessageBuilder().AsEphemeral().WithV2Components().WithAllowedMentions(Mentions.None).AddComponents(cards).AddComponents(source));
	}

	private static Task<DiscordInteractionCallbackResponse> ExplainAsync(InteractionContext ctx, string message)
		=> ctx.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource,
			new DiscordInteractionResponseBuilder().AsEphemeral().WithContent(message));
}
