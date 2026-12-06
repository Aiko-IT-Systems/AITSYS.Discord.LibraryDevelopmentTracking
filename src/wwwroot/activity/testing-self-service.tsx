import { useRef, useState } from "react";
import { useVisibleRefresh } from "./use-visible-refresh";
import {
	Button,
	Card,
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
import { openActivityLink } from "./discord-actions";
import type { ActivityJsonFetcher } from "../activity/request-types";
import { describeActivityError } from "../activity/http";
import { validId } from "../admin/test-bots/model";

export const testingSelfServiceEndpoint = "/api/v1/activity/testing/bots";
const adminRequests = "/api/v1/admin/bot-registration-requests";

type Guild = { id: string; name: string };
type TestingServer = Guild & { appSlotLimit?: number; freeAppSlots?: number | null };
type BotReference = { guildId: string; botId: string; botName?: string | null };
type ManagedBot = BotReference & { purpose?: string | null; revision: number; presentIn?: Guild[] };
type BotRequest = BotReference & { id: string; kind?: "registration" | "removal"; purpose?: string | null; decision: "approved" | "declined" | null; createdAt: string; reviewedAt?: string | null };
type StaffRequest = BotRequest & { serverName: string; requesterId: string; requesterName?: string | null };
export type TestingSelfServiceSnapshot = { guilds: TestingServer[]; claims: BotReference[]; registered?: ManagedBot[]; requests: BotRequest[] };

const postJson = (body: object): RequestInit => ({
	method: "POST",
	headers: { "Content-Type": "application/json" },
	body: JSON.stringify(body),
});

function AppSlotNotice({ server }: { server: TestingServer }) {
	const free = server.freeAppSlots;
	if (free == null || server.appSlotLimit == null)
		return <Text variant="text-sm/normal" color="text-secondary">App slot count unavailable.</Text>;
	if (free === 0)
		return <InlineNotice type="critical">
			<strong>No app slots free.</strong> Staff may not be able to install another app.
		</InlineNotice>;
	if (free <= 5)
		return <InlineNotice type="warning">
			<strong>Only {free} of {server.appSlotLimit} app slots free.</strong> The server is nearly full.
		</InlineNotice>;
	return <Text variant="text-sm/normal" color="text-secondary">{free} of {server.appSlotLimit} app slots free.</Text>;
}

function RegistrationServerPicker({ guilds, value, disabled, onChange }: {
	guilds: TestingServer[];
	value: string;
	disabled: boolean;
	onChange: (guildId: string) => void;
}) {
	const label = "Server to register in";
	const selected = guilds.find((entry) => entry.id === value);
	return <div className="mana-field" data-disabled={disabled || undefined}>
		<div aria-hidden="true" className="mana-field-label-container">
			<Text className="mana-field-label" variant="text-sm/medium">{label}</Text>
		</div>
		<Select<string> label={label} fullWidth value={value} onChange={onChange}
			options={guilds.map((entry) => ({ value: entry.id, label: entry.name }))} disabled={disabled} />
		<div className="testing-app-slot-status" role="status">{selected && <AppSlotNotice server={selected} />}</div>
	</div>;
}

export function TestingSelfServicePanel({ snapshot, loadFailed, refresh, fetchActivityJson, onError, initialGuildId }: {
	snapshot: TestingSelfServiceSnapshot | null;
	loadFailed: boolean;
	refresh: () => Promise<void>;
	fetchActivityJson: ActivityJsonFetcher;
	onError: (cause: unknown, title: string) => void;
	initialGuildId?: string | null;
}) {
	const [guild, setGuild] = useState(initialGuildId ?? "");
	const [botId, setBotId] = useState("");
	const [purpose, setPurpose] = useState("");
	const [busy, setBusy] = useState(false);
	const [notice, setNotice] = useState("");
	const [editing, setEditing] = useState<{ bot: ManagedBot; purpose: string } | null>(null);
	const [addingServer, setAddingServer] = useState<{ bot: ManagedBot; guildId: string; note: string } | null>(null);
	const [removing, setRemoving] = useState<{ bot: ManagedBot; note: string } | null>(null);
	const removalPending = ({ guildId, botId }: BotReference) => snapshot?.requests.some((request) =>
		request.kind === "removal" && request.guildId === guildId && request.botId === botId && request.decision === null) ?? false;
	const requestTargets = (botId: string) => {
		const registrations = snapshot?.registered?.filter((entry) => entry.botId === botId);
		if (!snapshot || !registrations?.length) return [];
		return snapshot.guilds.filter((server) =>
			!registrations.some((entry) => entry.guildId === server.id || entry.presentIn?.some((present) => present.id === server.id))
			&& !snapshot.requests.some((request) => request.botId === botId && request.guildId === server.id && request.decision === null));
	};
	const availableTargets = addingServer ? requestTargets(addingServer.bot.botId) : [];
	const guildName = (id: string) => snapshot?.guilds.find((entry) => entry.id === id)?.name ?? id;
	const selectedGuild = snapshot?.guilds.some((entry) => entry.id === guild) ? guild : snapshot?.guilds[0]?.id ?? "";

	async function submit(action: "request" | "claim" | "request-removal", target: BotReference, requestNote?: string, fromBotCard = false) {
		if (busy) return;
		setBusy(true);
		setNotice("");
		try {
			await fetchActivityJson(testingSelfServiceEndpoint, postJson({ action, guildId: target.guildId, botId: target.botId, purpose: requestNote }));
			setNotice(action === "claim" ? "You’re now registered as this bot’s maintainer." : action === "request-removal"
				? "Removal request submitted for staff review." : "Request submitted for staff review.");
			if (action === "request-removal") setRemoving(null);
			else if (fromBotCard) setAddingServer(null);
			else if (action === "request") {
				setBotId("");
				setPurpose("");
			}
			await refresh();
		} catch (cause) {
			onError(cause, action === "claim" ? "Couldn’t claim this bot" : "Couldn’t send your request");
		} finally {
			setBusy(false);
		}
	}

	async function saveNote() {
		if (!editing || busy) return;
		setBusy(true);
		try {
			const { bot, purpose: note } = editing;
			await fetchActivityJson(testingSelfServiceEndpoint, postJson({
				action: "edit", guildId: bot.guildId, botId: bot.botId, purpose: note, expectedRevision: bot.revision,
			}));
			setEditing(null);
			setNotice("Bot details saved.");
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
				<Card padding={16}>
					<div className="form-stack">
						<Text variant="heading-lg/semibold" tag="h1">Testing</Text>
						<Text variant="text-sm/normal">
							{loadFailed ? "Couldn’t load your Testing access." : snapshot ? "You don’t have access to Testing in any configured server. Admin registrations are under Admin." : "Checking your Testing access…"}
						</Text>
						{(loadFailed || snapshot) && <div><Button text="Retry" variant="secondary"
							onClick={() => void refresh().catch((cause) => onError(cause, "Couldn’t load Testing access"))} /></div>}
					</div>
				</Card>
			</TabBar.Panel>
		);

	return (
		<TabBar.Panel id="test-bots" aria-label="Testing">
			<div className="form-stack">
				<Text variant="heading-lg/semibold" tag="h1">Testing</Text>
				<Text variant="text-sm/normal" color="text-secondary">Claim a bot Discord recorded you adding, or send staff a registration request.</Text>
				{notice && <Text variant="text-sm/normal" role="status">{notice}</Text>}
				{snapshot.claims.length > 0 && <Card padding={16}>
					<div className="form-stack">
						<Text variant="heading-lg/semibold" tag="h2">Ready to claim</Text>
						{snapshot.claims.map((claim) => <div className="test-bot-list-tools" key={claim.guildId + ":" + claim.botId}>
							<Text variant="text-sm/normal">{claim.botName ?? "Bot " + claim.botId} · {guildName(claim.guildId)}</Text>
							<Button text="Claim as maintainer" size="sm" variant="secondary" disabled={busy}
								onClick={() => void submit("claim", claim)} />
						</div>)}
					</div>
				</Card>}
				<Card padding={16}>
					<form className="form-stack" onSubmit={(event) => {
						event.preventDefault();
						if (selectedGuild && validId(botId.trim())) void submit("request", { guildId: selectedGuild, botId: botId.trim() }, purpose);
					}}>
						<Text variant="heading-lg/semibold" tag="h2">Request a registration</Text>
						<RegistrationServerPicker guilds={snapshot.guilds} value={selectedGuild} onChange={setGuild} disabled={busy} />
						<TextInput label="Application ID" value={botId} onChange={setBotId} required maxLength={20} disabled={busy} />
						<TextInput label="What are you testing? (optional)" value={purpose} onChange={setPurpose} maxLength={500} disabled={busy} />
						<div><Button type="submit" text="Send request" variant="primary" loading={busy} disabled={busy || !selectedGuild || !validId(botId.trim())} /></div>
					</form>
				</Card>
				{!!snapshot.registered?.length && <Card padding={16}>
					<div className="form-stack">
						<Text variant="heading-lg/semibold" tag="h2">Your registered bots</Text>
						{snapshot.registered.map((bot) => <div className="test-bot-list-tools" key={bot.guildId + ":" + bot.botId}>
							<div>
								<Text variant="text-sm/semibold">{bot.botName ?? "Bot " + bot.botId}</Text>
								<Text variant="text-sm/normal" color="text-secondary">Registered in {guildName(bot.guildId)}</Text>
								{!!bot.presentIn?.length && <Text variant="text-sm/normal" color="text-secondary">
									Present in {bot.presentIn.map((server) => server.name).join(", ")}
								</Text>}
								{bot.purpose && <Text variant="text-sm/normal" color="text-secondary" className="test-bot-request-note">{bot.purpose}</Text>}
							</div>
							<div className="test-bot-counts">
								<Button text="Edit details" size="sm" variant="secondary" disabled={busy}
									onClick={() => setEditing({ bot, purpose: bot.purpose ?? "" })} />
								{requestTargets(bot.botId).length > 0 && <Button text="Request another server" size="sm" variant="secondary" disabled={busy}
									onClick={() => setAddingServer({ bot, guildId: requestTargets(bot.botId)[0].id, note: "" })} />}
								<Button text={removalPending(bot) ? "Removal requested" : "Request removal"} size="sm" variant="secondary"
									disabled={busy || removalPending(bot)} onClick={() => setRemoving({ bot, note: "" })} />
							</div>
						</div>)}
					</div>
				</Card>}
				{snapshot.requests.length > 0 && <Card padding={16}>
					<div className="form-stack">
						<Text variant="heading-lg/semibold" tag="h2">Your requests</Text>
						{snapshot.requests.map((request) => <div key={request.id}>
							<Text variant="text-sm/normal">
								{request.botName ?? "Bot " + request.botId} · {guildName(request.guildId)} · {request.kind === "removal" ? "Removal" : "Registration"} · {request.decision === "approved" ? "Approved" : request.decision === "declined" ? "Declined" : "Pending review"}
							</Text>
							{request.purpose && <Text variant="text-sm/normal" color="text-secondary" className="test-bot-request-note">{request.purpose}</Text>}
						</div>)}
					</div>
				</Card>}
			</div>
			<Modal open={addingServer !== null} onClose={() => { if (!busy) setAddingServer(null); }} dismissable={!busy} size="md">
				<ModalHeader title="Request another server" subtitle={addingServer?.bot.botName ?? addingServer?.bot.botId} />
				<ModalBody>
					{addingServer && <div className="form-stack">

						<RegistrationServerPicker guilds={availableTargets} value={addingServer.guildId}
							onChange={(guildId) => setAddingServer({ ...addingServer, guildId })} disabled={busy || !availableTargets.length} />
						<TextInput label="What are you testing? (optional)" value={addingServer.note} maxLength={500}
							disabled={busy} onChange={(note) => setAddingServer({ ...addingServer, note })} />
					</div>}
				</ModalBody>
				<ModalActionBar actions={[
					{ text: "Cancel", variant: "secondary", disabled: busy, onClick: () => setAddingServer(null) },
					{ text: "Send request", variant: "primary", disabled: busy || !availableTargets.some((server) => server.id === addingServer?.guildId),
						loading: busy, onClick: () => { if (addingServer) void submit("request", { guildId: addingServer.guildId, botId: addingServer.bot.botId }, addingServer.note, true); } },
				]} />
			</Modal>
			<Modal open={removing !== null} onClose={() => { if (!busy) setRemoving(null); }} dismissable={!busy} size="md">
				<ModalHeader title="Request bot removal" subtitle={removing?.bot.botName ?? removing?.bot.botId} />
				<ModalBody>
					{removing && <div className="form-stack">
						<Text variant="text-sm/normal">If staff approve, this bot will be removed from {guildName(removing.bot.guildId)}. It won’t be removed from other servers.</Text>
						<TextInput label="Reason for removal (optional)" value={removing.note} maxLength={500}
							disabled={busy} onChange={(note) => setRemoving({ ...removing, note })} />
					</div>}
				</ModalBody>
				<ModalActionBar actions={[
					{ text: "Cancel", variant: "secondary", disabled: busy, onClick: () => setRemoving(null) },
					{ text: "Send removal request", variant: "primary", loading: busy, disabled: busy || !removing || removalPending(removing.bot),
						onClick: () => { if (removing && !removalPending(removing.bot)) void submit("request-removal", removing.bot, removing.note); } },
				]} />
			</Modal>
			<Modal open={editing !== null} onClose={() => { if (!busy) setEditing(null); }} dismissable={!busy} size="md">
				<ModalHeader title="Edit bot details" subtitle={editing?.bot.botName ?? editing?.bot.botId} />
				<ModalBody>
					{editing && <TextInput label="What are you testing?" value={editing.purpose} maxLength={500}
						disabled={busy} onChange={(note) => setEditing({ ...editing, purpose: note })} />}
				</ModalBody>
				<ModalActionBar actions={[
					{ text: "Cancel", variant: "secondary", disabled: busy, onClick: () => setEditing(null) },
					{ text: "Save details", variant: "primary", disabled: busy, loading: busy, onClick: () => void saveNote() },
				]} />
			</Modal>
		</TabBar.Panel>
	);
}

function botAuthorizationUrl({ botId, guildId }: BotReference) {
	const url = new URL("https://discord.com/oauth2/authorize");
	url.search = new URLSearchParams({
		client_id: botId, scope: "bot", permissions: "0", guild_id: guildId, disable_guild_select: "true",
	}).toString();
	return url.href;
}

export function TestBotRequestQueue({ readOnly, active = true, onReviewed, fetchActivityJson, onError }: {
	readOnly: boolean;
	active?: boolean;
	onReviewed?: () => void;
	fetchActivityJson: ActivityJsonFetcher;
	onError: (cause: unknown, title: string) => void;
}) {
	const [requests, setRequests] = useState<StaffRequest[] | null>(null);
	const requestRefresh = useRef(0);
	const [review, setReview] = useState<{ request: StaffRequest; decision: "approved" | "declined" } | null>(null);
	const [busy, setBusy] = useState(false);
	const [reviewError, setReviewError] = useState("");
	const approvingRemoval = review?.decision === "approved" && review.request.kind === "removal";
	const approvingRegistration = review?.decision === "approved" && !approvingRemoval;

	async function load(signal?: AbortSignal) {
		const refresh = ++requestRefresh.current;
		const next = await fetchActivityJson<StaffRequest[]>(adminRequests, { signal });
		if (!signal?.aborted && refresh === requestRefresh.current) setRequests(next);
	}

	useVisibleRefresh(active, async (signal) => {
		if (!review && !busy) await load(signal);
	});

	async function decide() {
		if (!review || busy) return;
		setBusy(true);
		setReviewError("");
		try {
			await fetchActivityJson(adminRequests + "/" + encodeURIComponent(review.request.id), postJson({ decision: review.decision }));
			++requestRefresh.current;
			setRequests((existing) => existing?.filter((item) => item.id !== review.request.id) ?? []);
			setReview(null);
			onReviewed?.();
			void load().catch(() => {});
		} catch (cause) {
			setReviewError(describeActivityError(cause));
		} finally {
			setBusy(false);
		}
	}

	return (
		<section className="admin-content-section" aria-label="Bot Requests">
			<header className="admin-content-section-heading">
				<Text variant="heading-lg/semibold" tag="h2">Bot Requests{requests ? " (" + requests.length + ")" : ""}</Text>
			</header>
			<div className="admin-access-content test-bot-registry">
				{requests === null ? <Text variant="text-sm/normal">Loading requests…</Text> : !requests.length
					? <Text variant="text-sm/normal">No pending requests.</Text> : requests.map((request) => (
						<Card key={request.id} padding={12}>
							<div className="form-stack">
								<Text variant="text-sm/semibold">{request.botName ?? "Bot " + request.botId} · {request.serverName}</Text>
								<Text variant="text-sm/normal" color="text-secondary">{request.kind === "removal" ? "Removal" : "Registration"} requested by {request.requesterName ?? request.requesterId}</Text>
								{request.purpose && <Text variant="text-sm/normal" className="test-bot-request-note">{request.purpose}</Text>}
								<div className="test-bot-counts">
									{request.kind !== "removal" && <Button text="Add to server" icon={LinkExternalSmallIcon} iconPosition="end" size="sm" variant="primary" disabled={readOnly || !validId(request.botId) || !validId(request.guildId)}
										onClick={() => void openActivityLink(botAuthorizationUrl(request))
											.catch((cause) => onError(cause, "Couldn’t open Discord bot authorization"))} />}
									<Button text={request.kind === "removal" ? "Review removal" : "Review approval"} size="sm" variant="secondary" disabled={readOnly} onClick={() => { setReviewError(""); setReview({ request, decision: "approved" }); }} />
									<Button text="Decline" size="sm" variant="critical-primary" disabled={readOnly} onClick={() => { setReviewError(""); setReview({ request, decision: "declined" }); }} />
								</div>
							</div>
						</Card>
					))}
			</div>
			<Modal open={review !== null} onClose={() => { if (!busy) setReview(null); }} dismissable={!busy} size="md">
				<ModalHeader title={approvingRemoval ? "Approve bot removal?" : approvingRegistration ? "Approve bot registration?" : "Decline bot request?"} subtitle={review?.request.serverName} />
				<ModalBody>
					{review && <div className="form-stack">
						<Text variant="text-sm/normal">Bot {review.request.botId} · requester {review.request.requesterId}</Text>
						<Text variant="text-sm/normal">{approvingRemoval
							? `Remove this app from ${review.request.serverName}. Removing the integration also deletes its associated webhooks. The registry only retires the app once it’s verified absent from all managed servers.`
							: approvingRegistration ? "Register this bot in the requested server with the requester as maintainer. The bot must already be there. Any existing registration in another server stays unchanged."
								: "Close this request without changing the registry."}</Text>
						{reviewError && <Text variant="text-sm/medium" color="none" tag="p" role="alert" className="activity-dialog-error">{reviewError}</Text>}
					</div>}
				</ModalBody>
				<ModalActionBar className={approvingRegistration ? "test-bot-approve-action-bar" : undefined} actions={[
					{ text: "Cancel", variant: "secondary", disabled: busy, onClick: () => setReview(null) },
					{ text: approvingRemoval ? "Approve and remove" : approvingRegistration ? "Approve registration" : "Decline request", variant: approvingRegistration ? "primary" : "critical-primary", disabled: busy || readOnly, loading: busy, onClick: () => void decide() },
				]} />
			</Modal>
		</section>
	);
}
