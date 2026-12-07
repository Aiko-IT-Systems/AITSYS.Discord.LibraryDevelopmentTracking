export type RegistryOption = { id: string; name: string };

export type RegistryMember = { id: string; username: string; displayName?: string | null; avatarHash?: string | null; isBot: boolean };

export type MemberDirectory = { members: RegistryMember[]; available: boolean; botGuilds?: Record<string, string[]> };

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
	appChannels?: Record<string, { id: string; name: string; preview?: boolean }[]> | null;
	botGuilds?: Record<string, string[]>;
};

export type Draft = {
	botId: string;
	maintainers: string[];
	purpose: string;
	libraryId: string;
	revision: number | null;
};

export type Confirmation = { draft: Draft; action: "save" | "retire" | "restore" };

export const endpoint = "/api/v1/admin/bots";

export const emptyDraft: Draft = { botId: "", maintainers: [], purpose: "", libraryId: "", revision: null };

export const emptyPeople: RegistryMember[] = [];

export const emptyIds: string[] = [];

export const toDraft = (bot: RegistryBot): Draft => ({
	botId: bot.botId,
	maintainers: bot.maintainerIds,
	purpose: bot.purpose ?? "",
	libraryId: bot.libraryId ?? "",
	revision: bot.revision,
});

export const memberName = (member: RegistryMember) => member.displayName?.trim() || member.username;

export const parseIds = (input: string) => [...new Set(input.trim().split(/[\s,]+/).filter(Boolean))];

export const validId = (id: string) => /^[1-9]\d{0,19}$/.test(id) && BigInt(id) <= 18446744073709551615n;
