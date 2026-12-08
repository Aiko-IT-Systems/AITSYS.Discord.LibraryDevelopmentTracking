// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Globalization;

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

internal static class DiscordSnowflake
{
	internal static string Format(ulong id) => id.ToString(CultureInfo.InvariantCulture);

	// Some older routes accept decimal IDs with leading zeros. Preserve their parsing contract.
	internal static bool TryParse(string? value, out ulong id)
		=> ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id is not 0;

	internal static bool TryParseCanonical(string? value, out ulong id)
		=> TryParse(value, out id) && value == Format(id);
}
