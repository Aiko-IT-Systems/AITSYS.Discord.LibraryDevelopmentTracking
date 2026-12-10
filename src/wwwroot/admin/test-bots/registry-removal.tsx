import { useState } from "react";
import {
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	Text,
} from "@discord/mana";
import { describeActivityError } from "../../activity/http";
import type { ActivityJsonFetcher } from "../../activity/request-types";
import type { RegistryRequestGate } from "./use-registry-roster";
import { registryEndpoint } from "./model";

type RemovalTarget = {
	guildId: string;
	guildName: string;
	botId: string;
	botName: string;
	integrationId: string;
};

export function useRegistryRemoval({
	guildId,
	readOnly,
	fetchActivityJson,
	requestGate,
	load,
	onSuccess,
}: {
	guildId: string;
	readOnly: boolean;
	fetchActivityJson: ActivityJsonFetcher;
	requestGate: RegistryRequestGate;
	load: (guildId: string) => Promise<void>;
	onSuccess?: (message: string) => void;
}) {
	const [removal, setRemoval] = useState<RemovalTarget | null>(null);
	const [removalError, setRemovalError] = useState("");

	async function removeIntegration() {
		if (!removal || removal.guildId !== guildId || readOnly) return;
		let refreshGuild = "";
		await requestGate.tryRun(async () => {
			setRemovalError("");
			try {
				const {
					guildId: selected,
					botId,
					integrationId,
					guildName: server,
				} = removal;
				const result = await fetchActivityJson<{
					simulated: boolean;
					retired: boolean;
					channelCleanupIncomplete?: boolean;
				}>(registryEndpoint + "/remove-integration", {
					method: "POST",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify({
						guildId: selected,
						botId,
						integrationId,
					}),
				});
				setRemoval(null);
				refreshGuild = selected;
				onSuccess?.(
					result.simulated
						? "Removal previewed. No Discord changes were made."
						: result.channelCleanupIncomplete
							? "Bot kicked from " +
								server +
								", but channel cleanup was incomplete."
							: result.retired
								? "Bot removed from " + server + " and retired."
								: "Bot removed from " + server + ".",
				);
			} catch (cause) {
				setRemovalError(describeActivityError(cause));
			}
		});
		if (refreshGuild) await load(refreshGuild);
	}

	return {
		removal,
		removalError,
		removeIntegration,
		open(target: RemovalTarget) {
			setRemovalError("");
			setRemoval(target);
		},
		close() {
			if (!requestGate.isActive()) setRemoval(null);
		},
	};
}

export function RegistryRemovalDialog({
	controller,
	guildId,
	readOnly,
	busy,
}: {
	controller: ReturnType<typeof useRegistryRemoval>;
	guildId: string;
	readOnly: boolean;
	busy: boolean;
}) {
	const { removal, removalError, removeIntegration, close } = controller;
	return (
		<Modal
			open={removal !== null}
			onClose={close}
			dismissable={!busy}
			role="alertdialog"
			size="sm"
		>
			<ModalHeader title="Remove bot?" subtitle={removal?.guildName} />
			<ModalBody>
				{removal && (
					<div className="form-stack">
						<Text variant="text-sm/normal">
							Kick {removal.botName} from {removal.guildName} and
							delete channels Discord links to its app? Other
							servers won’t be affected.
						</Text>
						{removalError && (
							<Text
								variant="text-sm/medium"
								color="none"
								tag="p"
								role="alert"
								className="activity-dialog-error"
							>
								{removalError}
							</Text>
						)}
					</div>
				)}
			</ModalBody>
			<ModalActionBar
				actions={[
					{
						text: "Cancel",
						variant: "secondary",
						disabled: busy,
						onClick: close,
					},
					{
						text: "Kick and clean up",
						variant: "critical-primary",
						disabled:
							readOnly || busy || removal?.guildId !== guildId,
						loading: busy,
						onClick: () => void removeIntegration(),
					},
				]}
			/>
		</Modal>
	);
}
