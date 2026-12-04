export type TrackerListItem = { id: string; name: string; customId: string; isActive: boolean };

export type AminTracker = {
	id: string;
	name: string;
	databaseId?: string | null;
	dataSourceId: string;
	enabled: boolean;
	isTemplate: boolean;
};

export type FeatureVisibility = {
	id: string;
	revision?: number;
	title: string;
	description: string | null;
	discordReleaseDate: string | null;
	isActive: boolean;
	isPublic: boolean;
	references: FeatureReference[];
	media: FeatureMedia[];
};

export type FeatureReference = {
	kind:
		| "GremlinDocumentationCommit"
		| "DocumentationPullRequest"
		| "Announcement";
	url: string;
};

export type FeatureMedia = { id: string; description: string; contentType: string; sortOrder: number; url: string; isPublic: boolean };

export type ImplementationAudit = {
	eventType: string;
	summary: string;
	previousValue?: string | null;
	newValue?: string | null;
	source: string;
	actorDiscordUserId?: string | null;
	actorName?: string | null;
	actorAvatarUrl?: string | null;
	occurredAt: string;
};

export type StatusCount = { name: string; count: number };

export type LanguageBreakdown = {
	language: string;
	statusCounts: Record<string, number>;
};

export type Library = {
	id: string;
	implementationRevision?: number;
	isLibraryActive?: boolean;
	libraryRoleName?: string | null;
	libraryRevision?: number;
	name: string;
	language: string;
	repositoryUrl?: string | null;
	status: string;
	version?: string | null;
	implementationUrl?: string | null;
	commitUrl?: string | null;
	notes?: string | null;
	manualTracking: boolean;
	releases?: { version: string; url?: string | null; releasedAt: string }[];
	pullRequest?: {
		url: string;
		title?: string | null;
		state: string;
		isDraft: boolean;
		mergedAt?: string | null;
	} | null;
};

export type LibraryEditField =
	| "status"
	| "pullRequestUrl"
	| "version"
	| "releaseUrl"
	| "commitUrl"
	| "notes";

export type TrackerDetails = {
	id: string;
	key: string;
	customId: string;
	title: string;
	publicPageUrl?: string | null;
	description?: string | null;
	icon?: string | null;
	url?: string | null;
	lastEditedAt?: string | null;
	isActive?: boolean;
	statusCounts: StatusCount[];
	languageBreakdown: LanguageBreakdown[];
	libraries: Library[];
	references: FeatureReference[];
	media: FeatureMedia[];
};
