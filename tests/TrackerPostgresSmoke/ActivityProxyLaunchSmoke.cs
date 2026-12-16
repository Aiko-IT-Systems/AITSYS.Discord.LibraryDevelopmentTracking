// Copyright (C) 2025 Lala Sabathil <aiko@aitsys.dev>
// Licensed under the AGPL-3.0-or-later
// See <https://www.gnu.org/licenses/> for details.

using System.Security.Cryptography;
using System.Text.Json;

using AITSYS.Discord.LibraryDevelopmentTracking.Entities;
using AITSYS.Discord.LibraryDevelopmentTracking.Helpers;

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

		var payload = new { application_id = "123", user_id = "456", channel_id = "789", guild_id = guildId.ToString(), created_at = now, expires_at = now + 60 };
		var result = VerifyPayload(payload);
		Require(result.Accepted && result.Launch is { UserId: 456, ChannelId: 789, GuildId: guildId }, "signed identities");
		Require(result.Launch?.GuildForApplication(123) == guildId && result.Launch?.GuildForApplication(124) is null && result.Launch?.GuildForApplication(null) is null, "application binding");
		Require(VerifyPayload(payload, false) is (false, null), "unsigned data never becomes launch context");
		Require(VerifyPayload(new { payload.application_id, payload.user_id, payload.guild_id, created_at = now, expires_at = now - 1 }) is (false, null), "expired context");
		Require(VerifyPayload(new { payload.application_id, payload.user_id, created_at = now, expires_at = now + 60 }) is (true, { GuildId: null }), "guildless launch");
		Require(VerifyPayload(new { created_at = now, expires_at = now + 60 }) is (true, null), "legacy signed payload without identity fields");
		Console.WriteLine("Passed: only valid, matching signed proxy context supplies a startup guild.");
	}

	private static void Require(bool condition, string scenario)
	{
		if (!condition)
			throw new InvalidOperationException($"Proxy launch smoke failed: {scenario}");
	}
}
