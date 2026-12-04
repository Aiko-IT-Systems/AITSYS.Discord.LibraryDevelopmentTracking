export type ActivityJsonFetcher = <T>(
	input: RequestInfo | URL,
	init?: RequestInit,
) => Promise<T>;

export type TrackerLoader = (
	preserve?: boolean,
	targetCustomId?: string | null,
	background?: boolean,
) => Promise<boolean>;
