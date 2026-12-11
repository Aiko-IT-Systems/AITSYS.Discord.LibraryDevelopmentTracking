// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Net;

using AITSYS.Discord.LibraryDevelopmentTracking.Commands;
using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Handlers;
using AITSYS.Discord.LibraryDevelopmentTracking.Routes;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp;
using DisCatSharp.ApplicationCommands;
using DisCatSharp.Enums;
using DisCatSharp.Interactivity;
using DisCatSharp.Interactivity.Enums;
using DisCatSharp.Interactivity.Extensions;

using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking;

public sealed partial class DiscordBot
{
	internal static Config Configuration { get; private set; }

	internal DiscordClient DiscordClient { get; private set; }

	internal ApplicationCommandsExtension ApplicationCommandsExtension { get; private set; }

	internal InteractivityExtension InteractivityExtension { get; private set; }

	private readonly bool _designPreview;

	internal static CancellationTokenSource Shutdown { get; } = new();
	internal static TimeSpan InteractivityTimeout { get; } = TimeSpan.FromMinutes(5);

	internal static IServiceScopeFactory? TrackerScopeFactory { get; private set; }

	internal WebApplication WebApplication { get; private set; }

	public DiscordBot(Config config, bool useProxy = false, bool designPreview = false)
	{
		ArgumentNullException.ThrowIfNull(config);
		this._designPreview = designPreview;
		Configuration = config;
		var proxy = useProxy ? new WebProxy("127.0.0.1", 8000) : null;
		this.DiscordClient = new DiscordClient(new DiscordConfiguration()
		{
			Token = Configuration.DiscordConfig.DiscordToken,
			TokenType = TokenType.Bot,
			Intents = DiscordIntents.AllUnprivileged | DiscordIntents.GuildMembers,
			Api =
			{
				Channel = ApiChannel.Canary
			},
			Diagnostics =
			{
				UpdateChecks = new()
				{
					Disabled = true
				}
			},
			Gateway =
			{
				AutoReconnect = true,
				ReconnectIndefinitely = true
			},
			Logging =
			{
				MinimumLogLevel = LogLevel.Debug
			},
			Telemetry =
			{
				EnableSentry = false
			},
			Proxy = proxy,
			Cache = { AutoFetchApplicationEmojis = !designPreview && config.DiscordConfig.ShowcaseEnabled },
			HasActivitiesEnabled = true
		});
		this.ApplicationCommandsExtension = this.DiscordClient.UseApplicationCommands(new()
		{
			EnableDefaultHelp = false,
			EnableDefaultUserAppsHelp = true,
			DebugStartup = true,
			CheckAllGuilds = false,
			EnableLocalization = false
		});
		this.InteractivityExtension = this.DiscordClient.UseInteractivity(new()
		{
			PaginationBehaviour = PaginationBehaviour.WrapAround,
			PaginationDeletion = PaginationDeletion.DeleteMessage,
			PollBehaviour = PollBehaviour.DeleteEmojis,
			AckPaginationButtons = true,
			Timeout = InteractivityTimeout
		});
		this.Setup(config);
	}

	public void Setup(Config config)
	{
		if (!this._designPreview)
		{
			this.DiscordClient.GuildAvailable += (client, args) => BotRegistryRoutes.RecordCachedBotsAsync(args.Guild, TrackerScopeFactory,
				config.DiscordConfig, client.Logger, Shutdown.Token);
			var registryGuilds = BotRegistryRoutes.GetRegistryGuilds(config.DiscordConfig);
			this.DiscordClient.GuildAvailable += (client, args) => TestingChannelSync.OnGuildAvailableAsync(TrackerScopeFactory,
				registryGuilds, args.Guild, client.Logger, Shutdown.Token);
			this.DiscordClient.ChannelCreated += (client, args) => TestingChannelSync.OnChannelAsync(client, TrackerScopeFactory,
				registryGuilds, args.Guild, args.Channel, false, Shutdown.Token);
			this.DiscordClient.ChannelUpdated += (client, args) => TestingChannelSync.OnChannelAsync(client, TrackerScopeFactory,
				registryGuilds, args.Guild, args.ChannelAfter, false, Shutdown.Token);
			this.DiscordClient.ChannelDeleted += (client, args) => TestingChannelSync.OnChannelAsync(client, TrackerScopeFactory,
				registryGuilds, args.Guild, args.Channel, true, Shutdown.Token);
			this.DiscordClient.GuildIntegrationDeleted += (client, args) => BotRetirement.OnRemovalAsync(client, TrackerScopeFactory,
				registryGuilds, args.Guild.Id, args.ApplicationId, Shutdown.Token, args.IntegrationId);
			this.DiscordClient.GuildMemberRemoved += (client, args) => args.Member.IsBot
				? BotRetirement.OnRemovalAsync(client, TrackerScopeFactory, registryGuilds, args.Guild.Id, args.Member.Id, Shutdown.Token)
				: Task.CompletedTask;
			this.DiscordClient.MessageCreated += (client, args) => BotJoinInteractions.OnJoinAsync(args.Guild, args.Message,
				registryGuilds, TrackerScopeFactory, client.Logger, Shutdown.Token);
			this.DiscordClient.ComponentInteractionCreated += (client, args) => BotJoinInteractions.OnInteractionAsync(args.Interaction,
				registryGuilds, config.DiscordConfig.DiscordGuild, TrackerScopeFactory, client.Logger, Shutdown.Token);

			this.DiscordClient.InteractionCreated += async (c, a) =>
			{
				if (a.Interaction.Type is InteractionType.ApplicationCommand && a.Interaction.Data.Name is "launch" or "Launch")
					await a.Interaction.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource, new DisCatSharp.Entities.DiscordInteractionResponseBuilder().WithContent("Launch disable override"));
			};
		}
		this.DiscordClient.Ready += async (client, args) =>
		{
			var health = this.WebApplication.Services.GetRequiredService<ActivitySystemHealth>();
			health.ResetMemberCacheReadiness();
			foreach (var guildId in Configuration.DiscordConfig.DiscordGuilds.Prepend(Configuration.DiscordConfig.DiscordGuild).Distinct())
			{
				try
				{
					var guild = client.Guilds[guildId];
					_ = await guild.GetAllMembersAsync(Shutdown.Token);
					health.MarkMemberCacheWarm(guild);
				}
				catch (Exception ex) when (!Shutdown.IsCancellationRequested)
				{
					client.Logger.LogWarning(ex, "Failed to fetch members for guild {GuildId}.", guildId);
				}
			}
		};
		this.DiscordClient.GuildMemberAdded += async (client, args) =>
		{
			var member = args.Member;
			if (member is not { IsBot: true } || TrackerScopeFactory is not { } factory || !BotRegistryRoutes.GetRegistryGuilds(config.DiscordConfig).Contains(args.Guild.Id))
				return;

			await using var scope = factory.CreateAsyncScope();
			var db = scope.ServiceProvider.GetRequiredService<TrackerDbContext>();
			var settings = await GuildRoleSettings.FindAsync(db, args.Guild.Id, Shutdown.Token);
			if (settings is { AutoAssignApplicationRole: true } && ulong.TryParse(settings.ApplicationRoleId, out var appRoleId) && appRoleId != args.Guild.Id
				&& !member.RoleIds.Contains(appRoleId) && args.Guild.GetRole(appRoleId) is { } role
				&& ActivityGuildSettingsRoutes.CanAssignApplicationRole(role))
				await member.GrantRoleAsync(role, "Automatically granting app role to bot member.");
		};
		this.ApplicationCommandsExtension.RegisterGlobalCommands<LibraryTrackingCommands>();
		if (!this._designPreview && config.DiscordConfig.ShowcaseEnabled)
		{
			this.ApplicationCommandsExtension.RegisterGlobalCommands<ShowcaseCommands>();
			this.DiscordClient.ComponentInteractionCreated += (client, args) => ShowcaseMessages.HandleInteractionAsync(client, args.Interaction, config.DiscordConfig, Shutdown.Token);
			this.DiscordClient.ComponentInteractionCreated += (_, args) => ShowcaseSources.HandleInteractionAsync(args.Interaction, config.DiscordConfig, Shutdown.Token);
		}
		this.ApplicationCommandsExtension.RegisterGuildCommands<LibraryHouseKeepingCommands>(1317206872763404478);
		foreach (var guild in config.DiscordConfig.DiscordGuilds)
			this.ApplicationCommandsExtension.RegisterGuildCommands<LibraryHouseKeepingCommands>(guild);
		this.ApplicationCommandsExtension.RegisterEntryPointCommand("View Library Statuses", [InteractionContextType.BotDm, InteractionContextType.Guild, InteractionContextType.PrivateChannel], [ApplicationCommandIntegrationTypes.GuildInstall, ApplicationCommandIntegrationTypes.UserInstall], ApplicationCommandHandlerType.AppHandler);
	}

	public async Task StartAsync()
	{
		if (this._designPreview)
			throw new InvalidOperationException("Design preview mode must use StartDesignPreviewAsync so it cannot connect to Discord.");

		await this.RunServerAsync(Configuration);
#if !DEBUG1
		await this.DiscordClient.ConnectAsync();
#endif
		while (!Shutdown.IsCancellationRequested)
		{
			await Task.Delay(1000);
		}
		await this.WebApplication.StopAsync();
		await this.DiscordClient.DisconnectAsync();
	}

	public async Task StartDesignPreviewAsync()
	{
		if (!this._designPreview)
			throw new InvalidOperationException("StartDesignPreviewAsync is only available in design preview mode.");

		await this.RunServerAsync(Configuration);
		await this.WebApplication.WaitForShutdownAsync();
		await this.WebApplication.StopAsync();
	}
}
