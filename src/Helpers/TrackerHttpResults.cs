// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using Microsoft.AspNetCore.Http;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

internal static class TrackerHttpResults
{
	internal static IResult Error(int status, string message) => Results.Json(new { message }, statusCode: status);
}
