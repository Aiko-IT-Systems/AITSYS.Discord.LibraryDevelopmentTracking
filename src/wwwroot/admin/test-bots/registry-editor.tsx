import { StreamerRedaction, useStreamerMode } from "../../activity/streamer-mode";
import {
	useEffect,
	useEffectEvent,
	useId,
	useMemo,
	useState,
	type Dispatch,
	type ReactNode,
	type SetStateAction,
} from "react";
import {
	Button,
	Checkbox,
	Combobox,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	Text,
	TextInput,
} from "@discord/mana";
import type { ActivityJsonFetcher } from "../../activity/request-types";
import { describeActivityError } from "../../activity/http";
import { MemberPicker, LibraryPicker } from "./pickers";
import {
	emptyPeople,
	isDiscordSnowflake,
	registryEndpoint,
	splitIdList,
	toRegistryDraft,
	type MemberDirectory,
	type RegistryBot,
	type RegistryConfirmation,
	type RegistryDraft,
	type RegistryMember,
	type RegistrySnapshot,
} from "./model";
import type { RegistryRequestGate } from "./use-registry-roster";

export function useRegistryEditor({
	guildId,
	snapshot,
	setSnapshot,
	fetchActivityJson,
	requestGate,
	onSuccess,
}: {
	guildId: string;
	snapshot: RegistrySnapshot | null;
	setSnapshot: Dispatch<SetStateAction<RegistrySnapshot | null>>;
	fetchActivityJson: ActivityJsonFetcher;
	requestGate: RegistryRequestGate;
	onSuccess?: (message: string) => void;
}) {
	const [draft, setDraft] = useState<RegistryDraft | null>(null);
	const [confirmation, setConfirmation] =
		useState<RegistryConfirmation | null>(null);
	const [directory, setDirectory] = useState<MemberDirectory | null>(null);
	const [manualIds, setManualIds] = useState(false);
	const [manualMaintainers, setManualMaintainers] = useState("");
	const [dialogError, setDialogError] = useState("");

	const editing = draft !== null;
	const fetchDirectory = useEffectEvent(
		(server: string, signal: AbortSignal) =>
			fetchActivityJson<MemberDirectory>(
				registryEndpoint +
					"/members?" +
					new URLSearchParams({ guildId: server }),
				{ signal },
			),
	);
	useEffect(() => {
		if (!editing || !guildId) return;
		const controller = new AbortController();
		void fetchDirectory(guildId, controller.signal)
			.then((result) => {
				if (!controller.signal.aborted) setDirectory(result);
			})
			.catch(() => {
				if (!controller.signal.aborted)
					setDirectory({ members: [], available: false });
			});
		return () => controller.abort();
	}, [editing, guildId]);

	const candidates = directory?.members ?? emptyPeople;
	const botCandidates = useMemo(
		() => candidates.filter((person) => person.isBot),
		[candidates],
	);
	const maintainerCandidates = useMemo(() => {
		const members = new Map(
			(snapshot?.people ?? emptyPeople)
				.filter((person) => !person.isBot)
				.filter((person) => draft?.maintainers.includes(person.id))
				.map((person) => [person.id, person]),
		);
		for (const person of candidates)
			if (!person.isBot) members.set(person.id, person);
		return [...members.values()];
	}, [candidates, draft?.maintainers, snapshot?.people]);
	const profiles = useMemo(
		() =>
			new Map(
				[...(snapshot?.people ?? emptyPeople), ...candidates].map(
					(person) => [person.id, person],
				),
			),
		[snapshot?.people, candidates],
	);

	function openEditor(next: RegistryDraft) {
		setDirectory(null);
		setManualIds(false);
		setManualMaintainers(next.maintainers.join(", "));
		setDialogError("");
		setDraft(next);
	}

	function closeEditor() {
		if (requestGate.isActive()) return;
		setDraft(null);
		setConfirmation(null);
		setDirectory(null);
		setDialogError("");
	}

	const cachedGuildIds = (id: string) => [
		...new Set([
			...(snapshot?.botGuilds?.[id] ?? []),
			...(directory?.botGuilds?.[id] ?? []),
			...(botCandidates.some((candidate) => candidate.id === id)
				? [guildId]
				: []),
		]),
	];

	async function saveConfirmedChange() {
		if (!confirmation || !guildId) return;
		const { draft: pending, action } = confirmation;
		await requestGate.tryRun(async () => {
			setDialogError("");
			try {
				const { botProfile, ...updated } = await fetchActivityJson<
					RegistryBot & { botProfile?: RegistryMember | null }
				>(registryEndpoint, {
					method: "POST",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify({
						guildId,
						botId: pending.botId.trim(),
						maintainerIds: pending.maintainers,
						purpose: pending.purpose.trim(),
						libraryId: pending.libraryId || null,
						expectedRevision: pending.revision,
						action,
					}),
				});
				setSnapshot(
					(current) =>
						current && {
							...current,
							people: [
								...profiles.values(),
								...(botProfile && !profiles.has(updated.botId)
									? [botProfile]
									: []),
							].filter(
								(profile) =>
									(current.people ?? emptyPeople).some(
										(person) => person.id === profile.id,
									) ||
									profile.id === updated.botId ||
									updated.maintainerIds.includes(profile.id),
							),
							bots: [
								...current.bots.filter(
									(bot) => bot.botId !== updated.botId,
								),
								updated,
							],
							botGuilds: {
								...current.botGuilds,
								[updated.botId]: cachedGuildIds(updated.botId),
							},
						},
				);
				setDraft(null);
				setConfirmation(null);
				setDirectory(null);
				onSuccess?.(
					action === "restore"
						? "Bot restored."
						: action === "retire"
							? "Bot retired."
							: pending.revision === null
								? "Bot registered."
								: "Bot updated.",
				);
			} catch (cause) {
				setDialogError(
					describeActivityError(
						cause,
						"Couldn't apply the bot change.",
					),
				);
			}
		});
	}

	function closeConfirmation() {
		if (requestGate.isActive()) return;
		if (confirmation?.action !== "save") closeEditor();
		else {
			setConfirmation(null);
			setDialogError("");
		}
	}

	function confirmStatusChange(bot: RegistryBot) {
		setDialogError("");
		setConfirmation({
			draft: toRegistryDraft(bot),
			action: bot.retiredAt ? "restore" : "retire",
		});
	}

	return {
		draft,
		setDraft,
		confirmation,
		setConfirmation,
		directory,
		manualIds,
		setManualIds,
		manualMaintainers,
		setManualMaintainers,
		dialogError,
		profiles,
		botCandidates,
		maintainerCandidates,
		cachedGuildIds,
		openEditor,
		closeEditor,
		closeConfirmation,
		confirmStatusChange,
		saveConfirmedChange,
		clearDirectory: () => setDirectory(null),
	};
}

export function RegistryEditorDialog({
	editor,
	libraries,
	installerId,
	guildName,
	busy,
	presentation,
}: {
	editor: ReturnType<typeof useRegistryEditor>;
	libraries: RegistrySnapshot["libraries"];
	installerId?: string;
	guildName: string;
	busy: boolean;
	presentation: {
		avatar: (id: string, fallback: string) => ReactNode;
		botDisplayName: (id: string) => string;
		libraryName: (id: string | null) => string;
		personLabel: (id: string) => string;
		renderLocations: (id: string) => ReactNode;
		renderMaintainers: (ids: string[]) => ReactNode;
	};
}) {
	const {
		avatar,
		botDisplayName,
		libraryName,
		personLabel,
		renderLocations,
		renderMaintainers,
	} = presentation;
	const maintainerLabelId = useId();
	const {
		draft,
		setDraft,
		confirmation,
		setConfirmation,
		directory,
		manualIds,
		setManualIds,
		manualMaintainers,
		setManualMaintainers,
		dialogError,
		profiles,
		botCandidates,
		maintainerCandidates,
		closeEditor,
		closeConfirmation,
		saveConfirmedChange,
	} = editor;
	const canReview =
		draft &&
		isDiscordSnowflake(draft.botId.trim()) &&
		draft.maintainers.length <= 10 &&
		draft.maintainers.every(isDiscordSnowflake);
	const streamerMode = useStreamerMode();
	const modalTitle = confirmation
		? confirmation.action === "retire"
			? "Retire bot?"
			: confirmation.action === "restore"
				? "Restore bot?"
				: "Confirm bot details"
		: draft?.revision === null
			? "Register a bot"
			: "Edit bot";
	return (
		<Modal
			open={!!(draft || confirmation)}
			onClose={closeEditor}
			dismissable={!busy}
			role={confirmation?.action === "retire" ? "alertdialog" : "dialog"}
			size={confirmation ? "sm" : "md"}
		>
			<ModalHeader title={modalTitle} subtitle={guildName} />
			<ModalBody>
				{confirmation ? (
					<div className="form-stack">
						<div className="test-bot-identity">
							{avatar(
								confirmation.draft.botId.trim(),
								botDisplayName(confirmation.draft.botId.trim()),
							)}
							<Text variant="text-sm/semibold">
								{botDisplayName(
									confirmation.draft.botId.trim(),
								)}
							</Text>
						</div>
						<Text variant="text-sm/normal" color="text-subtle">
							Bot ID: <StreamerRedaction>{confirmation.draft.botId}</StreamerRedaction>
						</Text>
						{confirmation.action === "retire" ? (
							<Text variant="text-sm/normal">
								This hides the bot from the active registry
								without deleting its record or changing Discord.
							</Text>
						) : confirmation.action === "restore" ? (
							<Text variant="text-sm/normal">
								This returns the bot to the active registry and
								keeps its existing details and history.
							</Text>
						) : (
							<>
								{renderMaintainers(
									confirmation.draft.maintainers,
								)}
								<Text variant="text-sm/normal">
									Library:{" "}
									{libraryName(
										confirmation.draft.libraryId || null,
									)}
								</Text>
								{confirmation.draft.purpose.trim() && (
									<Text variant="text-sm/normal">
										Purpose:{" "}
										<StreamerRedaction>{confirmation.draft.purpose.trim()}</StreamerRedaction>
									</Text>
								)}
							</>
						)}
					</div>
				) : (
					draft && (
						<div className="form-stack">
							{draft.revision !== null ? (
								<div className="test-bot-identity">
									{avatar(
										draft.botId,
										botDisplayName(draft.botId),
									)}
									<div>
										<Text variant="text-sm/semibold">
											{botDisplayName(draft.botId)}
										</Text>
										<Text
											variant="text-sm/normal"
											color="text-subtle"
										>
											Bot ID: <StreamerRedaction>{draft.botId}</StreamerRedaction>
										</Text>
									</div>
								</div>
							) : manualIds && streamerMode ? (
								<Text variant="text-sm/normal">Bot ID: <StreamerRedaction>{draft.botId}</StreamerRedaction></Text>
							) : manualIds ? (
								<TextInput
									label="Bot user ID"
									value={draft.botId}
									maxLength={20}
									required
									onChange={(botId) =>
										setDraft({ ...draft, botId })
									}
								/>
							) : (
								<div className="test-bot-picker">
									<Text variant="text-sm/medium" tag="span">
										Bot account
									</Text>
									<MemberPicker
										label="Bot account"
										hideIds={streamerMode}
										members={botCandidates}
										selected={draft.botId}
										onChange={(botId) =>
											setDraft({ ...draft, botId })
										}
									/>
								</div>
							)}
							{draft.botId && renderLocations(draft.botId)}
							{installerId && (
								<div className="test-bot-identity">
									<Text
										variant="text-sm/normal"
										color="text-secondary"
									>
										Discord shows {personLabel(installerId)}{" "}
										added this bot. Check who maintains it
										before saving.
									</Text>
									{isDiscordSnowflake(installerId) &&
										draft.maintainers.length < 10 &&
										!draft.maintainers.includes(
											installerId,
										) && (
											<Button
												text="Use installer"
												size="sm"
												variant="secondary"
												onClick={() => {
													const maintainers = [
														...draft.maintainers,
														installerId,
													];
													setDraft({
														...draft,
														maintainers,
													});
													setManualMaintainers(
														maintainers.join(", "),
													);
												}}
											/>
										)}
								</div>
							)}
							{manualIds ? (
								<TextInput
									label="Maintainer user IDs (optional)"
									value={manualMaintainers}
									placeholder="Separate IDs with commas or spaces"
									onChange={(value) => {
										setManualMaintainers(value);
										setDraft({
											...draft,
											maintainers: splitIdList(value),
										});
									}}
								/>
							) : (
								<div
									className="test-bot-picker test-bot-maintainer-field"
									onKeyDown={(event) => {
										// Mana handles Escape for the listbox; don't also dismiss the editor.
										if (
											event.key === "Escape" &&
											event.defaultPrevented
										)
											event.stopPropagation();
									}}
								>
									<Text
										id={maintainerLabelId}
										variant="text-sm/medium"
										tag="span"
									>
										Maintainers (optional)
									</Text>
									<Combobox
										className="test-bot-maintainer-combobox"
										multiple
										aria-labelledby={maintainerLabelId}
										placeholder="Search by name or username"
										value={draft.maintainers}
										options={[
											...new Set([
												...draft.maintainers,
												...maintainerCandidates.map(
													(person) => person.id,
												),
											]),
										].map((id) => {
											const person = profiles.get(id);
											const name = personLabel(id);
											return {
												value: id,
												label:
													person &&
													name !== person.username
														? name +
															" (@" +
															person.username +
															")"
														: name,
												disabled:
													draft.maintainers.length >=
														10 &&
													!draft.maintainers.includes(
														id,
													),
											};
										})}
										onChange={(value) => {
											if (
												!Array.isArray(value) ||
												value.length > 10
											)
												return;
											setDraft({
												...draft,
												maintainers: value,
											});
											setManualMaintainers(
												value.join(", "),
											);
										}}
									/>
									{draft.maintainers.length >= 10 && (
										<Text
											variant="text-xs/normal"
											color="text-secondary"
										>
											10 maintainers selected
										</Text>
									)}
								</div>
							)}
							{!directory && (
								<Text
									variant="text-sm/normal"
									color="text-subtle"
									role="status"
								>
									Loading member suggestions…
								</Text>
							)}
							{directory && !directory.available && (
								<Text
									variant="text-sm/normal"
									color="text-subtle"
								>
									Member suggestions aren’t available for this
									server. You can enter IDs instead.
								</Text>
							)}
							<Checkbox
								label="Enter Discord IDs manually"
								checked={manualIds}
								onChange={setManualIds}
							/>
							<LibraryPicker
								libraries={libraries}
								selected={draft.libraryId}
								onChange={(libraryId) =>
									setDraft({ ...draft, libraryId })
								}
							/>
							{streamerMode ? (
								<Text variant="text-sm/normal">Purpose: <StreamerRedaction>{draft.purpose}</StreamerRedaction></Text>
							) : (
								<TextInput
									label="Purpose (optional)"
									value={draft.purpose}
									maxLength={500}
									onChange={(purpose) =>
										setDraft({ ...draft, purpose })
									}
								/>
							)}
						</div>
					)
				)}
				{dialogError && (
					<Text
						variant="text-sm/medium"
						color="none"
						tag="p"
						role="alert"
						className="activity-dialog-error"
					>
						{dialogError}
					</Text>
				)}
			</ModalBody>
			<ModalActionBar
				actions={
					confirmation
						? [
								{
									text:
										confirmation.action === "save"
											? "Back"
											: "Cancel",
									variant: "secondary",
									disabled: busy,
									onClick: closeConfirmation,
								},
								{
									text:
										confirmation.action === "retire"
											? "Retire bot"
											: confirmation.action === "restore"
												? "Restore bot"
												: "Save bot",
									variant:
										confirmation.action === "retire"
											? "critical-primary"
											: "primary",
									disabled: busy,
									loading: busy,
									onClick: () => void saveConfirmedChange(),
								},
							]
						: [
								{
									text: "Cancel",
									variant: "secondary",
									onClick: closeEditor,
								},
								{
									text: "Review changes",
									variant: "primary",
									disabled: !canReview,
									onClick: () => {
										if (draft && canReview)
											setConfirmation({
												draft,
												action: "save",
											});
									},
								},
							]
				}
			/>
		</Modal>
	);
}
