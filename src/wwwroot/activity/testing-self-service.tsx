import { StreamerRedaction, useStreamerMode } from "./streamer-mode";
import {
	ActivityPageHeading,
	ActivitySectionHeading,
} from "./activity-heading";
import { CapacityNotice } from "./capacity-notice";
import { TestingAppChannels } from "./testing-app-channels";
import {
	useEffect,
	useEffectEvent,
	useLayoutEffect,
	useRef,
	useState,
} from "react";
import { useVisibleRefresh } from "./use-visible-refresh";
import {
	Button,
	Card,
	ChevronDownIcon,
	ChevronUpIcon,
	Chip,
	InlineNotice,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	Select,
	TabBar,
	Text,
	TextInput,
	LinkExternalSmallIcon,
} from "@discord/mana";
import { ViewerAvatar } from "./viewer-avatar";
import { openActivityLink } from "./discord-actions";
import type { ActivityJsonFetcher } from "../activity/request-types";
import { describeActivityError } from "../activity/http";
import { isDiscordSnowflake } from "../admin/test-bots/model";

export const testingSelfServiceEndpoint = "/api/v1/activity/testing/bots";
const adminRequests = "/api/v1/admin/bot-registration-requests";

type Guild = { id: string; name: string };
type TestingServer = Guild & {
	appSlotLimit?: number;
	freeAppSlots?: number | null;
	allowAppChannelCreation?: boolean;
};
type BotReference = {
	guildId: string;
	botId: string;
	botName?: string | null;
	botAvatarHash?: string | null;
};
type EditableInstallation = {
	guildId: string;
	purpose?: string | null;
	revision?: number | null;
};
type ManagedBot = BotReference &
	EditableInstallation & {
		presentIn?: Guild[];
		appChannelStatus?: RegistrationVisibility["appChannelStatus"];
		removalGuildIds?: string[];
		editableInstallations?: EditableInstallation[];
	};
type BotRequest = BotReference & {
	id: string;
	kind?: "registration" | "removal";
	purpose?: string | null;
	reviewReason?: string | null;
	decision: "approved" | "declined" | null;
	createdAt: string;
	reviewedAt?: string | null;
	updateReadAt?: string | null;
};
type StaffRequest = BotRequest & {
	serverName: string;
	canSendUpdate?: boolean;
	requesterId: string;
	requesterName?: string | null;
	requesterAvatarHash?: string | null;
};
export type TestingSelfServiceSnapshot = {
	guilds: TestingServer[];
	claims: BotReference[];
	registered?: ManagedBot[];
	requests: BotRequest[];
};

const postJson = (body: object): RequestInit => ({
	method: "POST",
	headers: { "Content-Type": "application/json" },
	body: JSON.stringify(body),
});

type RegistrationVisibility = {
	botPublic: boolean | null;
	appChannelStatus?: "enabled" | "activity-only" | "not-embedded" | "surface-not-supported" | null;
};

function registrationVisibilityPath(guildId: string, applicationId: string) {
	return guildId && isDiscordSnowflake(applicationId)
		? `${testingSelfServiceEndpoint}/registration-visibility?${new URLSearchParams({ guildId, applicationId })}`
		: "";
}

function useRegistrationVisibility(
	path: string,
	fetchActivityJson: ActivityJsonFetcher,
) {
	const [result, setResult] = useState<{ path: string; value: RegistrationVisibility | null } | null>(null);
	const fetchVisibility = useEffectEvent((path: string, signal: AbortSignal) =>
		fetchActivityJson<RegistrationVisibility>(path, { signal }),
	);
	useEffect(() => {
		setResult(null);
		if (!path) return;
		const controller = new AbortController();
		const settle = (value: RegistrationVisibility | null) => {
			window.clearTimeout(deadline);
			if (!controller.signal.aborted) setResult({ path, value });
		};
		const timer = window.setTimeout(() => {
			void fetchVisibility(path, controller.signal).then(settle, () => settle(null));
		}, 350);
		const deadline = window.setTimeout(() => {
			settle(null);
			controller.abort();
		}, 4500);
		return () => {
			controller.abort();
			window.clearTimeout(timer);
			window.clearTimeout(deadline);
		};
	}, [path]);
	return {
		visibility: result?.path === path ? result.value : null,
		pending: !!path && result?.path !== path,
	};
}

function AppChannelAvailabilityNotice({ status }: { status?: RegistrationVisibility["appChannelStatus"] }) {
	if (status !== "activity-only" && status !== "not-embedded" && status !== "surface-not-supported") return null;
	return (
		<InlineNotice type="warning">
			<strong>
				{status === "activity-only"
					? "This app supports Activities only."
					: status === "not-embedded" ? "This app isn’t enabled as an Embedded App." : "This app isn’t enabled for App Channels."}
			</strong>{" "}
			To use it in an App Channel, enable the App Channels surface in the Discord Developer Portal.
		</InlineNotice>
	);
}

function AppSlotNotice({ server }: { server: TestingServer }) {
	const free = server.freeAppSlots;
	if (free == null || server.appSlotLimit == null)
		return (
			<Text variant="text-sm/normal" color="text-secondary">
				App slot count unavailable.
			</Text>
		);
	return (
		<CapacityNotice
			free={free}
			limit={server.appSlotLimit}
			slotLabel="app"
			showAvailable
			emptyDetail="Another app may not fit."
			lowDetail="The server is nearly full."
		/>
	);
}

function RegistrationServerPicker({
	guilds,
	value,
	disabled,
	onChange,
}: {
	guilds: TestingServer[];
	value: string;
	disabled: boolean;
	onChange: (guildId: string) => void;
}) {
	const label = "Server to register in";
	const selected = guilds.find((entry) => entry.id === value);
	return (
		<div className="mana-field" data-disabled={disabled || undefined}>
			<div aria-hidden="true" className="mana-field-label-container">
				<Text className="mana-field-label" variant="text-sm/medium">
					{label}
				</Text>
			</div>
			<Select<string>
				label={label}
				fullWidth
				value={value}
				onChange={onChange}
				options={guilds.map((entry) => ({
					value: entry.id,
					label: entry.name,
				}))}
				disabled={disabled}
			/>
			<div className="testing-app-slot-status" role="status">
				{selected && <AppSlotNotice server={selected} />}
			</div>
		</div>
	);
}

export function TestingSelfServicePanel({
	snapshot,
	loadFailed,
	refresh,
	fetchActivityJson,
	onError,
	onSuccess,
	initialGuildId,
}: {
	snapshot: TestingSelfServiceSnapshot | null;
	loadFailed: boolean;
	refresh: () => Promise<void>;
	fetchActivityJson: ActivityJsonFetcher;
	onError: (cause: unknown, title: string) => void;
	onSuccess: (message: string) => void;
	initialGuildId?: string | null;
}) {
	const [guild, setGuild] = useState(initialGuildId ?? "");
	const [registrationOpen, setRegistrationOpen] = useState(false);
	const [registrationError, setRegistrationError] = useState("");
	const requestList = useRef<HTMLDivElement>(null);
	useLayoutEffect(() => {
		const list = requestList.current;
		if (!list) return;
		const cards = Array.from(list.children).slice(0, 4);
		const measure = () => {
			if (cards.length < 4) return;
			const { paddingBottom } = getComputedStyle(list);
			const bottom =
				cards[3].getBoundingClientRect().bottom -
				list.getBoundingClientRect().top +
				list.scrollTop;
			list.style.maxBlockSize = `${Math.ceil(bottom + parseFloat(paddingBottom))}px`;
		};
		const observer = new ResizeObserver(measure);
		for (const card of cards) observer.observe(card);
		measure();
		return () => {
			observer.disconnect();
			list.style.removeProperty("max-block-size");
		};
	}, [snapshot?.requests]);
	const registrationForm = useRef<HTMLFormElement>(null);
	const streamerMode = useStreamerMode();
	const [botId, setBotId] = useState("");
	const [purpose, setPurpose] = useState("");
	const [busy, setBusy] = useState(false);
	const [expandedBots, setExpandedBots] = useState<ReadonlySet<string>>(
		() => new Set(),
	);
	const [editing, setEditing] = useState<{
		bot: BotReference & EditableInstallation;
		purpose: string;
	} | null>(null);
	const [addingServer, setAddingServer] = useState<{
		bot: ManagedBot;
		guildId: string;
		note: string;
	} | null>(null);
	const [removing, setRemoving] = useState<{
		bot: ManagedBot;
		guildIds: string[];
		note: string;
	} | null>(null);
	const registeredBots = new Map<string, ManagedBot[]>();
	for (const bot of snapshot?.registered ?? []) {
		const registrations = registeredBots.get(bot.botId);
		if (registrations) registrations.push(bot);
		else registeredBots.set(bot.botId, [bot]);
	}
	const hasPending = (botId: string, guildId: string, kind?: "removal") =>
		snapshot?.requests.some(
			(request) =>
				(!kind || request.kind === kind) &&
				request.guildId === guildId &&
				request.botId === botId &&
				request.decision === null,
		) ?? false;
	const removalTargets = (botId: string) => {
		const registrations = registeredBots.get(botId) ?? [];
		return (snapshot?.guilds ?? []).filter(
			(server) =>
				registrations.some((bot) =>
					bot.removalGuildIds?.includes(server.id),
				) && !hasPending(botId, server.id),
		);
	};
	const removalServers = removing ? removalTargets(removing.bot.botId) : [];
	const selectedRemovals = removalServers.filter((server) =>
		removing?.guildIds.includes(server.id),
	);
	const requestTargets = (botId: string) => {
		const registrations = snapshot?.registered?.filter(
			(entry) => entry.botId === botId,
		);
		if (!snapshot || !registrations?.length) return [];
		return snapshot.guilds.filter(
			(server) =>
				!registrations.some(
					(entry) =>
						entry.guildId === server.id ||
						entry.presentIn?.some(
							(present) => present.id === server.id,
						),
				) &&
				!snapshot.requests.some(
					(request) =>
						request.botId === botId &&
						request.guildId === server.id &&
						request.decision === null,
				),
		);
	};
	const availableTargets = addingServer
		? requestTargets(addingServer.bot.botId)
		: [];
	const guildName = (id: string) =>
		snapshot?.guilds.find((entry) => entry.id === id)?.name ?? id;
	const selectedGuild = snapshot?.guilds.some((entry) => entry.id === guild)
		? guild
		: (snapshot?.guilds[0]?.id ?? "");
	const requestAppId = registrationOpen
		? botId.trim()
		: (addingServer?.bot.botId ?? "");
	const requestGuild = registrationOpen
		? selectedGuild
		: (addingServer?.guildId ?? "");
	const visibilityPath = registrationVisibilityPath(requestGuild, requestAppId);
	const { visibility, pending: visibilityPending } = useRegistrationVisibility(
		visibilityPath,
		fetchActivityJson,
	);
	const requestAppChannelStatus = snapshot?.guilds.find(
		(server) => server.id === requestGuild,
	)?.allowAppChannelCreation
		? visibility?.appChannelStatus : null;
	const canSubmitRegistration =
		!busy &&
		!visibilityPending &&
		!!selectedGuild &&
		isDiscordSnowflake(botId.trim());
	const privateBotNotice =
		visibility?.botPublic === false ? (
			<InlineNotice type="warning">
				<strong>This bot is private.</strong> Enable Public Bot in the
				Discord Developer Portal until registration is complete. You can
				turn it off again after the bot is added.
			</InlineNotice>
		) : null;

	async function submit(
		action: "request" | "claim",
		target: BotReference,
		requestNote?: string,
		fromBotCard = false,
	) {
		if (busy) return;
		setBusy(true);
		setRegistrationError("");
		try {
			await fetchActivityJson(
				testingSelfServiceEndpoint,
				postJson({
					action,
					guildId: target.guildId,
					botId: target.botId,
					purpose: requestNote,
				}),
			);
			onSuccess(
				action === "claim"
					? "You’re now registered as this bot’s maintainer."
					: "Request submitted for review.",
			);
			if (fromBotCard) setAddingServer(null);
			else if (action === "request") {
				setRegistrationOpen(false);
				setBotId("");
				setPurpose("");
			}
			await refresh();
		} catch (cause) {
			if (action === "request" && !fromBotCard)
				setRegistrationError(describeActivityError(cause));
			else
				onError(
					cause,
					action === "claim"
						? "Couldn’t claim this bot"
						: "Couldn’t send your request",
				);
		} finally {
			setBusy(false);
		}
	}

	async function sendRemovals() {
		if (
			!removing ||
			busy ||
			selectedRemovals.length === 0 ||
			selectedRemovals.length > 10 ||
			selectedRemovals.length !== removing.guildIds.length
		)
			return;
		setBusy(true);
		try {
			const { requested } = await fetchActivityJson<{
				requested: number;
			}>(
				testingSelfServiceEndpoint,
				postJson({
					action: "request-removal",
					botId: removing.bot.botId,
					guildIds: removing.guildIds,
					purpose: removing.note,
				}),
			);
			setRemoving(null);
			onSuccess(
				requested === 1
					? "Removal request submitted for review."
					: `${requested} removal requests submitted for review.`,
			);
			await refresh();
		} catch (cause) {
			onError(cause, "Couldn’t send your removal request");
		} finally {
			setBusy(false);
		}
	}

	async function saveNote() {
		if (!editing || busy) return;
		setBusy(true);
		try {
			const { bot, purpose: note } = editing;
			await fetchActivityJson(
				testingSelfServiceEndpoint,
				postJson({
					action: "edit",
					guildId: bot.guildId,
					botId: bot.botId,
					purpose: note,
					expectedRevision: bot.revision,
				}),
			);
			setEditing(null);
			onSuccess("Bot details saved.");
			await refresh();
		} catch (cause) {
			onError(cause, "Couldn’t save bot details");
		} finally {
			setBusy(false);
		}
	}

	if (!snapshot?.guilds.length)
		return (
			<TabBar.Panel id="test-bots" aria-label="Testing">
				<div className="activity-page testing-page">
					<ActivityPageHeading
						title="Manage Apps"
						description="Manage your test bots and app channels, and view your request history."
					/>
					<Card padding={16}>
						<div className="form-stack">
							<Text variant="text-sm/normal">
								{loadFailed
									? "Couldn’t load your Testing access."
									: snapshot
										? "You don’t have access to Testing in any configured server. Admin registrations are under Admin."
										: "Checking your Testing access…"}
							</Text>
							{(loadFailed || snapshot) && (
								<div>
									<Button
										text="Retry"
										variant="secondary"
										onClick={() =>
											void refresh().catch((cause) =>
												onError(
													cause,
													"Couldn’t load Testing access",
												),
											)
										}
									/>
								</div>
							)}
						</div>
					</Card>
				</div>
			</TabBar.Panel>
		);

	return (
		<TabBar.Panel id="test-bots" aria-label="Testing">
			<div className="activity-page testing-page">
				<ActivityPageHeading
					title="Manage Apps"
					description="Manage your test bots and app channels, and view your request history."
				/>
				{snapshot.claims.length > 0 && (
					<Card padding={16}>
						<div className="form-stack">
							<ActivitySectionHeading title="Ready to claim" />
							{snapshot.claims.map((claim) => (
								<div
									className="test-bot-list-tools"
									key={claim.guildId + ":" + claim.botId}
								>
									<Text variant="text-sm/normal">
										{claim.botName ?? "Bot"}{!claim.botName && <> <StreamerRedaction>{claim.botId}</StreamerRedaction></>}{" "}
										· {guildName(claim.guildId)}
									</Text>
									<Button
										text="Claim as maintainer"
										size="sm"
										variant="secondary"
										disabled={busy}
										onClick={() =>
											void submit("claim", claim)
										}
									/>
								</div>
							))}
						</div>
					</Card>
				)}
				<Card padding={16}>
					<div className="form-stack">
						<ActivitySectionHeading
							title="Your registered bots"
							description="Manage the test bots you maintain and request new registrations."
							actions={
								<Button
									text="Request registration"
									variant="primary"
									size="sm"
									disabled={busy}
									onClick={() => {
										setRegistrationError("");
										setRegistrationOpen(true);
									}}
								/>
							}
						/>
						{registeredBots.size === 0 && (
							<Text
								variant="text-sm/normal"
								color="text-secondary"
							>
								No registered bots yet.
							</Text>
						)}
						{Array.from(registeredBots.values())
							.sort(([left], [right]) =>
								(left.botName ?? left.botId).localeCompare(
									right.botName ?? right.botId,
									undefined,
									{ numeric: true, sensitivity: "base" },
								),
							)
							.map((registrations) => {
								const bot = registrations[0];
								const targets = removalTargets(bot.botId);
								const installed = new Map(
									registrations
										.flatMap(
											(entry) => entry.presentIn ?? [],
										)
										.map((server) => [server.id, server]),
								);
								const edits = new Map(
									registrations
										.flatMap(
											(entry) =>
												entry.editableInstallations ??
												[],
										)
										.map((entry) => [entry.guildId, entry]),
								);
								const servers = new Map(installed);
								for (const id of edits.keys())
									if (!servers.has(id))
										servers.set(id, {
											id,
											name: guildName(id),
										});
								for (const server of targets)
									if (!servers.has(server.id))
										servers.set(server.id, server);
								for (const entry of registrations)
									if (!servers.has(entry.guildId))
										servers.set(entry.guildId, {
											id: entry.guildId,
											name: guildName(entry.guildId),
										});
								const anyPending = Array.from(
									servers.keys(),
								).some((id) =>
									hasPending(bot.botId, id, "removal"),
								);
								const expanded = expandedBots.has(bot.botId);
								const serverListId =
									"testing-servers-" + bot.botId;
								return (
									<article
										className="testing-record"
										key={bot.botId}
									>
										<div className="test-bot-list-tools">
											<div className="test-bot-counts">
												<BotIdentity
													bot={
														registrations.find(
															(entry) =>
																entry.botAvatarHash,
														) ?? bot
													}
													onError={onError}
													heading
												/>
												<Button
													className="testing-server-toggle"
													text={
														servers.size === 1
															? "1 server"
															: `${servers.size} servers`
													}
													size="sm"
													variant="secondary"
													icon={
														expanded
															? ChevronUpIcon
															: ChevronDownIcon
													}
													iconPosition="end"
													aria-expanded={expanded}
													aria-controls={serverListId}
													onClick={() =>
														setExpandedBots(
															(previous) => {
																const next =
																	new Set(
																		previous,
																	);
																if (
																	next.has(
																		bot.botId,
																	)
																)
																	next.delete(
																		bot.botId,
																	);
																else
																	next.add(
																		bot.botId,
																	);
																return next;
															},
														)
													}
												/>
												{anyPending && !expanded && (
													<span className="testing-status">
														Removal pending
													</span>
												)}
											</div>
											<div className="test-bot-counts">
												{requestTargets(bot.botId)
													.length > 0 && (
													<Button
														text="Request another server"
														size="sm"
														variant="secondary"
														disabled={busy}
														onClick={() =>
															setAddingServer({
																bot,
																guildId:
																	requestTargets(
																		bot.botId,
																	)[0].id,
																note: "",
															})
														}
													/>
												)}
												{(targets.length > 0 ||
													anyPending) && (
													<Button
														text="Request removal"
														size="sm"
														variant="critical-primary"
														disabled={
															busy ||
															targets.length === 0
														}
														onClick={() =>
															setRemoving({
																bot,
																guildIds:
																	targets.length ===
																	1
																		? [
																				targets[0]
																					.id,
																			]
																		: [],
																note: "",
															})
														}
													/>
												)}
											</div>
										</div>
										{expanded && (
											<AppChannelAvailabilityNotice status={bot.appChannelStatus} />
										)}
										<ul
											id={serverListId}
											className="testing-server-list"
											aria-label="Servers"
											hidden={!expanded}
										>
											{Array.from(servers.values())
												.sort((left, right) =>
													left.name.localeCompare(
														right.name,
													),
												)
												.map((server) => {
													const entry =
														registrations.find(
															(registration) =>
																registration.guildId ===
																server.id,
														);
													const editable =
														edits.get(server.id) ??
														entry;
													return (
														<li
															className="test-bot-list-tools testing-server-row"
															key={server.id}
														>
															<div className="testing-record-details">
																<div className="test-bot-counts">
																	<Text variant="text-sm/semibold">
																		{
																			server.name
																		}
																	</Text>
																	{entry && (
																		<span className="testing-status">
																			Registered
																		</span>
																	)}
																	{(installed.has(
																		server.id,
																	) ||
																		edits.has(
																			server.id,
																		)) && (
																		<span className="testing-status">
																			Installed
																		</span>
																	)}
																	{hasPending(
																		bot.botId,
																		server.id,
																		"removal",
																	) && (
																		<span className="testing-status">
																			Removal
																			pending
																		</span>
																	)}
																</div>
																{editable?.purpose && (
																	<Text
																		variant="text-sm/normal"
																		color="text-secondary"
																		className="test-bot-request-note"
																	>
																		{
																			editable.purpose
																		}
																	</Text>
																)}
															</div>
															{editable && (
																<Button
																	text="Edit details"
																	size="sm"
																	variant="secondary"
																	disabled={
																		busy
																	}
																	aria-label={`Edit details for ${server.name}`}
																	onClick={() =>
																		setEditing(
																			{
																				bot: {
																					...editable,
																					botId: bot.botId,
																					botName:
																						bot.botName,
																				},
																				purpose:
																					editable.purpose ??
																					"",
																			},
																		)
																	}
																/>
															)}
														</li>
													);
												})}
										</ul>
									</article>
								);
							})}
					</div>
				</Card>
				<TestingAppChannels
					servers={snapshot.guilds}
					initialGuildId={initialGuildId}
					fetchActivityJson={fetchActivityJson}
					onError={onError}
					onSuccess={onSuccess}
				/>
				{snapshot.requests.length > 0 && (
					<Card padding={16}>
						<div className="form-stack">
							<ActivitySectionHeading
								title="Your requests"
								description="Check the status of your bot registration and removal requests."
							/>
							{snapshot.requests.length >= 100 && (
								<Text
									variant="text-sm/normal"
									color="text-secondary"
								>
									Showing the latest 100 requests.
								</Text>
							)}
							<div
								ref={requestList}
								className="test-bot-list testing-request-list"
								role="region"
								aria-label="Your request history"
								tabIndex={0}
							>
								{snapshot.requests.map((request) => (
									<article
										className="activity-list-item testing-request"
										key={request.id}
									>
										<div className="test-bot-list-tools">
											<BotIdentity
												bot={request}
												onError={onError}
											/>
											<Chip
												text={
													request.decision ===
													"approved"
														? "Approved"
														: request.decision ===
															  "declined"
															? "Declined"
															: "Pending review"
												}
												variant={
													request.decision ===
													"approved"
														? "greenLight"
														: request.decision ===
															  "declined"
															? "redLight"
															: "yellowLight"
												}
											/>
										</div>
										<Text
											variant="text-sm/normal"
											color="text-subtle"
										>
											{request.kind === "removal"
												? "Removal"
												: "Registration"}{" "}
											· {guildName(request.guildId)}
										</Text>
										{request.purpose && (
											<dl className="testing-request-reason">
												<dt>
													{request.kind === "removal"
														? "Removal reason"
														: "Testing purpose"}
												</dt>
												<dd><StreamerRedaction>{request.purpose}</StreamerRedaction></dd>
											</dl>
										)}
										{request.decision &&
											request.reviewReason && (
												<dl className="testing-request-reason">
													<dt>Reviewer feedback</dt>
													<dd>
														<StreamerRedaction>{request.reviewReason}</StreamerRedaction>
													</dd>
												</dl>
											)}
									</article>
								))}
							</div>
						</div>
					</Card>
				)}
			</div>
			<Modal
				open={registrationOpen}
				onClose={() => {
					if (!busy) setRegistrationOpen(false);
				}}
				dismissable={!busy}
				size="md"
			>
				<ModalHeader title="Request registration" />
				<ModalBody>
					<form
						ref={registrationForm}
						className="form-stack"
						onSubmit={(event) => {
							event.preventDefault();
							if (canSubmitRegistration)
								void submit(
									"request",
									{
										guildId: selectedGuild,
										botId: botId.trim(),
									},
									purpose,
								);
						}}
					>
						<RegistrationServerPicker
							guilds={snapshot.guilds}
							value={selectedGuild}
							onChange={setGuild}
							disabled={busy}
						/>
						<TextInput
							label="Application ID"
							value={botId}
							onChange={setBotId}
							required
							maxLength={20}
							disabled={busy}
						/>
						{privateBotNotice}
						<AppChannelAvailabilityNotice status={requestAppChannelStatus} />
						<TextInput
							label="What are you testing? (optional)"
							value={purpose}
							onChange={setPurpose}
							maxLength={500}
							disabled={busy}
						/>
						{registrationError && (
							<Text
								variant="text-sm/medium"
								color="none"
								tag="p"
								role="alert"
								className="activity-dialog-error"
							>
								{registrationError}
							</Text>
						)}
						{/* Keep implicit Enter submission with the visible action outside the form. */}
						<button
							type="submit"
							hidden
							disabled={!canSubmitRegistration}
						/>
					</form>
				</ModalBody>
				<ModalActionBar
					actions={[
						{
							text: "Cancel",
							variant: "secondary",
							disabled: busy,
							onClick: () => setRegistrationOpen(false),
						},
						{
							text: "Send request",
							variant: "primary",
							loading: busy || visibilityPending,
							disabled: !canSubmitRegistration,
							onClick: () =>
								registrationForm.current?.requestSubmit(),
						},
					]}
				/>
			</Modal>
			<Modal
				open={addingServer !== null}
				onClose={() => {
					if (!busy) setAddingServer(null);
				}}
				dismissable={!busy}
				size="md"
			>
				<ModalHeader
					title="Request another server"
					subtitle={
						addingServer?.bot.botName ?? (streamerMode ? undefined : addingServer?.bot.botId)
					}
				/>
				<ModalBody>
					{addingServer && (
						<div className="form-stack">
							<RegistrationServerPicker
								guilds={availableTargets}
								value={addingServer.guildId}
								onChange={(guildId) =>
									setAddingServer({
										...addingServer,
										guildId,
									})
								}
								disabled={busy || !availableTargets.length}
							/>
							{privateBotNotice}
							<AppChannelAvailabilityNotice status={requestAppChannelStatus} />
							<TextInput
								label="What are you testing? (optional)"
								value={addingServer.note}
								maxLength={500}
								disabled={busy}
								onChange={(note) =>
									setAddingServer({ ...addingServer, note })
								}
							/>
						</div>
					)}
				</ModalBody>
				<ModalActionBar
					actions={[
						{
							text: "Cancel",
							variant: "secondary",
							disabled: busy,
							onClick: () => setAddingServer(null),
						},
						{
							text: "Send request",
							variant: "primary",
							disabled:
								busy ||
								visibilityPending ||
								!availableTargets.some(
									(server) =>
										server.id === addingServer?.guildId,
								),
							loading: busy || visibilityPending,
							onClick: () => {
								if (addingServer && !visibilityPending)
									void submit(
										"request",
										{
											guildId: addingServer.guildId,
											botId: addingServer.bot.botId,
										},
										addingServer.note,
										true,
									);
							},
						},
					]}
				/>
			</Modal>
			<Modal
				open={removing !== null}
				onClose={() => {
					if (!busy) setRemoving(null);
				}}
				dismissable={!busy}
				size="md"
			>
				<ModalHeader
					title="Request bot removal"
					subtitle={removing?.bot.botName ?? (streamerMode ? undefined : removing?.bot.botId)}
				/>
				<ModalBody>
					{removing && (
						<div className="form-stack">
							<div className="mana-field">
								<div
									aria-hidden="true"
									className="mana-field-label-container"
								>
									<Text
										className="mana-field-label"
										variant="text-sm/medium"
									>
										Servers to remove from
									</Text>
								</div>
								<Select<string>
									label="Servers to remove from"
									placeholder="Choose one or more servers"
									fullWidth
									selectionMode="multiple"
									value={selectedRemovals.map(
										(server) => server.id,
									)}
									options={removalServers.map((server) => ({
										value: server.id,
										label: server.name,
									}))}
									disabled={busy || !removalServers.length}
									onChange={(guildIds) =>
										setRemoving({ ...removing, guildIds })
									}
								/>
								{selectedRemovals.length !==
									removing.guildIds.length && (
									<Text
										variant="text-sm/normal"
										role="status"
									>
										A selected server is no longer
										available. Review your selection before
										sending.
									</Text>
								)}
							</div>
							<Text
								variant="text-sm/normal"
								color="text-secondary"
							>
								Each server is reviewed separately. Unselected
								servers won’t be affected.
							</Text>
							<TextInput
								label="Reason for removal (optional)"
								value={removing.note}
								maxLength={500}
								disabled={busy}
								onChange={(note) =>
									setRemoving({ ...removing, note })
								}
							/>
						</div>
					)}
				</ModalBody>
				<ModalActionBar
					actions={[
						{
							text: "Cancel",
							variant: "secondary",
							disabled: busy,
							onClick: () => setRemoving(null),
						},
						{
							text:
								selectedRemovals.length > 1
									? `Send ${selectedRemovals.length} removal requests`
									: "Send removal request",
							variant: "critical-primary",
							loading: busy,
							disabled:
								busy ||
								!removing ||
								!selectedRemovals.length ||
								selectedRemovals.length > 10 ||
								selectedRemovals.length !==
									removing.guildIds.length,
							onClick: () => void sendRemovals(),
						},
					]}
				/>
			</Modal>
			<Modal
				open={editing !== null}
				onClose={() => {
					if (!busy) setEditing(null);
				}}
				dismissable={!busy}
				size="md"
			>
				<ModalHeader
					title="Edit bot details"
					subtitle={
						editing
							? `${editing.bot.botName ?? (streamerMode ? "Bot" : editing.bot.botId)} · ${guildName(editing.bot.guildId)}`
							: undefined
					}
				/>
				<ModalBody>
					{editing && (
						<TextInput
							label="What are you testing?"
							value={editing.purpose}
							maxLength={500}
							disabled={busy}
							onChange={(note) =>
								setEditing({ ...editing, purpose: note })
							}
						/>
					)}
				</ModalBody>
				<ModalActionBar
					actions={[
						{
							text: "Cancel",
							variant: "secondary",
							disabled: busy,
							onClick: () => setEditing(null),
						},
						{
							text: "Save details",
							variant: "primary",
							disabled: busy,
							loading: busy,
							onClick: () => void saveNote(),
						},
					]}
				/>
			</Modal>
		</TabBar.Panel>
	);
}

function botAuthorizationUrl({ botId, guildId }: BotReference) {
	const url = new URL("https://discord.com/oauth2/authorize");
	url.search = new URLSearchParams({
		client_id: botId,
		scope: "bot",
		permissions: "0",
		guild_id: guildId,
		disable_guild_select: "true",
	}).toString();
	return url.href;
}

function BotIdentity({
	bot,
	onError,
	heading,
}: {
	bot: BotReference;
	onError: (cause: unknown, title: string) => void;
	heading?: boolean;
}) {
	const streamerMode = useStreamerMode();
	const name = bot.botName ?? (streamerMode ? "Bot" : "Bot " + bot.botId);
	return (
		<div className="testing-identity">
			<ViewerAvatar
				viewer={{
					id: bot.botId,
					username: name,
					avatarHash: bot.botAvatarHash,
				}}
				className="test-bot-avatar"
				onError={onError}
			/>
			<Text
				variant={heading ? "heading-md/semibold" : "text-sm/semibold"}
				tag={heading ? "h3" : "span"}
			>
				{name}
			</Text>
		</div>
	);
}

function RequesterProfile({
	request,
	onError,
	compact,
}: {
	request: StaffRequest;
	onError: (cause: unknown, title: string) => void;
	compact?: boolean;
}) {
	const name = request.requesterName ?? "Discord user " + request.requesterId;
	return (
		<div className="testing-record-details">
			{!compact && (
				<Text variant="text-xs/medium" color="text-secondary">
					{request.kind === "removal"
						? "Removal requested by"
						: "Registration requested by"}
				</Text>
			)}
			<div className="testing-identity">
				<ViewerAvatar
					viewer={{
						id: request.requesterId,
						username: name,
						avatarHash: request.requesterAvatarHash,
					}}
					className="test-bot-avatar"
					onError={onError}
				/>
				<Text variant="text-sm/semibold">{name}</Text>
			</div>
		</div>
	);
}

export function TestBotRequestQueue({
	readOnly,
	active = true,
	onReviewed,
	fetchActivityJson,
	onError,
}: {
	readOnly: boolean;
	active?: boolean;
	onReviewed?: () => void;
	fetchActivityJson: ActivityJsonFetcher;
	onError: (cause: unknown, title: string) => void;
}) {
	const [requests, setRequests] = useState<StaffRequest[] | null>(null);
	const requestRefresh = useRef(0);
	const [review, setReview] = useState<StaffRequest | null>(null);
	const [reviewReason, setReviewReason] = useState("");
	const [confirmRemoval, setConfirmRemoval] = useState(false);
	const [decisionInFlight, setDecisionInFlight] = useState<
		"approved" | "declined" | "update" | null
	>(null);
	const busy = decisionInFlight !== null;
	const [reviewError, setReviewError] = useState("");
	const [reviewNotice, setReviewNotice] = useState("");
	const reviewingRemoval = review?.kind === "removal";

	function openReview(request: StaffRequest) {
		setReviewError("");
		setReviewReason("");
		setConfirmRemoval(false);
		setReview(request);
	}

	async function load(signal?: AbortSignal) {
		const refresh = ++requestRefresh.current;
		const next = await fetchActivityJson<StaffRequest[]>(adminRequests, {
			signal,
		});
		if (!signal?.aborted && refresh === requestRefresh.current)
			setRequests(next);
	}

	useVisibleRefresh(active, async (signal) => {
		if (!review && !busy) await load(signal);
	});

	async function decide(decision: "approved" | "declined" | "update") {
		if (!review || busy || readOnly) return;
		setDecisionInFlight(decision);
		setReviewError("");
		setReviewNotice("");
		try {
			const result = await fetchActivityJson<{
				channelCleanupIncomplete?: boolean;
				notification?: "sent" | "preview" | "unconfirmed" | "disabled";
			}>(
				adminRequests + "/" + encodeURIComponent(review.id),
				postJson({ decision, reason: reviewReason.trim() || null }),
			);
			if (decision === "update") {
				setReviewNotice(
					result.notification === "preview"
						? "Preview only. No DM was sent and the request is still pending."
						: "Update sent. The request is still pending.",
				);
				setReview(null);
				return;
			}

			const notices: string[] = [];
			if (result.channelCleanupIncomplete)
				notices.push("Bot kicked, but channel cleanup was incomplete. Check the selected server in Discord.");
			if (result.notification === "unconfirmed")
				notices.push("Decision saved, but the DM could not be confirmed. The requester can see the decision in Manage Apps.");
			setReviewNotice(notices.join(" "));
			++requestRefresh.current;
			setRequests(
				(existing) =>
					existing?.filter((item) => item.id !== review.id) ?? [],
			);
			setReview(null);
			onReviewed?.();
			void load().catch(() => {});
		} catch (cause) {
			setReviewError(describeActivityError(cause));
		} finally {
			setDecisionInFlight(null);
		}
	}

	return (
		<section className="admin-content-section" aria-label="Bot Requests">
			<ActivitySectionHeading
				title={
					requests
						? `Bot Requests (${requests.length})`
						: "Bot Requests"
				}
				description="Review requests to register or remove test bots."
			/>
			<div className="admin-access-content test-bot-registry">
				{reviewNotice && (
					<Text variant="text-sm/medium" tag="p" role="status">
						{reviewNotice}
					</Text>
				)}
				{requests === null ? (
					<Text variant="text-sm/normal">Loading requests…</Text>
				) : !requests.length ? (
					<Text variant="text-sm/normal">No pending requests.</Text>
				) : (
					requests.map((request) => (
						<Card key={request.id} padding={12}>
							<div className="testing-queue-card">
								<div className="testing-queue-summary">
									<BotIdentity
										bot={request}
										onError={onError}
									/>
									<div className="testing-queue-meta">
										<span className="testing-status">
											{request.kind === "removal"
												? "Removal"
												: "Registration"}
										</span>
										<Text
											variant="text-sm/normal"
											color="text-secondary"
										>
											{request.serverName}
										</Text>
										<RequesterProfile
											request={request}
											onError={onError}
											compact
										/>
									</div>
									{request.purpose && (
										<Text
											variant="text-sm/normal"
											className="test-bot-request-note"
										>
											<StreamerRedaction>{request.purpose}</StreamerRedaction>
										</Text>
									)}
								</div>
								<div className="test-bot-counts testing-queue-actions">
									{request.kind !== "removal" && (
										<Button
											text="Add to server"
											icon={LinkExternalSmallIcon}
											iconPosition="end"
											size="sm"
											variant="primary"
											disabled={
												readOnly ||
												!isDiscordSnowflake(
													request.botId,
												) ||
												!isDiscordSnowflake(
													request.guildId,
												)
											}
											onClick={() =>
												void openActivityLink(
													botAuthorizationUrl(
														request,
													),
												).catch((cause) =>
													onError(
														cause,
														"Couldn’t open Discord bot authorization",
													),
												)
											}
										/>
									)}
									<Button
										text="Review"
										size="sm"
										variant="secondary"
										disabled={readOnly}
										onClick={() => openReview(request)}
									/>
								</div>
							</div>
						</Card>
					))
				)}
			</div>
			<Modal
				open={review !== null}
				onClose={() => {
					if (!busy) setReview(null);
				}}
				dismissable={!busy}
				role={confirmRemoval ? "alertdialog" : "dialog"}
				size="sm"
			>
				<ModalHeader
					title={
						confirmRemoval
							? "Approve bot removal?"
							: reviewingRemoval
								? "Review bot removal"
								: "Review bot registration"
					}
					subtitle={review?.serverName}
				/>
				<ModalBody>
					{review && (
						<div className="form-stack">
							<BotIdentity bot={review} onError={onError} />
							<RequesterProfile
								request={review}
								onError={onError}
							/>
							{(confirmRemoval || !reviewingRemoval) && (
								<Text variant="text-sm/normal">
									{confirmRemoval
										? `This kicks the bot from ${review.serverName} and deletes its linked app channels. The app is only retired once it’s verified absent from all managed servers.`
										: "Approving registers the bot with the requester as maintainer. The bot must already be in this server. Registrations in other servers stay unchanged."}
								</Text>
							)}
							{!confirmRemoval && (
								<>
									<TextInput
										label="Reason (optional)"
										value={reviewReason}
										maxLength={500}
										onChange={setReviewReason}
										disabled={busy || readOnly}
									/>
									<Text
										variant="text-sm/normal"
										color="text-subtle"
									>
										{review.canSendUpdate
											? "The requester sees this reason in request history and in their DM. Send update DMs this text without closing the request."
											: "The requester will see this in their request history."}
									</Text>
								</>
							)}
							{reviewError && (
								<Text
									variant="text-sm/medium"
									color="none"
									tag="p"
									role="alert"
									className="activity-dialog-error"
								>
									{reviewError}
								</Text>
							)}
						</div>
					)}
				</ModalBody>
				<ModalActionBar
					className="activity-review-actions"
					actions={[
						{
							text: confirmRemoval ? "Back" : "Cancel",
							variant: "secondary",
							disabled: busy,
							onClick: () => {
								if (confirmRemoval) {
									setConfirmRemoval(false);
									setReviewError("");
								} else setReview(null);
							},
						},
						...(!confirmRemoval && review?.canSendUpdate
							? [
									{
										text: "Send update",
										variant: "secondary" as const,
										disabled: busy || readOnly || !reviewReason.trim(),
										loading: decisionInFlight === "update",
										onClick: () => void decide("update"),
									},
								]
							: []),
						...(!confirmRemoval
							? [
									{
										text: "Decline",
										variant: "critical-primary" as const,
										disabled: busy || readOnly,
										loading:
											decisionInFlight === "declined",
										onClick: () => void decide("declined"),
									},
								]
							: []),
						{
							text: confirmRemoval
								? "Approve and remove"
								: "Approve",
							variant: confirmRemoval
								? "critical-primary"
								: "primary",
							disabled: busy || readOnly,
							loading: decisionInFlight === "approved",
							onClick: () => {
								if (reviewingRemoval && !confirmRemoval) {
									setReviewError("");
									setConfirmRemoval(true);
								} else void decide("approved");
							},
						},
					]}
				/>
			</Modal>
		</section>
	);
}
