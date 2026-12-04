// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Newtonsoft.Json;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Entities;

public class Config
{
	[JsonProperty("discord_config")]
	public DiscordConfig DiscordConfig { get; set; }

	[JsonProperty("notion_config")]
	public NotionConfig NotionConfig { get; set; }

	[JsonProperty("tracker_config")]
	public TrackerConfig TrackerConfig { get; set; } = new();

	[JsonProperty("design_mode")]
	public DesignModeConfig DesignMode { get; set; } = new();
}

public sealed class DesignModeConfig
{
	[JsonProperty("enabled")]
	public bool Enabled { get; set; }

	[JsonProperty("grant_admin")]
	public bool GrantAdmin { get; set; }

	[JsonProperty("preview_pending_work")]
	public bool PreviewPendingWork { get; set; }

	[JsonIgnore]
	public bool IsActive { get; internal set; }
}

public sealed class TrackerConfig
{
	public const int DefaultGitHubPollIntervalSeconds = 3600;

	[JsonIgnore]
	public string DatabaseConnectionString { get; set; } = string.Empty;

	[JsonProperty("redis_connection_string")]
	public string RedisConnectionString { get; set; } = string.Empty;

	[JsonProperty("github_token")]
	public string? GitHubToken { get; set; }

	[JsonProperty("github_poll_interval_seconds")]
	public int GitHubPollIntervalSeconds { get; set; } = DefaultGitHubPollIntervalSeconds;
}

public class DiscordConfig
{
	[JsonProperty("discord_token")]
	public string DiscordToken { get; set; }

	[JsonProperty("discord_guild")]
	public ulong DiscordGuild { get; set; }

	[JsonProperty("discord_guilds")]
	public List<ulong> DiscordGuilds { get; set; }

	[JsonProperty("guild_names")]
	public Dictionary<ulong, string> GuildNames { get; set; } = [];

	[JsonProperty("library_developer_role_id")]
	public ulong LibraryDeveloperRoleId { get; set; }

	[JsonProperty("bot_developer_role_id")]
	public ulong BotDeveloperRoleId { get; set; }

	[JsonProperty("guild_apps_mapping")]
	public Dictionary<ulong, ulong> GuildAppsMapping { get; set; }

	[JsonProperty("library_role_mapping")]
	public Dictionary<ulong, string> LibraryRoleMapping { get; set; }

	[JsonProperty("discord_client_secret")]
	public string DiscordClientSecret { get; set; }

	[JsonProperty("discord_public_key")]
	public string DiscordPublicKey { get; set; }

	[JsonProperty("port")]
	public int Port { get; set; }

	[JsonProperty("public_host")]
	public string PublicHost { get; set; }

	[JsonProperty("emulated_app_id")]
	public ulong? EmulatedAppId { get; set; }

	[JsonProperty("allow_local_dev")]
	public bool AllowLocalDev { get; set; }

	[JsonProperty("enable_whitelist")]
	public bool EnableWhitelist { get; set; }

	[JsonProperty("user_allowlist_only")]
	public bool UserAllowlistOnly { get; set; }

	[JsonProperty("allowed_user_ids")]
	public List<ulong> AllowedUserIds { get; set; } = [];

	[JsonProperty("allowed_guild_ids")]
	public List<ulong> AllowedGuildIds { get; set; } = [];

	[JsonProperty("session_ttl_minutes")]
	public int SessionTtlMinutes { get; set; }
}

public class NotionConfig
{
	[JsonProperty("notion_token")]
	public string NotionToken { get; set; }

	[JsonProperty("notion_api_version")]
	public string NotionApiVersion { get; set; }

	[JsonProperty("implementation_tracking_config")]
	public List<ImplementationTrackingConfig> ImplementationTrackingConfig { get; set; } = [];

	[JsonProperty("disabled_implementation_tracking_config")]
	public List<ImplementationTrackingConfig> DisabledImplementationTrackingConfig { get; set; } = [];

	[JsonProperty("notion_template_page_id")]
	public string NotionTemplatePageId { get; set; }

	[JsonProperty("notion_parent_page_id")]
	public string NotionParentPageId { get; set; }
}

public class ImplementationTrackingConfig
{
	[JsonProperty("name")]
	public string Name { get; set; }

	[JsonProperty("page_id")]
	public string PageId { get; set; }

	[JsonProperty("database_id")]
	public string DatabaseId { get; set; }

	[JsonProperty("data_source_id")]
	public string DataSourceId { get; set; }
}
