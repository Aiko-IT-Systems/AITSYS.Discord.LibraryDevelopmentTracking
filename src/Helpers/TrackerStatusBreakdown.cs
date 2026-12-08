// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

namespace AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

internal sealed class TrackerStatusBreakdown
{
	private readonly Dictionary<string, int> _totals = [with(StringComparer.Ordinal)];
	private readonly Dictionary<string, Dictionary<string, int>> _byLanguage = [with(StringComparer.OrdinalIgnoreCase)];

	internal static TrackerStatusBreakdown Count(IEnumerable<(string Language, string Status)> libraries)
	{
		var result = new TrackerStatusBreakdown();
		foreach (var (language, status) in libraries)
		{
			result._totals[status] = result._totals.GetValueOrDefault(status) + 1;
			if (!result._byLanguage.TryGetValue(language, out var counts))
				result._byLanguage[language] = counts = [with(StringComparer.Ordinal)];
			counts[status] = counts.GetValueOrDefault(status) + 1;
		}
		return result;
	}

	internal int Total(string status) => this._totals.GetValueOrDefault(status);

	internal IEnumerable<(string Language, IReadOnlyDictionary<string, int> Counts)> Languages(IReadOnlyList<string> statuses)
		=> this._byLanguage.OrderBy(language => language.Key, StringComparer.OrdinalIgnoreCase)
			.Select(language => (language.Key, (IReadOnlyDictionary<string, int>)statuses
				.ToDictionary(status => status, status => language.Value.GetValueOrDefault(status), StringComparer.Ordinal)));
}
