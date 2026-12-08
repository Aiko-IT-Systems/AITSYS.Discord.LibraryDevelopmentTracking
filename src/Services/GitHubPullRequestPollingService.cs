// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Npgsql;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Services;

public sealed class GitHubPullRequestPollingService(IServiceScopeFactory scopeFactory, GitHubPullRequestClient gitHub, Config config, ILogger<GitHubPullRequestPollingService> logger) : BackgroundService
{
	private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
	private readonly GitHubPullRequestClient _gitHub = gitHub;
	private readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(Math.Clamp(config.TrackerConfig?.GitHubPollIntervalSeconds ?? TrackerConfig.DefaultGitHubPollIntervalSeconds, 60, 86_400));
	private readonly ILogger<GitHubPullRequestPollingService> _logger = logger;
	private readonly string? _connectionString = config.TrackerConfig?.DatabaseConnectionString;

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		if (!this._gitHub.IsConfigured)
		{
			this._logger.LogWarning("GitHub pull request polling is disabled until GITHUB_TOKEN or tracker_config.github_token is configured.");
			return;
		}

		using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
		while (await timer.WaitForNextTickAsync(stoppingToken))
		{
			try
			{
				// Use a dedicated, unpooled session so disposing it releases the advisory
				// lock even after cancellation. No database transaction spans GitHub I/O.
				var connectionString = new NpgsqlConnectionStringBuilder(this._connectionString) { Pooling = false };
				await using var leadership = new NpgsqlConnection(connectionString.ConnectionString);
				await leadership.OpenAsync(stoppingToken);
				await using var claim = new NpgsqlCommand("SELECT pg_try_advisory_lock(1948352171, 2)", leadership);
				if (await claim.ExecuteScalarAsync(stoppingToken) is not true)
					continue;

				await using var scope = this._scopeFactory.CreateAsyncScope();
				var tracker = scope.ServiceProvider.GetRequiredService<TrackerService>();
				var changed = await tracker.PollOpenPullRequestsAsync(this._pollInterval, stoppingToken);
				if (changed > 0)
					this._logger.LogInformation("GitHub polling updated {PullRequestCount} tracked pull requests.", changed);
			}
			catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
			{
				break;
			}
			catch (Exception ex)
			{
				this._logger.LogError(ex, "GitHub pull request polling iteration failed.");
			}
		}
	}
}
