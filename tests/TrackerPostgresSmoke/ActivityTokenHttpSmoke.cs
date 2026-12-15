// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Net;
using System.Net.Http.Json;

using AITSYS.Discord.LibraryDevelopmentTracking;
using AITSYS.Discord.LibraryDevelopmentTracking.Contracts;
using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using DisCatSharp;
using DisCatSharp.Entities;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class ActivityTokenHttpSmoke
{
	internal static async Task VerifyAsync(CancellationToken token)
	{
		var builder = WebApplication.CreateBuilder();
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Logging.ClearProviders();
		using var discord = new DiscordClient(new DiscordConfiguration
		{
			Token = "tracker-smoke",
			Diagnostics = { UpdateChecks = new() { Disabled = true } },
			Telemetry = { EnableSentry = false }
		});
		builder.Services.AddSingleton(discord);
		builder.Services.AddSingleton(new Config { DiscordConfig = new() });
		builder.Services.AddSingleton<ActivityAuthService>();
		builder.Services.AddSingleton<ActivitySessionStore>();
		await using var app = builder.Build();
		DiscordBot.MapActivityTokenRoute(app);
		await app.StartAsync(token);

		var store = app.Services.GetRequiredService<ActivitySessionStore>();
		var user = Newtonsoft.Json.JsonConvert.DeserializeObject<DiscordUser>("""{"id":"123456789012345690","username":"fixture"}""")!;
		ActivitySession Session(string value, TimeSpan ttl)
			=> store.CreateSession(user, new(true, false, false, false, true), [],
				new(value, "Bearer", 3600, "unused", "identify", DateTimeOffset.UtcNow.AddHours(1)), ttl);
		var current = Session("current-fixture-token", TimeSpan.FromMinutes(5));
		var previous = Session("previous-fixture-token", TimeSpan.FromMinutes(5));
		var expired = Session("expired-fixture-token", TimeSpan.Zero);
		using var client = new HttpClient(new HttpClientHandler { UseCookies = false }) { BaseAddress = new Uri(app.Urls.Single()) };
		async Task<HttpResponseMessage> RequestAsync(ActivitySession? session, string? exchangeId)
		{
			using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/activity/auth/token");
			if (session is not null)
				request.Headers.Add("Cookie", $"{ActivityAuthService.SessionCookieName}={session.SessionId}");
			if (exchangeId is not null)
				request.Headers.Add("X-Activity-Exchange", exchangeId);
			return await client.SendAsync(request, token);
		}

		foreach (var pair in new (ActivitySession? Cookie, string? ExchangeId)[]
		{
			(previous, current.ExchangeId.ToString()), (null, current.ExchangeId.ToString()),
			(expired, expired.ExchangeId.ToString()), (current, "not-an-exchange-id")
		})
		{
			using var rejected = await RequestAsync(pair.Cookie, pair.ExchangeId);
			if (rejected.StatusCode is not HttpStatusCode.Unauthorized)
				throw new InvalidOperationException($"Expected 401 for a missing, expired or mismatched session cookie; got {(int)rejected.StatusCode}.");
		}

		using var matched = await RequestAsync(current, current.ExchangeId.ToString());
		using var regular = await RequestAsync(previous, null);
		if (!matched.IsSuccessStatusCode || matched.Headers.CacheControl?.NoStore != true
			|| (await matched.Content.ReadFromJsonAsync<AccessTokenResponse>(token))?.AccessToken != current.OAuthToken.AccessToken
			|| !regular.IsSuccessStatusCode
			|| (await regular.Content.ReadFromJsonAsync<AccessTokenResponse>(token))?.AccessToken != previous.OAuthToken.AccessToken)
			throw new InvalidOperationException("The token endpoint must bind the exchange while maintaining normal token refresh behavior.");

		Console.WriteLine("Passed: token requests confirm the new session cookie; normal requests remain compatible.");
	}
}
