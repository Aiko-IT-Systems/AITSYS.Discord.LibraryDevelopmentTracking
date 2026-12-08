// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp;
using DisCatSharp.ApplicationCommands;
using DisCatSharp.ApplicationCommands.Attributes;
using DisCatSharp.ApplicationCommands.Context;
using DisCatSharp.Entities;
using DisCatSharp.Enums;
using DisCatSharp.Enums.Core;
using DisCatSharp.Exceptions;
using DisCatSharp.Interactivity.Extensions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Commands;

[SlashCommandGroup("library_tracking", "Commands for tracking library development", integrationTypes: [ApplicationCommandIntegrationTypes.GuildInstall, ApplicationCommandIntegrationTypes.UserInstall], allowedContexts: [InteractionContextType.Guild, InteractionContextType.BotDm, InteractionContextType.PrivateChannel])]
public class LibraryTrackingCommands : ApplicationCommandsModule
{
	[SlashCommand("update_status", "Update a feature implementation using a pull request or manual status")]
	public async Task UpdateLibraryStatusAsync(InteractionContext ctx, [Autocomplete(typeof(FeatureTrackingListProvider)), Option("feature", "The feature to update", true)] string featureId, [Option("ephemeral", "Whether to hide the output from public (only you can see it). Defaults to true.")] bool ephemeral = true)
	{
		await ctx.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, ephemeral ? new DiscordInteractionResponseBuilder().AsEphemeral() : null);
		try
		{
			var (hasAccess, allowedLibraries, isAdmin) = await ctx.CheckAccessAsync(DiscordBot.Configuration.DiscordConfig);
			if (!hasAccess)
				return;

			var scopeFactory = DiscordBot.TrackerScopeFactory ?? throw new InvalidOperationException("The tracker database is still starting up.");
			FeatureDetailsDto? feature;
			HashSet<string> allowedNames;
			await using (var scope = scopeFactory.CreateAsyncScope())
			{
				var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
				var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
				var includeUnpublished = ephemeral && (isAdmin || await GuildRoleSettings.CanViewUnpublishedTrackersAsync(db,
					DiscordBot.Configuration.DiscordConfig, ctx.Client, ctx.UserId, null));
				feature = await tracker.GetFeatureAsync(featureId, includeUnpublished);
				allowedNames = (await tracker.ResolveLibrariesAsync(allowedLibraries, allowedLibraries.Keys))
					.Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
			}
			if (feature is null)
			{
				await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("The selected feature is no longer available.")], accentColor: DiscordColor.DarkRed)));
				return;
			}

			var selectableImplementations = feature.Libraries.Where(library => library.IsLibraryActive
				&& (isAdmin || allowedNames.Contains(library.Name, StringComparer.OrdinalIgnoreCase))).ToList();
			if (selectableImplementations.Count is 0)
			{
				await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("You do not have access to any libraries tracked for this feature.")], accentColor: DiscordColor.DarkRed)));
				return;
			}

			var options = selectableImplementations.Select(library => new DiscordStringSelectComponentOption(library.Name, library.Id.ToString())).ToList();
			var selects = options.Chunk(25).Select((chunk, index) => new DiscordStringSelectComponent($"Select a library to update{(options.Count > 25 ? $" (Page {index + 1})" : string.Empty)}", chunk, minOptions: 1, maxOptions: 1)).ToList();
			var rows = selects.Select(select => new DiscordActionRowComponent([select]));
			var description = string.IsNullOrWhiteSpace(feature.Description) ? "" : $"\n{feature.Description}";
			var container = new DiscordContainerComponent([new DiscordTextDisplayComponent($"## {feature.Title}\n{description}\n\n{(isAdmin ? "As staff, you can update every library." : "You can update libraries associated with your roles.")}\n\nPlease select a library."), .. rows], accentColor: DiscordColor.Green);
			var msg = await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(container));
			var interactivity = ctx.Client.GetInteractivity();
			var result = await interactivity.WaitForSelectAsync(msg, x => x.User.Id == ctx.UserId && selects.Any(select => select.CustomId == x.Id), ComponentType.StringSelect);
			if (result.TimedOut)
			{
				await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("You took too long to respond. Please try again.")], accentColor: DiscordColor.Red)));
				return;
			}

			if (!Guid.TryParse(result.Result.Values.FirstOrDefault(), out var implementationId))
				throw new InvalidOperationException("The selected implementation is invalid.");
			var implementation = selectableImplementations.First(item => item.Id == implementationId);
			var modalBuilder = new DiscordInteractionModalBuilder("Update library implementation");
			modalBuilder.AddLabelComponent(new("GitHub pull request", "Add a pull request to track", new DiscordTextInputComponent(TextComponentStyle.Small, "pr_url", "https://github.com/owner/repo/pull/123", null, null, false, null)));
			modalBuilder.AddLabelComponent(new("Released version", "Only enter a version when all tracked PRs are merged", new DiscordTextInputComponent(TextComponentStyle.Small, "version", "e.g. 1.2.3", null, null, false, null)));
			modalBuilder.AddLabelComponent(new("Manual status", "Optional: Not Started, In Progress, In Review, Ready For Release, Released", new DiscordTextInputComponent(TextComponentStyle.Small, "manual_status", "e.g. In Review", null, null, false, null)));
			modalBuilder.AddLabelComponent(new("Commit reference", "Optional GitHub commit URL; disables PR polling for this implementation", new DiscordTextInputComponent(TextComponentStyle.Small, "commit_url", "https://github.com/owner/repo/commit/sha", null, null, false, null)));
			modalBuilder.AddLabelComponent(new("Details", "Additional implementation notes", new DiscordTextInputComponent(TextComponentStyle.Paragraph, "notes", "Notes", null, null, false, implementation.Notes)));
			using var modalCancellation = new CancellationTokenSource();
			var modalWait = interactivity.WaitForModalAsync(modalBuilder.CustomId, modalCancellation.Token);
			try
			{
				await result.Result.Interaction.CreateInteractionModalResponseAsync(modalBuilder);
				await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Currently updating {implementation.Name}. Please complete the form.")], accentColor: DiscordColor.Orange)));
			}
			catch
			{
				await modalCancellation.CancelAsync();
				await modalWait;
				throw;
			}
			modalCancellation.CancelAfter(DiscordBot.InteractivityTimeout);
			var modalResult = await modalWait;
			if (modalResult.TimedOut)
			{
				await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("You took too long to respond. Please try again.")], accentColor: DiscordColor.Red)));
				return;
			}
			if (modalResult.Result.Interaction.User.Id != ctx.UserId || modalResult.Result.Interaction.GuildId != ctx.Interaction.GuildId)
			{
				await ctx.EditResponseAsync(CommandConfirmation.BuildResponse("This form needs to be submitted from the same account and context that opened it.", DiscordColor.Red));
				return;
			}

			await modalResult.Result.Interaction.CreateResponseAsync(InteractionResponseType.DeferredMessageUpdate);

			string? ReadInput(string customId) => modalResult.Result.Interaction.Data.ModalComponents
				.OfType<DiscordLabelComponent>()
				.FirstOrDefault(component => component.Component is DiscordTextInputComponent input && input.CustomId == customId)?.Component is DiscordTextInputComponent textInput
				? textInput.Value?.Trim()
				: null;
			var pullRequestUrl = ReadInput("pr_url");
			var version = ReadInput("version");
			var manualStatusInput = ReadInput("manual_status");
			var commitUrl = ReadInput("commit_url");
			var notes = ReadInput("notes");
			var hasManualUpdate = !string.IsNullOrWhiteSpace(manualStatusInput) || !string.IsNullOrWhiteSpace(commitUrl);
			if (!string.IsNullOrWhiteSpace(pullRequestUrl) && (!string.IsNullOrWhiteSpace(version) || hasManualUpdate))
				throw new ArgumentException("Submit either a pull request, a release version, or a manual update at a time.");

			var hasRelease = !string.IsNullOrWhiteSpace(version);
			var hasPullRequest = !string.IsNullOrWhiteSpace(pullRequestUrl);
			var originalNotes = string.IsNullOrWhiteSpace(implementation.Notes) ? null : implementation.Notes.Trim();
			var proposedNotes = string.IsNullOrWhiteSpace(notes) ? null : notes;
			var changesNotes = !string.Equals(proposedNotes, originalNotes, StringComparison.Ordinal);

			var stateBeforePreview = await ReadImplementationStateAsync(scopeFactory, implementationId);
			if (stateBeforePreview is null || stateBeforePreview.Version != implementation.ImplementationRevision
				|| stateBeforePreview.Status != ParseStatus(implementation.Status)
				|| !string.Equals(stateBeforePreview.Notes, implementation.Notes, StringComparison.Ordinal))
			{
				await ctx.EditResponseAsync(CommandConfirmation.BuildResponse("This implementation changed while the form was open. Run the command again to review the latest version.", DiscordColor.Yellow));
				return;
			}

			var manualStatus = hasManualUpdate
				? string.IsNullOrWhiteSpace(manualStatusInput) ? stateBeforePreview.Status : ParseStatus(manualStatusInput)
				: (ImplementationStatus?)null;
			if (hasRelease && manualStatus is not null and not ImplementationStatus.Released)
				throw new ArgumentException("A release version can only be entered with the Released status in manual mode.");
			if (manualStatus is ImplementationStatus.Released && !hasRelease)
				throw new ArgumentException("Enter a release version when setting the status to Released.");

			List<string> changes = [];
			if (hasPullRequest)
				changes.Add("Track the submitted GitHub pull request.");
			if (manualStatus is not null)
				changes.Add($"Set manual status to **{manualStatus}** and turn off PR polling.");
			if (!string.IsNullOrWhiteSpace(commitUrl))
				changes.Add("Set the submitted commit reference.");
			else if (manualStatus is not null && stateBeforePreview.ReferenceUrl is not null)
				changes.Add("Clear the existing commit reference.");
			if (hasRelease)
				changes.Add($"Record release **{version!.Sanitize()}**.");
			if (changesNotes)
				changes.Add(proposedNotes is null ? "Clear the private implementation note." : "Save the submitted private note.");

			if (changes.Count is 0)
			{
				await ctx.EditResponseAsync(CommandConfirmation.BuildResponse("No changes to save.", DiscordColor.Green));
				return;
			}

			if (!await CommandConfirmation.WaitAsync(ctx.Client, ctx.Interaction,
				$"## Review implementation update\n**{implementation.Name.Sanitize()}** in **{feature.Title.Sanitize()}**\n\n- {string.Join("\n- ", changes)}",
				"Save update", "Saving the implementation update..."))
				return;

			// Compare against the DB, not the cached feature view used to build the menu.
			await using (var scope = scopeFactory.CreateAsyncScope())
			{
				var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
				var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
				var includeUnpublished = ephemeral && (isAdmin || await GuildRoleSettings.CanViewUnpublishedTrackersAsync(db,
					DiscordBot.Configuration.DiscordConfig, ctx.Client, ctx.UserId, null));
				if (!await tracker.IsImplementationVisibleAsync(implementationId, includeUnpublished))
				{
					await ctx.EditResponseAsync(CommandConfirmation.BuildResponse("This tracker is no longer available to you. No changes were made.", DiscordColor.Yellow));
					return;
				}
			}

			var stateAtConfirmation = await ReadImplementationStateAsync(scopeFactory, implementationId);
			if (stateAtConfirmation != stateBeforePreview)
			{
				await ctx.EditResponseAsync(CommandConfirmation.BuildResponse("Someone updated this implementation after the preview. No changes were made. Run the command again.", DiscordColor.Yellow));
				return;
			}

			var actorId = checked((long)ctx.UserId);
			try
			{
				await using var scope = scopeFactory.CreateAsyncScope();
				var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
				var expectedVersion = stateBeforePreview.Version;
				if (hasPullRequest)
					await tracker.AddPullRequestAsync(implementationId, pullRequestUrl!, actorId, ctx.User.Username, "discord-command",
						expectedVersion: expectedVersion, replaceNotes: changesNotes, notes: proposedNotes);
				else if (manualStatus is { } status)
					await tracker.SetManualImplementationAsync(implementationId, status, version, commitUrl, actorId, ctx.User.Username, "discord-command",
						expectedVersion: expectedVersion, replaceNotes: changesNotes, notes: proposedNotes);
				else if (hasRelease)
					await tracker.RecordReleaseAsync(implementationId, version!, null, actorId, ctx.User.Username, "discord-command",
						expectedVersion: expectedVersion, replaceNotes: changesNotes, notes: proposedNotes);
				else if (changesNotes)
					await tracker.UpdateNotesAsync(implementationId, proposedNotes, actorId, ctx.User.Username, "discord-command",
						expectedVersion: expectedVersion);
			}
			catch (DbUpdateException ex) when (DiscordBot.IsTrackerWriteConflict(ex))
			{
				await ctx.EditResponseAsync(CommandConfirmation.BuildResponse("This implementation changed while you were saving. No changes were made. Refresh and try again.", DiscordColor.Yellow));
				return;
			}

			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Updated **{implementation.Name}** in **{feature.Title}**.")], accentColor: DiscordColor.Green)));
		}
		catch (DisCatSharpException)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("Discord could not complete that interaction. Please try again.")], accentColor: DiscordColor.DarkRed)));
		}
		catch (Exception ex)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Could not update the tracker: {ex.Message}")], accentColor: DiscordColor.DarkRed)));
		}
	}

	private sealed record ImplementationState(ImplementationStatus Status, string? Notes, string? ReferenceUrl, uint Version);

	private static async Task<ImplementationState?> ReadImplementationStateAsync(IServiceScopeFactory scopeFactory, Guid implementationId)
	{
		await using var scope = scopeFactory.CreateAsyncScope();
		var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
		return await db.Implementations.AsNoTracking()
			.Where(item => item.Id == implementationId && item.Feature.IsActive && item.Library.IsActive)
			.Select(item => new ImplementationState(item.Status, item.Notes, item.ReferenceUrl, item.Version))
			.SingleOrDefaultAsync();
	}

	private static ImplementationStatus ParseStatus(string status)
		=> status.Trim().ToLowerInvariant() switch
		{
			"not started" => ImplementationStatus.NotStarted,
			"in progress" => ImplementationStatus.InProgress,
			"in review" => ImplementationStatus.InReview,
			"ready for release" => ImplementationStatus.ReadyForRelease,
			"released" => ImplementationStatus.Released,
			_ => throw new ArgumentException("Enter one of: Not Started, In Progress, In Review, Ready For Release, Released.", nameof(status))
		};

	[SlashCommand("get_status", "Get the status of a library across published trackers")]
	public async Task GetLibraryStatusAsync(InteractionContext ctx, [Autocomplete(typeof(DiscordLibraryListProvider)), Option("library", "The library to get the status from", true)] string library, [Option("ephemeral", "Whether to hide the output from public (only you can see it). Defaults to true.")] bool ephemeral = true)
	{
		await ctx.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, ephemeral ? new DiscordInteractionResponseBuilder().AsEphemeral() : null);
		try
		{
			if (!ulong.TryParse(library, out var libraryRoleId))
			{
				await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("The selected library is not valid. Please contact a server administrator.")], accentColor: DiscordColor.DarkRed)));
				return;
			}

			var scopeFactory = DiscordBot.TrackerScopeFactory;
			if (scopeFactory is null)
			{
				await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("The tracker database is still starting up. Please try again shortly.")], accentColor: DiscordColor.DarkRed)));
				return;
			}

			await using var scope = scopeFactory.CreateAsyncScope();
			var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
			var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
			var config = DiscordBot.Configuration.DiscordConfig;
			var guildId = ctx.Guild?.Id is ulong guild && BotRegistryRoutes.GetRegistryGuilds(config).Contains(guild) ? guild : config.DiscordGuild;
			var guildSettings = await GuildRoleSettings.FindAsync(db, guildId);
			var mapping = guildSettings?.LibraryRoles() ?? [];
			if (!mapping.TryGetValue(libraryRoleId, out var libraryName))
			{
				await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithContent("That library role is no longer configured."));
				return;
			}
			var currentNames = (await tracker.ResolveLibrariesAsync(mapping, [libraryRoleId]))
				.Select(item => item.Name).ToArray();
			libraryName = currentNames.FirstOrDefault() ?? libraryName;
			// A channel reply is visible to more than the authorized caller.
			var includeUnpublished = currentNames.Length is not 0 && ephemeral && !ctx.User.IsBot
				&& ctx.GuildId is ulong statusGuildId && statusGuildId == guildId
				&& (guildSettings is { LibraryDevelopersCanViewUnpublished: true } or { BotDevelopersCanViewUnpublished: true })
				&& (ctx.User.IsStaff || ctx.UserId is 856780995629154305
					|| await GuildRoleSettings.CanViewUnpublishedTrackersAsync(db, config, ctx.Client, ctx.UserId, [statusGuildId]));
			var statuses = currentNames.Length is 0 ? [] : await tracker.GetLibraryStatusesAsync(libraryName, includeUnpublished);
			var heading = $"Status for {libraryName.Bold()}".Header2();
			List<string> statusLines = [heading];
			if (statuses.Count is 0)
				statusLines.Add("• Not tracked for this library.");
			var textLength = heading.Length;
			const int maxTextDisplayCharacters = 4000;

			foreach (var feature in statuses)
			{
				var statusLine = $"• {feature.FeatureTitle} — {feature.Status}";

				var remainingCharacters = maxTextDisplayCharacters - textLength - 1;
				if (remainingCharacters <= 0)
					break;

				if (statusLine.Length > remainingCharacters)
				{
					var truncatedLine = statusLine[..Math.Max(0, remainingCharacters - 1)] + "…";
					statusLines.Add(truncatedLine);
					textLength += truncatedLine.Length + 1;
					break;
				}

				statusLines.Add(statusLine);
				textLength += statusLine.Length + 1;
			}

			const string omittedResultsNotice = "-# Additional feature results omitted to fit Discord's message limit.";
			if (statusLines.Count < statuses.Count + 1
				&& textLength + omittedResultsNotice.Length + 1 <= maxTextDisplayCharacters)
				statusLines.Add(omittedResultsNotice);

			var container = new DiscordContainerComponent([new DiscordTextDisplayComponent(string.Join("\n", statusLines))], accentColor: new DiscordColor("#8692FE"));
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(container).WithAllowedMentions(Mentions.None));
		}
		catch (DisCatSharpException)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("Discord oopsie")], accentColor: DiscordColor.DarkRed)));
		}
		catch (Exception ex)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("The tracker could not retrieve statuses right now. Please try again shortly.")], accentColor: DiscordColor.DarkRed)));
			var user = await ctx.Client.GetUserAsync(856780995629154305);
			await user.SendMessageAsync($"The library tracker command failed.\n{ex.Message.BlockCode("cs")}\n{ex.StackTrace?.BlockCode("cs") ?? string.Empty}");
		}
	}

	[SlashCommand("launch_statistics", "View feature statistics in the Activity")]
	public async Task LaunchStatisticsAsync(InteractionContext ctx)
		=> await ctx.CreateResponseAsync(InteractionResponseType.LaunchActivity);

	[SlashCommand("statistics", "Get implementation statistics for a feature"), SlashCommandCooldown(5, 60, CooldownBucketType.Global)]
	public async Task GetStatisticsAsync(InteractionContext ctx, [Autocomplete(typeof(FeatureTrackingListProvider)), Option("feature", "The feature to get statistics for", true)] string featureId)
	{
		await ctx.CreateResponseAsync(InteractionResponseType.DeferredChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral());
		try
		{
			var scopeFactory = DiscordBot.TrackerScopeFactory ?? throw new InvalidOperationException("The tracker database is still starting up.");
			await using var scope = scopeFactory.CreateAsyncScope();
			var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
			var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
			var includeUnpublished = ctx.User.IsStaff || ctx.UserId is 856780995629154305
				|| await GuildRoleSettings.CanViewUnpublishedTrackersAsync(db, DiscordBot.Configuration.DiscordConfig, ctx.Client, ctx.UserId, null);
			var feature = await tracker.GetFeatureAsync(featureId, includeUnpublished);
			if (feature is null)
			{
				await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("Could not find that feature.")], accentColor: DiscordColor.DarkRed)));
				return;
			}
			var lines = feature.StatusCounts.Select(status => $"• {status.Name}: {status.Count}").Prepend($"## {feature.Title}").ToList();
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent(string.Join("\n", lines))])).WithAllowedMentions(Mentions.None));
		}
		catch (DisCatSharpException)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent("Discord oopsie")], accentColor: DiscordColor.DarkRed)));
		}
		catch (Exception ex)
		{
			await ctx.EditResponseAsync(new DiscordWebhookBuilder().WithV2Components().AddComponents(new DiscordContainerComponent([new DiscordTextDisplayComponent($"Could not load feature statistics: {ex.Message}")], accentColor: DiscordColor.DarkRed)));
		}
	}
}
