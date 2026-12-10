import {
	activityMediaAttachmentCache,
	getAuthConfig,
	shouldUseDiscordSdk,
	getDiscordSdk,
} from "./session";
import type { MediaViewerItem } from "@discord/embedded-app-sdk";
import { fetchJson } from "./http";

type ActivityMediaViewerUploadResponse = {
	url: string;
};

/**
 * Opens an external link through Discord when embedded, or in a new browser
 * tab during local development.
 */
export async function openActivityLink(url: string) {
	const config = await getAuthConfig();
	if (!shouldUseDiscordSdk(config)) {
		window.open(url, "_blank", "noopener,noreferrer");
		return;
	}

	const discordSdk = await getDiscordSdk(config.appId);
	await discordSdk.commands.openExternalLink({ url });
}

/** Opens Activity media in Discord's native lightbox, with a direct-link fallback outside Discord. */
export async function openActivityMediaViewer(
	items: MediaViewerItem[],
	startingIndex: number,
) {
	const selectedItem = items[startingIndex];
	if (!selectedItem) return { opened: false };

	const config = await getAuthConfig();
	if (!shouldUseDiscordSdk(config)) {
		window.open(selectedItem.url, "_blank", "noopener,noreferrer");
		return { opened: false };
	}

	const discordSdk = await getDiscordSdk(config.appId);
	let result: { opened: boolean };
	try {
		result = await discordSdk.commands.openMediaViewer({
			items,
			starting_index: startingIndex,
		});
	} catch {
		result = { opened: false };
	}

	if (!result.opened)
		await discordSdk.commands.openExternalLink({ url: selectedItem.url });
	return result;
}

/** Uploads one stored tracker item with the current Activity user's token, then opens its Discord CDN URL. */
export async function openTrackedMediaInViewer(
	featureId: string,
	mediaId: string,
	item: MediaViewerItem,
) {
	const config = await getAuthConfig();
	if (config.localDevActive || !shouldUseDiscordSdk(config))
		return openActivityMediaViewer([item], 0);

	const cacheKey = `${featureId}/${mediaId}`;
	let attachment = activityMediaAttachmentCache.get(cacheKey);
	if (!attachment || attachment.expiresAtMs <= Date.now() + 30_000) {
		const response = await fetchJson<ActivityMediaViewerUploadResponse>(
			`/api/v1/activity/trackers/${encodeURIComponent(featureId)}/media/${encodeURIComponent(mediaId)}/discord-attachment`,
			{ method: "POST" },
		);
		const expiresAtMs = getDiscordAttachmentExpiry(response.url);
		attachment = { url: response.url, expiresAtMs };
		if (expiresAtMs > Date.now() + 30_000) {
			for (const [key, value] of activityMediaAttachmentCache)
				if (value.expiresAtMs <= Date.now())
					activityMediaAttachmentCache.delete(key);
			if (activityMediaAttachmentCache.size >= 64)
				activityMediaAttachmentCache.delete(
					activityMediaAttachmentCache.keys().next().value!,
				);
			activityMediaAttachmentCache.set(cacheKey, attachment);
		}
	}

	return openActivityMediaViewer([{ ...item, url: attachment.url }], 0);
}

function getDiscordAttachmentExpiry(url: string) {
	try {
		const expires = new URL(url).searchParams.get("ex");
		return expires ? Number.parseInt(expires, 16) * 1000 : 0;
	} catch {
		return 0;
	}
}

/** Opens Discord's anchored profile popout when the Activity SDK is available. */
export async function openActivityUserPopout(
	userId: string,
	x: number,
	y: number,
) {
	const config = await getAuthConfig();
	if (!shouldUseDiscordSdk(config)) return;
	const discordSdk = await getDiscordSdk(config.appId);
	return discordSdk.commands.openUserPopout({ user_id: userId, x, y });
}

/** Opens Discord's native share-moment dialog for an uploaded Activity image. */
export async function openActivityShareMoment(mediaUrl: string) {
	const config = await getAuthConfig();
	if (!shouldUseDiscordSdk(config)) {
		throw new Error(
			"Chart sharing is only available inside the Discord Activity.",
		);
	}

	const discordSdk = await getDiscordSdk(config.appId);
	await discordSdk.commands.openShareMomentDialog({ mediaUrl });
}

/** Opens Discord's native share dialog with a direct PNG attachment and text. */
export async function openActivityShareContent(
	imageDataUrl: string,
	filename: string,
	content: string,
) {
	const config = await getAuthConfig();
	if (!shouldUseDiscordSdk(config)) {
		throw new Error(
			"Chart sharing is only available inside the Discord Activity.",
		);
	}

	const discordSdk = await getDiscordSdk(config.appId);
	return discordSdk.commands.shareContent({
		content,
		attachments: [
			{
				data: imageDataUrl,
				filename,
				content_type: "image/png",
			},
		],
	});
}

/**
 * Opens Discord's native Activity-link dialog. The custom ID is deliberately
 * stable so recipients launch straight into the same configured tracker.
 */
export async function shareActivityLink(customId: string, message: string) {
	const config = await getAuthConfig();
	if (!shouldUseDiscordSdk(config)) {
		throw new Error("Activity links can only be shared inside Discord.");
	}

	const discordSdk = await getDiscordSdk(config.appId);
	return discordSdk.commands.shareLink({
		message,
		custom_id: customId,
	});
}

/**
 * Sets the activity presence for the Discord client.
 * @param activity The activity object containing presence information.
 */
export async function setActivityPresence(activity: {
	activity: {
		type: number;
		name?: string;
		applicationId?: string;
		details?: string;
		state?: string;
		assets?: {
			large_image?: string;
			large_text?: string;
			small_image?: string;
			small_text?: string;
		};
		emoji?: {
			name?: string;
			id?: string;
		};
	};
}) {
	return;
	const config = await getAuthConfig();
	if (config.localDevActive || !config.activityRequired) {
		throw new Error(
			"Activity presence can only be set inside the Discord Activity.",
		);
	}

	const discordSdk = await getDiscordSdk(config.appId);
	await discordSdk.commands.setActivity(activity);
}
