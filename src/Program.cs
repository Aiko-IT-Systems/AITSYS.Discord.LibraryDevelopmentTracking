// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;

namespace AITSYS.Discord.LibraryDevelopmentTracking;

internal class Program
{
	internal static CancellationTokenSource RestartLock = new();

	static async Task Main(string[] args)
	{
		var designPreview = args.Contains("--design-preview", StringComparer.Ordinal);
		if (designPreview
			&& (!string.Equals(Environment.GetEnvironmentVariable("TRACKER_DESIGN_PREVIEW"), "1", StringComparison.Ordinal)
				|| !string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase)))
			throw new InvalidOperationException("Design preview mode requires TRACKER_DESIGN_PREVIEW=1 and ASPNETCORE_ENVIRONMENT=Development.");

		if (!designPreview && string.Equals(Environment.GetEnvironmentVariable("TRACKER_DESIGN_PREVIEW"), "1", StringComparison.Ordinal))
			throw new InvalidOperationException("TRACKER_DESIGN_PREVIEW=1 requires the --design-preview argument.");

		while (!RestartLock.IsCancellationRequested)
		{
			Config? config;
			try
			{
				var configContent = await File.ReadAllTextAsync("config.json");
				config = Newtonsoft.Json.JsonConvert.DeserializeObject<Config>(configContent) ?? throw new Exception("Failed to load configuration.");
				config.TrackerConfig ??= new();
				config.DesignMode ??= new();
				config.TrackerConfig.DatabaseConnectionString = Environment.GetEnvironmentVariable("TRACKER_DATABASE_CONNECTION_STRING") ?? string.Empty;
				config.TrackerConfig.RedisConnectionString = Environment.GetEnvironmentVariable("TRACKER_REDIS_CONNECTION_STRING") ?? config.TrackerConfig.RedisConnectionString;
				config.TrackerConfig.GitHubToken = Environment.GetEnvironmentVariable("GITHUB_TOKEN") ?? config.TrackerConfig.GitHubToken;
				if (int.TryParse(Environment.GetEnvironmentVariable("GITHUB_POLL_INTERVAL_SECONDS"), out var pollInterval))
					config.TrackerConfig.GitHubPollIntervalSeconds = pollInterval;
				if (designPreview)
				{
					if (!config.DesignMode.Enabled)
						throw new InvalidOperationException("Design preview mode requires design_mode.enabled=true in config.json.");
					if (config.DiscordConfig.EmulatedAppId is null or 0)
						throw new InvalidOperationException("Design preview mode requires discord_config.emulated_app_id.");
					if (string.IsNullOrWhiteSpace(config.DiscordConfig.DiscordToken))
						throw new InvalidOperationException("Design preview mode requires discord_config.discord_token for Discord REST operations.");
					if (string.IsNullOrWhiteSpace(config.DiscordConfig.DiscordClientSecret))
						throw new InvalidOperationException("Design preview mode requires discord_config.discord_client_secret for OAuth.");

					config.DesignMode.IsActive = true;
					config.DiscordConfig.AllowLocalDev = true;
					config.NotionConfig.NotionToken = "LOCAL_DESIGN_PREVIEW_NOTION_DISABLED";
					config.TrackerConfig.GitHubToken = string.Empty;
				}
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Error loading configuration: {ex.Message}");
				return;
			}

#if DEBUG
			DiscordBot bot = new(config, false, designPreview);
#else
			DiscordBot bot = new(config, false, designPreview);
#endif
			if (designPreview)
			{
				await bot.StartDesignPreviewAsync();
				return;
			}

			await bot.StartAsync();
			if (!RestartLock.IsCancellationRequested)
				Console.WriteLine("Restarting bot...");
		}
		Console.WriteLine("Bye!");
	}
}
