// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Security.Cryptography;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;
using AITSYS.Discord.LibraryDevelopmentTracking.Services;

using Microsoft.AspNetCore.Http;

using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

internal static class ActivityProxyLaunchSmoke
{
	internal static void Verify()
	{
		var key = new Ed25519PrivateKeyParameters(RandomNumberGenerator.GetBytes(32));
		var config = new Config { DiscordConfig = new() { DiscordPublicKey = Convert.ToHexString(key.GeneratePublicKey().GetEncoded()) } };
		var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		const ulong guildId = 987654321098765432;

		(bool Accepted, DiscordProxyLaunch? Launch) VerifyPayload(object payload, bool includeSignature = true)
		{
			var request = new DefaultHttpContext().Request;
			var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
			request.Headers["X-Signature-Timestamp"] = now.ToString();
			request.Headers["X-Discord-Proxy-Payload"] = Convert.ToBase64String(bytes);
			if (includeSignature)
			{
				var signer = new Ed25519Signer();
				signer.Init(true, key);
				signer.BlockUpdate(bytes, 0, bytes.Length);
				request.Headers["X-Signature-Ed25519"] = Convert.ToBase64String(signer.GenerateSignature());
			}

			var accepted = DiscordProxyAuthentication.ValidateProxyRequest(request, config, out _, out var success, out var launch);
			Require(accepted == success, "proxy gate result");
			return (accepted, launch);
		}

		var payload = new { application_id = "123", user_id = "456", channel_id = "789", surface = 1, guild_id = guildId.ToString(), created_at = now, expires_at = now + 60 };
		var result = VerifyPayload(payload);
		Require(result.Accepted && result.Launch is { UserId: 456, ChannelId: 789, GuildId: guildId, Surface: DiscordProxySurface.AppChannel }, "signed App Channel identities");
		Require(result.Launch?.GuildForApplication(123) == guildId && result.Launch?.GuildForApplication(124) is null && result.Launch?.GuildForApplication(null) is null, "application binding");
		Require(VerifyPayload(payload, false) is (false, null), "unsigned data never becomes launch context");
		Require(VerifyPayload(new { payload.application_id, payload.user_id, payload.guild_id, created_at = now, expires_at = now - 1 }) is (false, null), "expired context");
		Require(VerifyPayload(new { payload.application_id, payload.user_id, created_at = now, expires_at = now + 60 }) is (true, { GuildId: null }), "guildless launch");
		Require(VerifyPayload(new { created_at = now, expires_at = now + 60 }) is (true, null), "legacy signed payload without identity fields");
		var activity = VerifyPayload(new { payload.application_id, payload.user_id, surface = 0, created_at = now, expires_at = now + 60 });
		var unknown = VerifyPayload(new { payload.application_id, payload.user_id, surface = 2, created_at = now, expires_at = now + 60 });
		var legacy = VerifyPayload(new { payload.application_id, payload.user_id, created_at = now, expires_at = now + 60 });
		Require(activity is (true, { Surface: DiscordProxySurface.Activity })
			&& unknown is (true, { Surface: null })
			&& legacy is (true, { Surface: null }), "Activity and compatible unknown or missing surfaces");
		var appChannel = ActivityAuthService.BindProxyLaunch(result.Launch, 123, 456);
		var boundActivity = ActivityAuthService.BindProxyLaunch(activity.Launch, 123, 456);
		var sentinel = ActivityAuthService.ApplicationChannelInstanceId;
		Require(ActivityAuthService.ResolveApplicationChannelTarget(appChannel, null, null) is (789, guildId),
			"signed App Channel does not require the legacy instance marker");
		Require(ActivityAuthService.ResolveApplicationChannelTarget(boundActivity, "789", sentinel) is null,
			"signed Activity cannot enter the App Channel branch via the legacy marker");
		Require(ActivityAuthService.ResolveApplicationChannelTarget(ActivityAuthService.BindProxyLaunch(legacy.Launch, 123, 456), "789", sentinel) is (789, null),
			"older proxy payloads keep the legacy App Channel route");
		RequireDenied(() => ActivityAuthService.BindProxyLaunch(result.Launch, 123, 457), "different signed user");
		RequireDenied(() => ActivityAuthService.BindProxyLaunch(result.Launch, 124, 456), "different signed application");
		RequireDenied(() => ActivityAuthService.ResolveApplicationChannelTarget(appChannel, "790", sentinel), "different requested channel");
		RequireDenied(() => ActivityAuthService.ResolveApplicationChannelTarget(appChannel! with { GuildId = null }, "789", sentinel), "missing signed server");
		Console.WriteLine("Passed: signed proxy identities and surfaces bind to the real application, user, and channel with a legacy fallback.");
	}

	private static void RequireDenied(Action action, string scenario)
	{
		try
		{
			action();
		}
		catch (UnauthorizedAccessException)
		{
			return;
		}

		Require(false, scenario);
	}

	private static void Require(bool condition, string scenario)
	{
		if (!condition)
			throw new InvalidOperationException($"Proxy launch smoke failed: {scenario}");
	}
}
