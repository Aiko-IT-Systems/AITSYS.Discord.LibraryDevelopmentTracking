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
import { ViewerAvatar } from "../../activity/viewer-avatar";
import {
	registryEndpoint,
	memberName,
	type RosterImport,
	type RosterPreview,
} from "./model";

export function useRegistryImport({
	guildId,
	fetchActivityJson,
	requestGate,
	onError,
	onImported,
}: {
	guildId: string;
	fetchActivityJson: ActivityJsonFetcher;
	requestGate: RegistryRequestGate;
	onError: (cause: unknown, title: string) => void;
	onImported: (guildId: string, result: RosterImport) => Promise<void>;
}) {
	const [readingRoster, setReadingRoster] = useState(false);
	const [preview, setPreview] = useState<RosterPreview | null>(null);
	const [error, setError] = useState("");

	async function previewImport() {
		if (!guildId) return;
		await requestGate.tryRun(async () => {
			setReadingRoster(true);
			setError("");
			try {
				const result = await fetchActivityJson<RosterPreview>(
					registryEndpoint +
						"/import?" +
						new URLSearchParams({ guildId }),
				);
				if (result.guildId === guildId) setPreview(result);
			} catch (cause) {
				onError(cause, "Couldn't load the server's bot roster");
			} finally {
				setReadingRoster(false);
			}
		});
	}

	async function applyImport() {
		if (!preview?.bots.length) return;
		let result: RosterImport | undefined;
		await requestGate.tryRun(async () => {
			setError("");
			try {
				result = await fetchActivityJson<RosterImport>(
					registryEndpoint + "/import",
					{
						method: "POST",
						headers: { "Content-Type": "application/json" },
						body: JSON.stringify({
							guildId: preview.guildId,
							botIds: preview.bots.map((bot) => bot.id),
						}),
					},
				);
				setPreview(null);
			} catch (cause) {
				setError(
					describeActivityError(cause, "Couldn't import the bots."),
				);
			}
		});
		if (result) await onImported(preview.guildId, result);
	}

	return {
		preview,
		error,
		readingRoster,
		previewImport,
		applyImport,
		close() {
			if (!requestGate.isActive()) setPreview(null);
		},
	};
}

export function RegistryImportDialog({
	importer,
	guildName,
	busy,
	onError,
}: {
	importer: ReturnType<typeof useRegistryImport>;
	guildName: string;
	busy: boolean;
	onError: (cause: unknown, title: string) => void;
}) {
	const {
		preview: importPreview,
		error: importError,
		applyImport,
		close,
	} = importer;
	return (
		<Modal
			open={importPreview !== null}
			onClose={close}
			dismissable={!busy}
			size="md"
		>
			<ModalHeader title="Import bots from server" subtitle={guildName} />
			<ModalBody>
				{importPreview && (
					<div className="form-stack">
						{importPreview.bots.length ? (
							<>
								<Text variant="text-sm/normal">
									Only missing bots will be added. Maintainers
									are left blank and existing registrations
									stay untouched.
								</Text>
								<div
									className="test-bot-list"
									role="region"
									aria-label="Bots to import"
									tabIndex={0}
								>
									{importPreview.bots.map((bot) => (
										<div
											className="test-bot-identity"
											key={bot.id}
										>
											<ViewerAvatar
												viewer={bot}
												className="test-bot-avatar"
												onError={onError}
											/>
											<Text
												variant="text-sm/semibold"
												tag="span"
											>
												{memberName(bot)}
											</Text>
										</div>
									))}
								</div>
							</>
						) : (
							<Text variant="text-sm/normal">
								No missing bots found in this server.
							</Text>
						)}
						{importError && (
							<Text
								variant="text-sm/medium"
								color="none"
								tag="p"
								role="alert"
								className="activity-dialog-error"
							>
								{importError}
							</Text>
						)}
					</div>
				)}
			</ModalBody>
			<ModalActionBar
				actions={
					importPreview?.bots.length
						? [
								{
									text: "Cancel",
									variant: "secondary",
									disabled: busy,
									onClick: close,
								},
								{
									text:
										"Import " +
										importPreview.bots.length +
										(importPreview.bots.length === 1
											? " bot"
											: " bots"),
									variant: "primary",
									disabled: busy,
									loading: busy,
									onClick: () => void applyImport(),
								},
							]
						: [
								{
									text: "Okay",
									variant: "secondary",
									onClick: close,
								},
							]
				}
			/>
		</Modal>
	);
}
