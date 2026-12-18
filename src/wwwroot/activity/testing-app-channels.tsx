import { StreamerRedaction } from "./streamer-mode";
import {
	type ReactNode,
	useEffect,
	useEffectEvent,
	useMemo,
	useState,
} from "react";
import {
	Button,
	Card,
	Combobox,
	ChevronDownIcon,
	ChevronUpIcon,
	HashmarkIcon,
	LinkExternalSmallIcon,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	PencilIcon,
	PlusIcon,
	RefreshIcon,
	Select,
	Text,
	TextInput,
	TrashIcon,
} from "@discord/mana";
import {
	ActivitySectionHeading,
	ActivitySectionStatus,
} from "./activity-heading";
import { CapacityNotice } from "./capacity-notice";
import { useAppChannelMembers } from "./use-app-channel-members";
import { ActionTooltipButton } from "../action-tooltip-button";
import { ViewerAvatar } from "./viewer-avatar";
import { openActivityLink } from "./discord-actions";
import { describeActivityError } from "./http";
import type { ActivityJsonFetcher } from "./request-types";
import { memberName, type RegistryMember } from "../admin/test-bots/model";

type Server = { id: string; name: string; allowAppChannelCreation?: boolean };
type Bot = { id: string; name: string; avatarHash?: string | null };
type SlotCapacity = { limit: number; remaining: number };
type CategoryMoveChoice = { id: string; accessDiffers: boolean; canKeepAccess: boolean; canUseCategoryAccess: boolean };
type Channel = {
	id: string;
	name: string;
	appId?: string | null;
	parentId?: string | null;
	isPrivate: boolean;
	childSlots?: SlotCapacity | null;
	guestIds: string[];
	guestMembers?: RegistryMember[];
	visibilityLocked?: boolean;
	preservesCustomAccess?: boolean;
	editable: boolean;
	deletable?: boolean;
	protected?: boolean;
	canAddChannel?: boolean;
	canMove?: boolean;
	moveCategories?: CategoryMoveChoice[];
	isCategory: boolean;
	revision: string;
};
type Snapshot = {
	apps: Bot[];
	channels: Channel[];
	allowCategories: boolean;
	canCreate: boolean;
	managementEnabled?: boolean;
	serverChannels?: SlotCapacity | null;
	serverCategories?: SlotCapacity | null;
	defaultCategory?: SlotCapacity | null;
	defaultCategoryId?: string | null;
	defaultCategoryRevision?: string | null;
};
type AppChannelDraft = {
	category: boolean;
	name: string;
	appIds: string[];
	private: boolean;
	guests: string[];
	target?: Channel;
	parent?: Channel;
};

function organizeChannels(snapshot: Snapshot | null) {
	const channels = snapshot?.channels ?? [];
	const categories = channels.filter((channel) => channel.isCategory);
	const categoryIds = new Set(categories.map((category) => category.id));
	const standaloneChannels: Channel[] = [];
	const childrenByParent = new Map<string, Channel[]>();

	for (const channel of channels) {
		const parentId = channel.parentId;
		if (parentId) {
			const children = childrenByParent.get(parentId);
			if (children) children.push(channel);
			else childrenByParent.set(parentId, [channel]);
		}

		// Channels in the default or an unmanaged category still appear on their own.
		if (!channel.isCategory && (!parentId || !categoryIds.has(parentId)))
			standaloneChannels.push(channel);
	}

	return {
		categories,
		standaloneChannels,
		childrenByParent,
		botsById: new Map(snapshot?.apps.map((bot) => [bot.id, bot])),
	};
}

function ChannelField({
	label,
	children,
}: {
	label: string;
	children: ReactNode;
}) {
	return (
		<div className="mana-field">
			<div aria-hidden="true" className="mana-field-label-container">
				<Text className="mana-field-label" variant="text-md/medium">
					{label}
				</Text>
			</div>
			{children}
		</div>
	);
}

export function TestingAppChannels({
	servers,
	initialGuildId,
	fetchActivityJson,
	onError,
	onSuccess,
}: {
	servers: Server[];
	initialGuildId?: string | null;
	fetchActivityJson: ActivityJsonFetcher;
	onError: (cause: unknown, title: string) => void;
	onSuccess: (message: string) => void;
}) {
	const [selection, setSelection] = useState("");
	const server =
		servers.find(({ id }) => id === selection) ??
		servers.find(({ id }) => id === initialGuildId) ??
		servers.find((item) => item.allowAppChannelCreation) ??
		servers[0];
	if (!server) return null;
	return (
		<ChannelManager
			key={server.id}
			server={server}
			servers={servers}
			selectServer={setSelection}
			fetchActivityJson={fetchActivityJson}
			onError={onError}
			onSuccess={onSuccess}
		/>
	);
}

function ChannelManager({
	server,
	servers,
	selectServer,
	fetchActivityJson,
	onError,
	onSuccess,
}: {
	server: Server;
	servers: Server[];
	selectServer: (id: string) => void;
	fetchActivityJson: ActivityJsonFetcher;
	onError: (cause: unknown, title: string) => void;
	onSuccess: (message: string) => void;
}) {
	const endpoint =
		"/api/v1/activity/testing/app-channels/" +
		encodeURIComponent(server.id);
	const [snapshot, setSnapshot] = useState<Snapshot | null>(null);
	const { categories, standaloneChannels, childrenByParent, botsById } =
		useMemo(() => organizeChannels(snapshot), [snapshot]);
	const [draft, setDraft] = useState<AppChannelDraft | null>(null);
	const [confirmMove, setConfirmMove] = useState(false);
	const [destinationId, setDestinationId] = useState("");
	const [deleting, setDeleting] = useState<Channel | null>(null);
	const [expanded, setExpanded] = useState<ReadonlySet<string>>(
		() => new Set(),
	);
	const [busy, setBusy] = useState(false);
	const [reload, setReload] = useState(0);
	const [refreshing, setRefreshing] = useState(true);
	const [loadError, setLoadError] = useState("");
	const [error, setError] = useState("");
	const [guestQuery, setGuestQuery] = useState("");
	const [guestPeople, setGuestPeople] = useState<
		Record<string, RegistryMember>
	>({});
	const {
		members: guestMatches,
		error: guestError,
		preloading: preloadingGuests,
		localSearch,
	} = useAppChannelMembers(
		endpoint,
		draft?.private === true,
		guestQuery,
		fetchActivityJson,
	);

	const guestMatchesById = useMemo(
		() => new Map(guestMatches.map((member) => [member.id, member])),
		[guestMatches],
	);

	const requestChannels = useEffectEvent((signal: AbortSignal) =>
		fetchActivityJson<Snapshot>(endpoint, { signal }),
	);
	useEffect(() => {
		const controller = new AbortController();
		setRefreshing(true);
		setLoadError("");
		void requestChannels(controller.signal)
			.then(
				(data) => {
					if (!controller.signal.aborted) {
						setSnapshot(data);
						setLoadError("");
					}
				},
				(cause: unknown) => {
					if (!controller.signal.aborted)
						setLoadError(
							describeActivityError(
								cause,
								"Could not load app channels.",
							),
						);
				},
			)
			.finally(() => {
				if (!controller.signal.aborted) setRefreshing(false);
			});
		return () => controller.abort();
	}, [endpoint, reload]);

	const name = draft?.name.trim() ?? "";
	const validName =
		name.length >= 2 &&
		name.length <= 80 &&
		(draft?.category || /^[a-z0-9][a-z0-9-]*$/.test(name));
	const renaming =
		!!draft?.target && !draft.category && name !== draft.target.name;
	const accessChanged =
		!!draft?.target &&
		(draft.private !== draft.target.isPrivate ||
			(draft.private &&
				(draft.guests.length !== draft.target.guestIds.length ||
					draft.guests.some(
						(id) => !draft.target!.guestIds.includes(id),
					))));
	const serverFull = snapshot?.serverChannels?.remaining === 0;
	const categoriesFull = snapshot?.serverCategories?.remaining === 0;
	const defaultFull = snapshot?.defaultCategory?.remaining === 0;
	const hasEligibleBot = !!snapshot?.apps.length;
	const creationBlocked =
		!hasEligibleBot ||
		serverFull ||
		(draft?.category
			? categoriesFull
			: draft?.parent
				? snapshot?.channels.find(({ id }) => id === draft.parent?.id)
						?.childSlots?.remaining === 0
				: defaultFull);
	const valid =
		draft &&
		(draft.target
			? (!renaming || validName) && (renaming || accessChanged)
			: !creationBlocked &&
				validName &&
				(draft.category || draft.appIds.length > 0));
	const newDraft = (category: boolean, parent?: Channel) => {
		setError("");
		setDestinationId("");
		setConfirmMove(false);
		setGuestQuery("");
		setGuestPeople({});
		setDraft({
			category,
			name: "",
			appIds: [],
			private: !parent,
			guests: [],
			parent,
		});
	};
	const edit = (channel: Channel) => {
		setError("");
		setDestinationId("");
		setConfirmMove(false);
		setGuestQuery("");
		setGuestPeople(
			Object.fromEntries(
				(channel.guestMembers ?? []).map((member) => [
					member.id,
					member,
				]),
			),
		);
		setDraft({
			target: channel,
			category: channel.isCategory,
			name: channel.name,
			appIds: [],
			private: channel.isPrivate,
			guests: channel.guestIds,
		});
	};
	async function save() {
		if (!draft || !valid || busy) return;
		setBusy(true);
		setError("");
		try {
			await fetchActivityJson(endpoint, {
				method: "POST",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify({
					name: draft.target && !renaming ? undefined : name,
					appIds: draft.appIds,
					private: draft.private,
					guestIds: draft.private ? draft.guests : [],
					renameOnly: renaming && !accessChanged,
					category: draft.category,
					channelId: draft.target?.id,
					revision: draft.target?.revision,
					targetCategoryId: draft.parent?.id,
					categoryRevision: draft.parent?.revision,
				}),
			});
			onSuccess(
				draft.target
					? renaming
						? "App channel updated."
						: "Access updated."
					: draft.category
						? "Category created. Use its plus button to add channels."
						: "App channel created.",
			);
			if (draft.parent)
				setExpanded(
					(previous) => new Set([...previous, draft.parent!.id]),
				);
			setGuestQuery("");
			setDraft(null);
		} catch (cause) {
			setError(
				describeActivityError(
					cause,
					"Could not save this app channel.",
				),
			);
		} finally {
			setReload((value) => value + 1);
			setBusy(false);
		}
	}

	const moveOptions = (channel: Channel) => {
		const choices = new Map(channel.moveCategories?.map((choice) => [choice.id, choice]));
		const options = categories.flatMap(({ id, name, revision, childSlots }) => {
			const choice = choices.get(id);
			return choice && childSlots?.remaining !== 0 ? [{ ...choice, value: id, label: name, revision }] : [];
		});
		if (snapshot?.defaultCategoryId && snapshot.defaultCategoryRevision
			&& snapshot.defaultCategoryId !== channel.parentId && !defaultFull)
			options.unshift({ id: snapshot.defaultCategoryId, value: snapshot.defaultCategoryId, label: "Default app category",
				revision: snapshot.defaultCategoryRevision, accessDiffers: false, canKeepAccess: true, canUseCategoryAccess: false });
		return options;
	};
	const destinations = draft?.target?.canMove ? moveOptions(draft.target) : [];
	const destination = destinations.find(({ value }) => value === destinationId);
	async function moveChannel(useCategoryAccess: boolean) {
		const target = draft?.target;
		if (!target || !destination || busy || !(useCategoryAccess ? destination.canUseCategoryAccess : destination.canKeepAccess)) return;
		setBusy(true);
		setError("");
		try {
			await fetchActivityJson(endpoint, {
				method: "POST",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify({
					moveOnly: true,
					useCategoryAccess,
					channelId: target.id,
					revision: target.revision,
					targetCategoryId: destination.value,
					categoryRevision: destination.revision,
				}),
			});
			onSuccess("App channel moved.");
			setExpanded((previous) => new Set([...previous, destination.value]));
			setConfirmMove(false);
			setDraft(null);
		} catch (cause) {
			setError(describeActivityError(cause, "Could not move this app channel."));
		} finally {
			setReload((value) => value + 1);
			setBusy(false);
		}
	}
	async function removeChannel() {
		if (!deleting || busy) return;
		setBusy(true);
		setError("");
		try {
			await fetchActivityJson(endpoint, {
				method: "POST",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify({
					delete: true,
					channelId: deleting.id,
					revision: deleting.revision,
				}),
			});
			onSuccess(
				deleting.isCategory
					? "Category and its app channels deleted."
					: "App channel deleted.",
			);
			setDeleting(null);
		} catch (cause) {
			setError(
				describeActivityError(cause, "Could not delete this channel."),
			);
		} finally {
			setReload((value) => value + 1);
			setBusy(false);
		}
	}
	const deleteChildren = deleting?.isCategory
		? (childrenByParent.get(deleting.id) ?? [])
		: [];

	const actions = (channel: Channel) => (
		<div className="testing-channel-actions">
			{!channel.protected && channel.canAddChannel && (
				<ActionTooltipButton
					tooltip={
						serverFull
							? "The server is out of channel slots"
							: channel.childSlots?.remaining === 0
								? "This app category is full"
								: "Add app channel"
					}
					aria-label={`Add app channel to ${channel.name}`}
					icon={PlusIcon}
					variant="secondary"
					size="sm"
					disabled={
						!hasEligibleBot ||
						serverFull ||
						channel.childSlots?.remaining === 0
					}
					onClick={() => newDraft(false, channel)}
				/>
			)}
			{!channel.isCategory && (
				<ActionTooltipButton
					tooltip="Open channel"
					aria-label={`Open channel ${channel.name}`}
					icon={LinkExternalSmallIcon}
					variant="secondary"
					size="sm"
					onClick={() =>
						void openActivityLink(
							"https://discord.com/channels/" +
								server.id +
								"/" +
								channel.id,
						)
					}
				/>
			)}
			{!channel.protected &&
				(channel.editable || channel.canMove || snapshot?.managementEnabled === false) && (
					<ActionTooltipButton
						tooltip={
							snapshot?.managementEnabled === false
								? "Editing is turned off for this server"
								: channel.isCategory
									? "Edit access"
									: "Edit app channel"
						}
						disabled={snapshot?.managementEnabled === false}
						aria-label={`${channel.isCategory ? "Edit access for" : "Edit app channel"} ${channel.name}`}
						icon={PencilIcon}
						variant="secondary"
						size="sm"
						onClick={() => edit(channel)}
					/>
				)}
			{!channel.protected &&
				(channel.deletable ||
					snapshot?.managementEnabled === false) && (
					<ActionTooltipButton
						tooltip={
							snapshot?.managementEnabled === false
								? "Deletion is turned off for this server"
								: "Delete"
						}
						disabled={snapshot?.managementEnabled === false}
						aria-label={`Delete ${channel.name}`}
						icon={TrashIcon}
						variant="critical-primary"
						size="sm"
						onClick={() => {
							setError("");
							setDeleting(channel);
						}}
					/>
				)}
		</div>
	);

	const channelRow = (channel: Channel, nested = false) => {
		const app = channel.appId ? botsById.get(channel.appId) : undefined;
		const botName = app?.name ?? channel.appId ?? "";
		return (
			<div
				key={channel.id}
				className={
					nested
						? "activity-list-item testing-channel-row testing-channel-child"
						: "activity-list-item testing-channel-row"
				}
			>
				<div className="testing-identity">
					<HashmarkIcon size={20} aria-hidden="true" />
					<div className="testing-record-details">
						<div className="test-bot-counts">
							<Text variant="text-sm/semibold">
								{channel.name}
							</Text>
							<span className="testing-status">
								{channel.isPrivate ? "Private" : "Public"}
							</span>
							{!channel.parentId && <span className="testing-status">No category</span>}
							{channel.protected && (
								<span className="testing-status">
									Protected
								</span>
							)}
						</div>
						{channel.appId && (
							<div className="testing-identity testing-channel-bot">
								<ViewerAvatar
									viewer={{
										id: channel.appId,
										username: botName,
										avatarHash: app?.avatarHash,
									}}
									className="test-bot-avatar"
									onError={onError}
								/>
								<Text
									variant="text-sm/normal"
									color="text-secondary"
								>
									{botName}
								</Text>
							</div>
						)}
					</div>
				</div>
				{actions(channel)}
			</div>
		);
	};

	const readOnly = snapshot?.managementEnabled === false;
	if (readOnly && !snapshot?.channels.length && servers.length === 1)
		return null;
	return (
		<Card padding={16}>
			<div className="form-stack">
				<ActivitySectionHeading
					className="testing-app-channel-section"
					title="App channels"
					description={
						readOnly
							? "Open app channels for your registered bots."
							: "Open and manage app channels for your registered bots."
					}
					actions={
						<>
							<div className="activity-server-controls">
								<Select<string>
									label="Server for app channels"
									fullWidth
									value={server.id}
									disabled={busy || !!draft || !!deleting}
									options={servers.map(({ id, name }) => ({
										value: id,
										label: name,
									}))}
									onChange={selectServer}
								/>
								<ActionTooltipButton
									aria-label="Refresh app channels"
									tooltip="Refresh app channels"
									icon={RefreshIcon}
									variant="secondary"
									size="sm"
									loading={refreshing}
									aria-busy={refreshing}
									disabled={
										refreshing ||
										busy ||
										!!draft ||
										!!deleting
									}
									onClick={() =>
										setReload((value) => value + 1)
									}
								/>
							</div>
							<div className="activity-section-buttons">
								{snapshot?.allowCategories && (
									<Button
										text="Create category"
										variant="secondary"
										size="sm"
										disabled={
											!hasEligibleBot ||
											serverFull ||
											categoriesFull
										}
										onClick={() => newDraft(true)}
									/>
								)}
								{snapshot && !readOnly && (
									<Button
										text="Create app channel"
										variant="primary"
										size="sm"
										disabled={
											!hasEligibleBot ||
											serverFull ||
											defaultFull ||
											!snapshot.canCreate
										}
										onClick={() => newDraft(false)}
									/>
								)}
							</div>
						</>
					}
				/>
				{loadError ? (
					<ActivitySectionStatus
						error
						onRetry={() => setReload((value) => value + 1)}
					>
						<StreamerRedaction>{loadError}</StreamerRedaction>
					</ActivitySectionStatus>
				) : !snapshot ? (
					<ActivitySectionStatus loading>
						Loading app channels…
					</ActivitySectionStatus>
				) : (
					<>
						{refreshing && (
							<Text
								role="status"
								variant="text-sm/normal"
								color="text-secondary"
							>
								Refreshing app channels…
							</Text>
						)}
						{!readOnly && (
							<>
								{snapshot.serverChannels && (
									<CapacityNotice
										free={snapshot.serverChannels.remaining}
										limit={snapshot.serverChannels.limit}
										slotLabel="server channel"
										emptyDetail="New app channels and categories can’t be created."
									/>
								)}
								{snapshot.serverCategories && (
									<CapacityNotice
										free={
											snapshot.serverCategories.remaining
										}
										limit={snapshot.serverCategories.limit}
										slotLabel="server category"
										emptyDetail="New categories can’t be created."
									/>
								)}
								{snapshot.defaultCategory && (
									<CapacityNotice
										free={
											snapshot.defaultCategory.remaining
										}
										limit={snapshot.defaultCategory.limit}
										slotLabel="default app category channel"
										emptyDetail="Create a category or add the app channel to another eligible category."
									/>
								)}
							</>
						)}
						{!readOnly && !snapshot.apps.length && (
							<Text
								variant="text-sm/normal"
								color="text-secondary"
							>
								You don’t maintain any registered bots in this
								server yet.
							</Text>
						)}
						{!readOnly &&
							snapshot.apps.length > 0 &&
							!snapshot.canCreate && (
								<Text
									variant="text-sm/normal"
									color="text-secondary"
								>
									An admin needs to choose a default category
									for this server.
								</Text>
							)}
						{!snapshot.channels.length &&
							(readOnly || snapshot.apps.length > 0) && (
								<Text
									variant="text-sm/normal"
									color="text-secondary"
								>
									No app channels yet.
								</Text>
							)}
						{snapshot.channels.length > 0 && (
							<div
								className="activity-list"
								role="region"
								aria-label="App channel list"
							>
								{categories.map((category) => {
									const children =
										childrenByParent.get(category.id) ?? [];
									const isOpen = expanded.has(category.id);
									const groupId =
										"testing-app-category-" + category.id;
									return (
										<article
											className="activity-list-item testing-channel-category"
											key={category.id}
										>
											<div className="testing-channel-row">
												<div className="test-bot-counts">
													<Text variant="text-sm/semibold">
														{category.name}
													</Text>
													<span className="testing-status">
														{category.isPrivate
															? "Private"
															: "Public"}
													</span>
													{category.protected && (
														<span className="testing-status">
															Protected
														</span>
													)}
													<Button
														text={
															children.length ===
															1
																? "1 channel"
																: `${children.length} channels`
														}
														variant="secondary"
														size="sm"
														icon={
															isOpen
																? ChevronUpIcon
																: ChevronDownIcon
														}
														iconPosition="end"
														aria-expanded={isOpen}
														aria-controls={groupId}
														onClick={() =>
															setExpanded(
																(previous) => {
																	const next =
																		new Set(
																			previous,
																		);
																	if (
																		next.has(
																			category.id,
																		)
																	)
																		next.delete(
																			category.id,
																		);
																	else
																		next.add(
																			category.id,
																		);
																	return next;
																},
															)
														}
													/>
												</div>
												{actions(category)}
											</div>
											{!readOnly &&
												category.childSlots && (
													<CapacityNotice
														free={
															category.childSlots
																.remaining
														}
														limit={
															category.childSlots
																.limit
														}
														slotLabel="channel"
														emptyDetail="This app category is full."
														lowDetail="This app category is nearly full."
													/>
												)}
											{isOpen && (
												<div
													id={groupId}
													className="testing-channel-children"
												>
													{children.map((channel) =>
														channelRow(
															channel,
															true,
														),
													)}
												</div>
											)}
										</article>
									);
								})}
								{standaloneChannels.map((channel) =>
									channelRow(channel),
								)}
							</div>
						)}
					</>
				)}
				<Modal
					open={draft !== null && !confirmMove}
					onClose={() => {
						if (!busy) setDraft(null);
					}}
					dismissable={!busy}
					size="md"
				>
					<ModalHeader
						title={
							draft?.target
								? draft.category
									? "Edit access"
									: "Edit app channel"
								: draft?.category
									? "Create category"
									: "Create app channel"
						}
						subtitle={
							draft?.target?.name ??
							draft?.parent?.name ??
							server.name
						}
					/>
					<ModalBody>
						{draft && (
							<div className="form-stack">
								{draft.target?.canMove && (
									<>
										<Select<string>
											label="Category (optional)"
											fullWidth
											value={destinationId || "current"}
											options={[
												{ value: "current", label: "Keep current category" },
												...destinations,
											]}
											disabled={busy || renaming || accessChanged || !destinations.length}
											onChange={(value) => { setDestinationId(value === "current" ? "" : value); setError(""); }}
										/>
										{!destinations.length && (
											<Text variant="text-sm/normal" color="text-secondary">No other categories are available.</Text>
										)}
									</>
								)}
								{!destinationId && (!draft.target || (draft.target.editable && !draft.category)) && (
									<TextInput
										label={
											draft.category
												? "Category name"
												: "Channel name"
										}
										maxLength={80}
										value={draft.name}
										disabled={busy}
										onChange={(name) =>
											setDraft({ ...draft, name })
										}
									/>
								)}
								{!draft.target && !draft.category && (
									<ChannelField label="Bot">
										<Select<string>
											label="Bot"
											placeholder="Choose a bot"
											fullWidth
											disabled={busy}
											value={draft.appIds[0] ?? ""}
											options={(snapshot?.apps ?? []).map(
												({ id, name }) => ({
													value: id,
													label: name,
												}),
											)}
											onChange={(value) =>
												setDraft({
													...draft,
													appIds: value
														? [value]
														: [],
												})
											}
										/>
									</ChannelField>
								)}
								{!destinationId && (!draft.target || draft.target.editable) && (draft.parent ? (
									<div className="mana-field">
										<div className="mana-field-label-container">
											<Text
												className="mana-field-label"
												variant="text-md/medium"
											>
												Visibility
											</Text>
										</div>
										<Text tag="p" variant="text-sm/normal">
											{draft.parent.isPrivate
												? "Private"
												: "Public in this server"}
										</Text>
										<Text
											tag="p"
											variant="text-sm/normal"
											color="text-subtle"
										>
											Inherited from {draft.parent.name}.
										</Text>
									</div>
								) : (
									<ChannelField label="Visibility">
										<Select<string>
											label="Visibility"
											fullWidth
											disabled={
												busy ||
												draft.target?.visibilityLocked
											}
											value={
												draft.private
													? "private"
													: "public"
											}
											options={[
												{
													value: "private",
													label: "Private",
												},
												{
													value: "public",
													label: "Public in this server",
												},
											]}
											onChange={(value) => {
												setGuestQuery("");
												setDraft({
													...draft,
													private:
														value === "private",
												});
											}}
										/>
										{draft.target?.visibilityLocked ? (
											<Text
												tag="p"
												variant="text-sm/normal"
												color="text-subtle"
											>
												Change visibility in Discord.
												Existing role and custom member
												access stays in place.
											</Text>
										) : (
											!draft.private && (
												<Text
													tag="p"
													variant="text-sm/normal"
													color="text-subtle"
												>
													Uses the server’s normal
													channel permissions.
												</Text>
											)
										)}
									</ChannelField>
								))}
								{!destinationId && (!draft.target || draft.target.editable) && draft.private && (
									<ChannelField label="Allowed members (optional)">
										<div
											className="test-bot-picker test-bot-maintainer-field"
											onInput={(event) => {
												if (
													!(
														event.target instanceof
														HTMLInputElement
													)
												)
													return;
												const query =
													event.target.value;
												setGuestQuery(
													localSearch &&
														!/^\d+$/.test(query)
														? ""
														: query,
												);
											}}
											onBlur={(event) => {
												if (
													!event.currentTarget.contains(
														event.relatedTarget,
													)
												)
													setGuestQuery("");
											}}
											onKeyDown={(event) => {
												if (
													event.key === "Escape" &&
													event.defaultPrevented
												) {
													event.stopPropagation();
													setGuestQuery("");
												}
											}}
										>
											<Combobox
												className="test-bot-maintainer-combobox"
												multiple
												aria-label="Allowed members (optional)"
												placeholder="Search by name, username or ID"
												disabled={busy}
												value={draft.guests}
												options={[
													...new Set([
														...draft.guests,
														...guestMatches.map(
															(person) =>
																person.id,
														),
													]),
												].map((id) => {
													const member =
														guestPeople[id] ??
														guestMatchesById.get(
															id,
														);
													const name = member
														? memberName(member)
														: "Discord user " + id;
													const label = member
														? name ===
															member.username
															? "@" +
																member.username
															: name +
																" (@" +
																member.username +
																")"
														: name;
													return {
														value: id,
														label:
															/^\d+$/.test(
																guestQuery,
															) &&
															id.includes(
																guestQuery,
															)
																? label +
																	" · " +
																	id
																: label,
														disabled:
															draft.guests
																.length >= 20 &&
															!draft.guests.includes(
																id,
															),
													};
												})}
												onChange={(value) => {
													if (
														!Array.isArray(value) ||
														value.length > 20
													)
														return;
													setGuestPeople(
														(previous) => ({
															...previous,
															...Object.fromEntries(
																guestMatches
																	.filter(
																		(
																			person,
																		) =>
																			value.includes(
																				person.id,
																			),
																	)
																	.map(
																		(
																			person,
																		) => [
																			person.id,
																			person,
																		],
																	),
															),
														}),
													);
													setDraft({
														...draft,
														guests: value,
													});
												}}
											/>
											{draft.guests.length >= 20 && (
												<Text
													variant="text-xs/normal"
													color="text-secondary"
												>
													20 members selected
												</Text>
											)}
										</div>
										<Text
											tag="p"
											variant="text-sm/normal"
											color="text-subtle"
										>
											{draft.target?.preservesCustomAccess
												? "This edits the direct allowlist only. Existing role and custom member permissions are kept."
												: "You’re included automatically. Server admins still have access."}
										</Text>
										{preloadingGuests && (
											<Text
												role="status"
												variant="text-sm/normal"
												color="text-subtle"
											>
												Loading member suggestions…
											</Text>
										)}
										{guestError && (
											<Text
												role="alert"
												color="text-feedback-critical"
												variant="text-sm/normal"
											>
												<StreamerRedaction>{guestError}</StreamerRedaction>
											</Text>
										)}
									</ChannelField>
								)}
								{error && (
									<Text
										role="alert"
										color="text-feedback-critical"
										variant="text-sm/normal"
									>
										<StreamerRedaction>{error}</StreamerRedaction>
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
								onClick: () => setDraft(null),
							},
							{
								text: destinationId ? "Move channel" : draft?.target
									? draft.category
										? "Save access"
										: "Save changes"
									: draft?.category
										? "Create category"
										: "Create channel",
								variant: "primary",
								loading: busy,
								disabled: busy || (destinationId ? !destination : !valid),
								onClick: () => {
									if (!destination) { void save(); return; }
									if (destination.accessDiffers) setConfirmMove(true);
									else void moveChannel(false);
								},
							},
						]}
					/>
				</Modal>
				<Modal
					open={confirmMove}
					onClose={() => {
						if (!busy) { setConfirmMove(false); setError(""); }
					}}
					dismissable={!busy}
					size="md"
				>
					<ModalHeader title="Which access should the channel use?" subtitle={destination?.label} />
					<ModalBody>
						<div className="form-stack">
							<Text tag="p" variant="text-sm/normal">
								The channel and category have different permissions. Keeping channel access leaves the existing permissions unchanged.
								Using category access can let new people see the channel and its history, or remove access from current guests.
							</Text>
							{error && (
								<Text role="alert" color="text-feedback-critical" variant="text-sm/normal"><StreamerRedaction>{error}</StreamerRedaction></Text>
							)}
						</div>
					</ModalBody>
					<ModalActionBar
						actions={[
							{ text: "Back", variant: "secondary", disabled: busy, onClick: () => { setConfirmMove(false); setError(""); } },
							{ text: "Keep channel access", variant: destination?.canKeepAccess ? "primary" : "secondary",
								disabled: busy || !destination?.canKeepAccess, onClick: () => void moveChannel(false) },
							{ text: "Use category access", variant: destination?.canKeepAccess ? "secondary" : "primary",
								loading: busy, disabled: busy || !destination?.canUseCategoryAccess, onClick: () => void moveChannel(true) },
						]}
					/>
				</Modal>
				<Modal
					open={deleting !== null}
					onClose={() => {
						if (!busy) setDeleting(null);
					}}
					dismissable={!busy}
					role="alertdialog"
					size="sm"
				>
					<ModalHeader
						title={
							deleting?.isCategory
								? "Delete category?"
								: "Delete app channel?"
						}
						subtitle={deleting?.name}
					/>
					<ModalBody>
						<Text tag="p" variant="text-sm/normal">
							{deleting?.isCategory && deleteChildren.length
								? "This permanently deletes the category and these app channels, including their messages."
								: deleting?.isCategory
									? "This permanently deletes the empty category."
									: "This permanently deletes the app channel and its messages."}
						</Text>
						{deleteChildren.length > 0 && (
							<ul>
								{deleteChildren.map((channel) => (
									<li key={channel.id}>#{channel.name}</li>
								))}
							</ul>
						)}
						{error && (
							<Text
								role="alert"
								color="text-feedback-critical"
								variant="text-sm/normal"
							>
								<StreamerRedaction>{error}</StreamerRedaction>
							</Text>
						)}
					</ModalBody>
					<ModalActionBar
						actions={[
							{
								text: "Cancel",
								variant: "secondary",
								disabled: busy,
								onClick: () => setDeleting(null),
							},
							{
								text: deleting?.isCategory
									? "Delete category"
									: "Delete app channel",
								variant: "critical-primary",
								loading: busy,
								disabled: busy || !deleting,
								onClick: () => void removeChannel(),
							},
						]}
					/>
				</Modal>
			</div>
		</Card>
	);
}
