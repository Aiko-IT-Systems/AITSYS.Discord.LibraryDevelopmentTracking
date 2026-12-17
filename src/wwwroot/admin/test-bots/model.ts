export type AppChannelEligibility = "enabled" | "surface-not-supported" | "requires-bot";
export const appChannelEligibilityLabel = (status: AppChannelEligibility) =>
	status === "enabled" ? "App Channels enabled" : status === "surface-not-supported" ? "App Channels not enabled" : "App bot required";

export type RegistryOption = { id: string; name: string };

export type RegistryMember = {
	id: string;
	username: string;
	displayName?: string | null;
	avatarHash?: string | null;
	isBot: boolean;
};

export type MemberDirectory = {
	members: RegistryMember[];
	available: boolean;
	botGuilds?: Record<string, string[]>;
};

export type RegistryBot = {
	botId: string;
	registrationGuildId?: string;
	maintainerIds: string[];
	purpose: string | null;
	libraryId: string | null;
	updatedAt: string;
	retiredAt: string | null;
	lastSeenAt: string | null;
	revision: number;
};

type JoinHint = { botId: string; installerId: string; joinedAt: string };

export type RosterPreview = { guildId: string; bots: RegistryMember[] };

export type RosterImport = { added: number; skipped: number };

export type RegistrySnapshot = {
	guilds: RegistryOption[];
	libraries: RegistryOption[];
	bots: RegistryBot[];
	people?: RegistryMember[];
	suggestions?: JoinHint[];
	recentInstallerHints?: JoinHint[];
	integrationInstallers?: Record<string, string>;
	integrationRemovalTargets?: Record<string, string>;
	importAvailable?: boolean;
	appChannelEligibility?: Record<string, AppChannelEligibility> | null;
	appChannels?: Record<
		string,
		{ id: string; name: string; preview?: boolean }[]
	> | null;
	botGuilds?: Record<string, string[]>;
};

export type RegistryDraft = {
	botId: string;
	maintainers: string[];
	purpose: string;
	libraryId: string;
	revision: number | null;
};

export type RegistryConfirmation = {
	draft: RegistryDraft;
	action: "save" | "retire" | "restore";
};

export const registryEndpoint = "/api/v1/admin/bots";

export const emptyRegistryDraft: RegistryDraft = {
	botId: "",
	maintainers: [],
	purpose: "",
	libraryId: "",
	revision: null,
};

export const emptyPeople: RegistryMember[] = [];

export const emptyIds: string[] = [];

export const toRegistryDraft = (bot: RegistryBot): RegistryDraft => ({
	botId: bot.botId,
	maintainers: bot.maintainerIds,
	purpose: bot.purpose ?? "",
	libraryId: bot.libraryId ?? "",
	revision: bot.revision,
});

export const memberName = (member: RegistryMember) =>
	member.displayName?.trim() || member.username;

export const splitIdList = (input: string) => [
	...new Set(
		input
			.trim()
			.split(/[\s,]+/)
			.filter(Boolean),
	),
];

export const isDiscordSnowflake = (id: string) =>

	/^[1-9]\d{0,19}$/.test(id) && BigInt(id) <= 18446744073709551615n;
