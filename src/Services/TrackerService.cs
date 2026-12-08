// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using AITSYS.Discord.LibraryDevelopmentTracking.Data;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public sealed partial class TrackerService(TrackerDbContext db, GitHubPullRequestClient gitHub, TrackerReadCache cache, ILogger<TrackerService> logger, Config config, TrackerUpdates updates, FeatureMediaStore mediaStore)
{
	private readonly TrackerDbContext _db = db;
	private readonly GitHubPullRequestClient _gitHub = gitHub;
	private readonly TrackerReadCache _cache = cache;
	private readonly ILogger<TrackerService> _logger = logger;
	private readonly Config _config = config;
	private readonly TrackerUpdates _updates = updates;
	private readonly FeatureMediaStore _mediaStore = mediaStore;

	private async Task CommitWriteAsync(IDbContextTransaction transaction, CancellationToken cancellationToken)
	{
		await this._db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
	}

	internal Task InvalidateTrackerAsync()
		=> this._updates.PublishAsync();
}
