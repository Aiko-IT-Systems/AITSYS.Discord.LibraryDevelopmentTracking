// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Tracker;

public sealed class TrackerDbContextFactory : IDesignTimeDbContextFactory<TrackerDbContext>
{
	public TrackerDbContext CreateDbContext(string[] args)
	{
		var connectionString = Environment.GetEnvironmentVariable("TRACKER_DATABASE_CONNECTION_STRING")
			?? "Host=localhost;Database=librarytracking;Username=tracker;Password=design-time-only";
		var options = new DbContextOptionsBuilder<TrackerDbContext>().UseNpgsql(connectionString).Options;
		return new TrackerDbContext(options);
	}
}
