import { useRef, useState } from "react";
import type { ActivityJsonFetcher } from "../../activity/request-types";
import { registryEndpoint, type RegistrySnapshot } from "./model";

export type RegistryRequestGate = {
	busy: boolean;
	isActive: () => boolean;
	tryRun: (request: () => Promise<void>) => Promise<void>;
};

export function useRegistryRoster(
	fetchActivityJson: ActivityJsonFetcher,
	onError: (cause: unknown, title: string) => void,
	initialGuildId?: string | null,
) {
	const [snapshot, setSnapshot] = useState<RegistrySnapshot | null>(null);
	const [guildId, setGuildId] = useState("");
	const [busy, setBusy] = useState(false);
	const activeRequest = useRef(false);

	// Serialize roster loads and mutations, including a second click before React renders the disabled button.
	const requestGate: RegistryRequestGate = {
		busy,
		isActive: () => activeRequest.current,
		async tryRun(request) {
			if (activeRequest.current) return;
			activeRequest.current = true;
			setBusy(true);
			try {
				await request();
			} finally {
				activeRequest.current = false;
				setBusy(false);
			}
		},
	};

	async function load(nextGuildId = guildId, onLoaded?: () => void) {
		await requestGate.tryRun(async () => {
			try {
				const url = (id: string) =>
					id
						? registryEndpoint +
							"?" +
							new URLSearchParams({ guildId: id })
						: registryEndpoint;
				const result = await fetchActivityJson<RegistrySnapshot>(
					url(nextGuildId),
				);
				const defaultGuild = result.guilds.find(({ id }) => id === initialGuildId) ?? result.guilds[0];
				const selectedGuildId = nextGuildId || defaultGuild?.id || "";
				const selected =
					!nextGuildId && selectedGuildId
						? await fetchActivityJson<RegistrySnapshot>(url(selectedGuildId))
						: result;
				setSnapshot(selected);
				onLoaded?.();
				setGuildId(selectedGuildId);
			} catch (cause) {
				onError(cause, "Couldn't load the bot registry");
			}
		});
	}

	return { snapshot, setSnapshot, guildId, requestGate, load };
}
