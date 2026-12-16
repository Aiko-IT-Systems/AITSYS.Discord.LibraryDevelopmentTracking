import { DiscordSDK, Common } from "@discord/embedded-app-sdk";
import { describeActivityError, fetchJson, HttpError } from "./http";

/**
 * Client-side Discord Activity authentication and session helpers.
 *
 * The backend owns authorization, session cookies, and OAuth token refreshes.
 * This module only coordinates the embedded Discord SDK with those backend
 * endpoints and exposes shared authenticated request and external-link helpers.
 */
const OAUTH_SCOPES = ["identify", "guilds"] as const;

let cachedDiscordSdk: DiscordSDK | null = null;

let cachedAuthConfig: Promise<AuthConfigResponse> | null = null;

type AuthProgress = (message: string, value: number) => void;

const activityAuthProgressListeners = new Set<AuthProgress>();

let pendingActivitySession: ReturnType<typeof establishActivitySession> | null =
	null;

export const activityMediaAttachmentCache = new Map<
	string,
	{ url: string; expiresAtMs: number }
>();

let cachedAccessToken: {
	accessToken: string;
	expiresAtMs: number;
} | null = null;

/**
 * Runtime config returned by the backend before the embedded auth flow starts.
 */
export type AuthConfigResponse = {
	appId: string;
	activityRequired: boolean;
	localDevAllowed: boolean;
	localDevActive: boolean;
	designModeActive: boolean;
	previewPendingWork: boolean;
};

/**
 * Snapshot describing why the current viewer is authorized to use the Activity.
 */
export type AuthorizationSnapshot = {
	isAuthorized: boolean;
	viaTeam: boolean;
	viaUserAllowlist: boolean;
	viaGuildAllowlist: boolean;
};

/**
 * Minimal viewer profile attached to an authenticated Activity session.
 */
export type ViewerIdentity = {
	id: string;
	username: string;
	displayName?: string | null;
	avatarHash?: string | null;
	type:
		| "External"
		| "Library Developer"
		| "Bot Developer"
		| "Employee"
		| "Admin";
	libraries?: string[];
};

/**
 * Authenticated session payload returned by the backend.
 */
export type SessionResponse = {
	user: ViewerIdentity;
	authorization: AuthorizationSnapshot;
	localDev: boolean;
	canViewAdmin?: boolean;
	canManageTrackers?: boolean;
	activeGuildId?: string | null;
	activeChannelId?: string | null;
	startingPage?: "trackers" | "test-bots" | "docs";
	hideTrackerTab?: boolean;
};

type AuthExchangeResponse = {
	session: SessionResponse;
	exchangeId?: string | null;
};

type AccessTokenResponse = {
	accessToken: string;
	expiresAt: string;
};

function readInlineAuthConfig(): AuthConfigResponse | null {
	const content = document.querySelector<HTMLMetaElement>(
		'meta[name="tracker-auth-config"]',
	)?.content;
	if (!content) return null;

	try {
		const config = JSON.parse(content) as Partial<AuthConfigResponse> | null;
		if (
			config &&
			typeof config.appId === "string" &&
			/^\d+$/.test(config.appId) &&
			(config.appId !== "0" || config.localDevActive === true) &&
			typeof config.activityRequired === "boolean" &&
			typeof config.localDevAllowed === "boolean" &&
			typeof config.localDevActive === "boolean" &&
			typeof config.designModeActive === "boolean" &&
			typeof config.previewPendingWork === "boolean"
		) {
			return config as AuthConfigResponse;
		}
	} catch {
		// Old or unrendered HTML still uses the config endpoint.
	}
	return null;
}

/**
 * Reuses public bootstrap config from HTML when available. It does not grant
 * access; the same session and token requests still validate the viewer.
 */
export function getAuthConfig() {
	if (!cachedAuthConfig) {
		const inlineConfig = readInlineAuthConfig();
		cachedAuthConfig = inlineConfig
			? Promise.resolve(inlineConfig)
			: fetchJson<AuthConfigResponse>("/api/v1/activity/auth/config").catch((error) => {
				cachedAuthConfig = null;
				throw error;
			});
	}

	return cachedAuthConfig;
}

/**
 * Returns the current authenticated session, or <c>null</c> when the viewer is
 * not signed in yet.
 */
export async function getSession() {
	try {
		return await fetchJson<SessionResponse>(buildSessionUrl(), {
			cache: "no-store",
		});
	} catch (error) {
		if (error instanceof HttpError && error.status === 401) {
			return null;
		}

		throw error;
	}
}

/**
 * Logs out the current Activity session and clears the cached OAuth token.
 */
export async function logout() {
	setCachedAccessToken(null);
	activityMediaAttachmentCache.clear();
	await fetchJson("/api/v1/activity/auth/logout", { method: "POST" });
}

/**
 * Releases Activity orientation locks after the embedded SDK is ready.
 */
export async function enforceOrientation() {
	const discordSdk = await getDiscordSdk((await getAuthConfig()).appId);
	await discordSdk.commands.setOrientationLockState({
		lock_state: Common.OrientationLockStateTypeObject.UNLOCKED,
		picture_in_picture_lock_state:
			Common.OrientationLockStateTypeObject.UNLOCKED,
		grid_lock_state: Common.OrientationLockStateTypeObject.UNLOCKED,
	});
}

export class ActivityReloadRequiredError extends Error {
	constructor(cause: unknown) {
		super("Activity might have been redeployed. Try reloading?", { cause });
		this.name = "ActivityReloadRequiredError";
	}
}

export class ActivityNotVisibleError extends Error {
	constructor(cause: unknown) {
		super("Return to the app to finish signing in.", { cause });
		this.name = "ActivityNotVisibleError";
	}
}

/**
 * Ensures the Activity has a backend session and initializes the Discord SDK
 * when embedded. The local mock-session mode skips OAuth; design mode uses the
 * normal Discord OAuth flow.
 */
export function ensureActivitySession(onProgress: AuthProgress) {
	const updateProgress: AuthProgress = (message, value) =>
		onProgress(message, value);
	activityAuthProgressListeners.add(updateProgress);

	// Strict Mode remounts and session recovery must not send competing SDK commands.
	pendingActivitySession ??= establishActivitySession((message, value) => {
		for (const listener of activityAuthProgressListeners)
			listener(message, value);
	})
		.catch((cause) => {
			// Discord can retain its connection to the client after the backend loses the session.
			if (
				/^already authenticated[.!]?$/i.test(
					describeActivityError(cause, ""),
				)
			)
				throw new ActivityReloadRequiredError(cause);
			throw cause;
		})
		.finally(() => {
			pendingActivitySession = null;
		});

	return pendingActivitySession.finally(() => {
		activityAuthProgressListeners.delete(updateProgress);
	});
}

async function establishActivitySession(onProgress: AuthProgress) {
	const config = await getAuthConfig();
	if (config.localDevActive) {
		if (isEmbeddedLocalPreview()) {
			onProgress("Connecting to Discord Activity SDK.", 20);
			void getDiscordSdk(config.appId).catch((error) => {
				console.warn(
					"Discord Activity SDK could not initialize in local preview.",
					error,
				);
			});
		}
		const session = await getSession();
		if (!session) {
			throw new Error(
				"Local development is enabled, but the backend did not provide a local session.",
			);
		}

		return { config, session };
	}

	onProgress("Waiting for Discord Activity SDK.", 20);
	const [discordSdk, existing] = await Promise.all([
		getDiscordSdk(config.appId),
		getSession(),
	]);
	if (existing) {
		try {
			onProgress("Authenticating Discord client.", 68);
			await authenticateDiscordClient(discordSdk);
			return { config, session: existing };
		} catch (error) {
			if (!(error instanceof HttpError) || error.status !== 401) {
				throw error;
			}

			setCachedAccessToken(null);
			onProgress("Re-establishing Discord authorization.", 58);
		}
	}

	const exchange = await authorizeWithDiscord(config.appId, discordSdk, onProgress);
	// Never reuse a previous session’s token after exchanging a new code.
	setCachedAccessToken(null);

	// Older backends need the session probe. Current ones check the exact new
	// HttpOnly cookie on the token request we already need for SDK auth.
	const session = exchange.exchangeId ? exchange.session : await getSession();
	if (!session) {
		throw new Error(
			"Discord authentication succeeded, but the session cookie was not established.",
		);
	}

	onProgress("Authenticating Discord client.", 90);
	await authenticateDiscordClient(discordSdk, exchange.exchangeId ?? undefined);

	return { config, session };
}

/**
 * Reads a custom Activity link identifier from the Discord SDK, with a query
 * string fallback for local routing and Discord client compatibility.
 */
export async function getIncomingCustomId(config?: AuthConfigResponse) {
	const resolvedConfig = config ?? (await getAuthConfig());
	const fromQuery = new URLSearchParams(window.location.search).get(
		"custom_id",
	);
	if (!shouldUseDiscordSdk(resolvedConfig)) return fromQuery;

	const discordSdk = await getDiscordSdk(resolvedConfig.appId);
	return discordSdk.customId || fromQuery;
}

function buildSessionUrl() {
	const url = new URL(
		"/api/v1/activity/auth/session",
		window.location.origin,
	);
	const instanceId = getActivityInstanceId();
	const guildId = getActivityGuildId();
	const channelId = getActivityChannelId();
	if (instanceId) {
		url.searchParams.set("instance_id", instanceId);
	}

	if (guildId) {
		url.searchParams.set("guild_id", guildId);
	}

	if (channelId) {
		url.searchParams.set("channel_id", channelId);
	}

	return `${url.pathname}${url.search}`;
}

export async function getDiscordSdk(appId: string) {
	if (!cachedDiscordSdk) {
		cachedDiscordSdk = new DiscordSDK(appId);
	}

	await cachedDiscordSdk.ready();
	return cachedDiscordSdk;
}

export function shouldUseDiscordSdk(config: AuthConfigResponse) {
	return (
		config.activityRequired ||
		(config.localDevActive && isEmbeddedLocalPreview())
	);
}

function isEmbeddedLocalPreview() {
	return (
		["localhost", "127.0.0.1"].includes(window.location.hostname) &&
		window.parent !== window
	);
}

async function authorizeWithDiscord(
	appId: string,
	discordSdk: DiscordSDK,
	onProgress?: (message: string, value: number) => void,
) {
	onProgress?.("Authorizing inside Discord.", 45);
	let authorizeResult;
	try {
		authorizeResult = await requestAuthorizationCode(
			appId,
			discordSdk,
			"none",
		);
	} catch (cause) {
		if (cause instanceof ActivityNotVisibleError) throw cause;
		onProgress?.("Discord requested consent.", 52);
		authorizeResult = await requestAuthorizationCode(
			appId,
			discordSdk,
			"consent",
		);
	}

	onProgress?.("Exchanging code with the backend.", 70);
	const instanceId = getActivityInstanceId();
	const guildId = getActivityGuildId();
	const channelId = getActivityChannelId();
	return fetchJson<AuthExchangeResponse>("/api/v1/activity/auth/exchange", {
		method: "POST",
		headers: { "Content-Type": "application/json" },
		body: JSON.stringify({
			code: authorizeResult.code,
			instanceId,
			guildId,
			channelId,
		}),
	});
}

function getActivityInstanceId() {
	return new URLSearchParams(window.location.search).get("instance_id");
}

function getActivityGuildId() {
	return new URLSearchParams(window.location.search).get("guild_id");
}

function getActivityChannelId() {
	return new URLSearchParams(window.location.search).get("channel_id");
}

function setCachedAccessToken(
	accessToken: string | null,
	expiresAt?: string | Date,
) {
	if (!accessToken) {
		cachedAccessToken = null;
		return;
	}

	const expiresAtMs =
		expiresAt instanceof Date
			? expiresAt.getTime()
			: typeof expiresAt === "string"
				? Date.parse(expiresAt)
				: Date.now() + 5 * 60 * 1000;
	cachedAccessToken = {
		accessToken,
		expiresAtMs: Number.isFinite(expiresAtMs)
			? expiresAtMs
			: Date.now() + 5 * 60 * 1000,
	};
}

async function getActivityAccessToken(exchangeId?: string) {
	if (
		!exchangeId && cachedAccessToken &&
		cachedAccessToken.expiresAtMs > Date.now() + 30_000
	) {
		return cachedAccessToken.accessToken;
	}

	const config = await getAuthConfig();
	if (config.localDevActive || !config.activityRequired) {
		throw new Error(
			"Discord access tokens are unavailable outside the Activity.",
		);
	}

	const tokenResponse = await fetchJson<AccessTokenResponse>(
		"/api/v1/activity/auth/token",
		{ method: "POST", cache: "no-store", headers: exchangeId ? { "X-Activity-Exchange": exchangeId } : undefined },
	);
	setCachedAccessToken(tokenResponse.accessToken, tokenResponse.expiresAt);
	return tokenResponse.accessToken;
}

async function authenticateDiscordClient(discordSdk: DiscordSDK, exchangeId?: string) {
	const accessToken = await getActivityAccessToken(exchangeId);
	await discordSdk.commands.authenticate({
		access_token: accessToken,
	});
}

async function requestAuthorizationCode(
	appId: string,
	discordSdk: DiscordSDK,
	prompt: "none" | "consent",
) {
	try {
		return await discordSdk.commands.authorize({
			client_id: appId,
			response_type: "code",
			scope: [...OAUTH_SCOPES],
			// The SDK accepts these supported prompt values, although its published type omits them.
			// @ts-ignore
			prompt,
			state: crypto.randomUUID(),
		});
	} catch (cause) {
		// The SDK rejects with the RPC data object rather than an Error instance.
		if (
			typeof cause === "object" && cause !== null &&
			"code" in cause && cause.code === 4002 &&
			/^Command not available while the app is not visible[.!]?$/i.test(
				describeActivityError(cause, ""),
			)
		) throw new ActivityNotVisibleError(cause);
		throw cause;
	}
}
