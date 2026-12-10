import { useEffect, useEffectEvent, useState } from "react";
import { describeActivityError } from "./http";
import type { ActivityJsonFetcher } from "./request-types";
import { emptyPeople, type RegistryMember } from "../admin/test-bots/model";

const preloadTimeoutMs = 2_500;
const searchDebounceMs = 250;

export function useAppChannelMembers(
	endpoint: string,
	enabled: boolean,
	query: string,
	fetchActivityJson: ActivityJsonFetcher,
) {
	// undefined has not loaded yet; null means the server asked us to use search.
	// The panel is keyed by server, so this state never crosses guilds.
	const [directory, setDirectory] = useState<RegistryMember[] | null>();
	const [matches, setMatches] = useState<RegistryMember[]>(emptyPeople);
	const [error, setError] = useState("");

	const preload = useEffectEvent((signal: AbortSignal) =>
		fetchActivityJson<{ members: RegistryMember[] | null }>(
			endpoint + "/member-options",
			{ signal },
		),
	);
	const search = useEffectEvent((term: string, signal: AbortSignal) =>
		fetchActivityJson<RegistryMember[]>(
			endpoint + "/members?" + new URLSearchParams({ q: term }),
			{ signal },
		),
	);

	useEffect(() => {
		if (!enabled || directory !== undefined) return;
		const controller = new AbortController();
		const timeout = window.setTimeout(() => {
			controller.abort();
			setDirectory(null);
		}, preloadTimeoutMs);

		void preload(controller.signal)
			.then(({ members }) => {
				if (!controller.signal.aborted) setDirectory(members);
			})
			.catch(() => {
				if (!controller.signal.aborted) setDirectory(null);
			})
			.finally(() => window.clearTimeout(timeout));

		return () => {
			window.clearTimeout(timeout);
			controller.abort();
		};
	}, [endpoint, enabled, directory]);

	useEffect(() => {
		setMatches(emptyPeople);
		setError("");
		const term = query.trim();
		if (!enabled || directory !== null || !term.replace(/^@+/, "")) return;

		const controller = new AbortController();
		const timer = window.setTimeout(() => {
			void search(term, controller.signal)
				.then((people) => {
					if (!controller.signal.aborted) setMatches(people);
				})
				.catch((cause: unknown) => {
					if (!controller.signal.aborted)
						setError(
							describeActivityError(
								cause,
								"Could not find members.",
							),
						);
				});
		}, searchDebounceMs);

		return () => {
			window.clearTimeout(timer);
			controller.abort();
		};
	}, [endpoint, enabled, directory, query]);

	return {
		members: directory ?? matches,
		error,
		preloading: enabled && directory === undefined,
		localSearch: Array.isArray(directory),
	};
}
