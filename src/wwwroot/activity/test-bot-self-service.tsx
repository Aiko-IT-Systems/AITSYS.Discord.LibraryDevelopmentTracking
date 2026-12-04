import { useEffect, useRef, useState } from "react";
import { useVisibleRefresh } from "./use-visible-refresh";
import { Button, Card, Modal, ModalActionBar, ModalBody, ModalHeader, Select, TabBar, Text, TextInput } from "@discord/mana";
import { openActivityLink } from "./discord-actions";
import type { ActivityJsonFetcher } from "../activity/request-types";
import { describeActivityError } from "../activity/http";
import { validId } from "../admin/test-bots/model";

export const testBotSelfService = "/api/tracking/test-bots";
const adminRequests = "/api/admin/tracker/test-bot-requests";

type Guild = { id: string; name: string };
type BotReference = { guildId: string; botId: string; botName?: string | null };
type ManagedBot = BotReference & { purpose?: string | null; revision: number };
type BotRequest = BotReference & { id: string; decision: "approved" | "declined" | null; createdAt: string; reviewedAt?: string | null };
type StaffRequest = BotRequest & { serverName: string; requesterId: string; purpose?: string | null; requesterName?: string | null };
export type TestBotSelfServiceSnapshot = { guilds: Guild[]; claims: BotReference[]; registered?: ManagedBot[]; requests: BotRequest[] };

const postJson = (body: object): RequestInit => ({
	method: "POST",
	headers: { "Content-Type": "application/json" },
	body: JSON.stringify(body),
});

export function TestBotSelfServicePanel({ snapshot, loadFailed, refresh, fetchActivityJson, onError, initialGuildId }: {
	snapshot: TestBotSelfServiceSnapshot | null;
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
	const guildName = (id: string) => snapshot?.guilds.find((entry) => entry.id === id)?.name ?? id;
	const selectedGuild = snapshot?.guilds.some((entry) => entry.id === guild) ? guild : snapshot?.guilds[0]?.id ?? "";

	async function submit(action: "request" | "claim", target: BotReference) {
		if (busy) return;
		setBusy(true);
		setNotice("");
		try {
			await fetchActivityJson(testBotSelfService, postJson({ action, guildId: target.guildId, botId: target.botId, purpose: action === "request" ? purpose : undefined }));
			setNotice(action === "claim" ? "You’re now registered as this bot’s maintainer." : "Request submitted for staff review.");
			if (action === "request") {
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
			await fetchActivityJson(testBotSelfService, postJson({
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
			<TabBar.Panel id="test-bots" aria-label="Test Bots">
				<Card padding={16}>
					<div className="form-stack">
						<Text variant="heading-lg/semibold" tag="h1">Test Bots</Text>
						<Text variant="text-sm/normal">
							{loadFailed ? "Couldn’t load your test-bot access." : snapshot ? "You aren’t a member of a configured test server. Admin registrations are under Admin." : "Loading your test-bot access…"}
						</Text>
						{(loadFailed || snapshot) && <div><Button text="Retry" variant="secondary"
							onClick={() => void refresh().catch((cause) => onError(cause, "Couldn’t load test-bot access"))} /></div>}
					</div>
				</Card>
			</TabBar.Panel>
		);

	return (
		<TabBar.Panel id="test-bots" aria-label="Test Bots">
			<div className="form-stack">
				<Text variant="heading-lg/semibold" tag="h1">Test Bots</Text>
				<Text variant="text-sm/normal" color="text-secondary">Claim a bot Discord recorded you adding, or send staff a registration request.</Text>
				{notice && <Text variant="text-sm/normal" role="status">{notice}</Text>}
				{snapshot.claims.length > 0 && <Card padding={16}>
					<div className="form-stack">
						<Text variant="text-md/semibold" tag="h2">Ready to claim</Text>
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
						if (selectedGuild && validId(botId.trim())) void submit("request", { guildId: selectedGuild, botId: botId.trim() });
					}}>
						<Text variant="text-md/semibold" tag="h2">Request a registration</Text>
						<Text variant="text-sm/normal" color="text-secondary">Staff review requests. This doesn’t install the bot or change Discord.</Text>
						<Select<string> label="Server" fullWidth value={selectedGuild} onChange={setGuild}
							options={snapshot.guilds.map((entry) => ({ value: entry.id, label: entry.name }))} disabled={busy} />
						<TextInput label="Application ID" value={botId} onChange={setBotId} required maxLength={20} disabled={busy} />
						<TextInput label="What are you testing? (optional)" value={purpose} onChange={setPurpose} maxLength={500} disabled={busy} />
						<div><Button type="submit" text="Send request" variant="primary" loading={busy} disabled={busy || !selectedGuild || !validId(botId.trim())} /></div>
					</form>
				</Card>
				{!!snapshot.registered?.length && <Card padding={16}>
					<div className="form-stack">
						<Text variant="text-md/semibold" tag="h2">Your registered bots</Text>
						{snapshot.registered.map((bot) => <div className="test-bot-list-tools" key={bot.guildId + ":" + bot.botId}>
							<div>
								<Text variant="text-sm/semibold">{bot.botName ?? "Bot " + bot.botId} · {guildName(bot.guildId)}</Text>
								{bot.purpose && <Text variant="text-sm/normal" color="text-secondary" className="test-bot-request-note">{bot.purpose}</Text>}
							</div>
							<Button text="Edit details" size="sm" variant="secondary" disabled={busy}
								onClick={() => setEditing({ bot, purpose: bot.purpose ?? "" })} />
						</div>)}
					</div>
				</Card>}
				{snapshot.requests.length > 0 && <Card padding={16}>
					<div className="form-stack">
						<Text variant="text-md/semibold" tag="h2">Your requests</Text>
						{snapshot.requests.map((request) => <Text key={request.id} variant="text-sm/normal">
							Bot {request.botId} · {guildName(request.guildId)} · {request.decision === "approved" ? "Approved" : request.decision === "declined" ? "Declined" : "Pending review"}
						</Text>)}
					</div>
				</Card>}
			</div>
			<Modal open={editing !== null} onClose={() => { if (!busy) setEditing(null); }} dismissable={!busy} size="md">
				<ModalHeader title="Edit test bot details" subtitle={editing?.bot.botName ?? editing?.bot.botId} />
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

export function TestBotRequestQueue({ active = true, openRequestVersion = 0, onReviewed, fetchActivityJson, onError }: {
	active?: boolean;
	openRequestVersion?: number;
	onReviewed?: () => void;
	fetchActivityJson: ActivityJsonFetcher;
	onError: (cause: unknown, title: string) => void;
}) {
	const [requests, setRequests] = useState<StaffRequest[] | null>(null);
	const [queueOpen, setQueueOpen] = useState(false);
	const queueRef = useRef<HTMLDetailsElement>(null);
	useEffect(() => {
		if (openRequestVersion && queueRef.current) queueRef.current.open = true;
	}, [openRequestVersion]);
	const requestRefresh = useRef(0);
	const [review, setReview] = useState<{ request: StaffRequest; decision: "approved" | "declined" } | null>(null);
	const [busy, setBusy] = useState(false);
	const [reviewError, setReviewError] = useState("");

	async function load(signal?: AbortSignal) {
		const refresh = ++requestRefresh.current;
		const next = await fetchActivityJson<StaffRequest[]>(adminRequests, { signal });
		if (!signal?.aborted && refresh === requestRefresh.current) setRequests(next);
	}

	useVisibleRefresh(active && queueOpen, async (signal) => {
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
		<details ref={queueRef} className="tracker-media-details admin-access-section" onToggle={(event) => setQueueOpen(event.currentTarget.open)}>
			<summary className="tracker-media-summary">
				<Text variant="text-md/semibold" tag="span">Test Bot Requests{requests ? " (" + requests.length + ")" : ""}</Text>
				<svg className="tracker-media-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6" /></svg>
			</summary>
			<div className="admin-access-content test-bot-registry">
				{requests === null ? <Text variant="text-sm/normal">Loading requests…</Text> : !requests.length
					? <Text variant="text-sm/normal">No pending requests.</Text> : requests.map((request) => (
						<Card key={request.id} padding={12}>
							<div className="form-stack">
								<Text variant="text-sm/semibold">{request.botName ?? "Bot " + request.botId} · {request.serverName}</Text>
								<Text variant="text-sm/normal" color="text-secondary">Requested by {request.requesterName ?? request.requesterId}</Text>
								{request.purpose && <Text variant="text-sm/normal" className="test-bot-request-note">{request.purpose}</Text>}
								<div className="test-bot-counts">
									<Button text="Add to server" size="sm" variant="primary" disabled={!validId(request.botId) || !validId(request.guildId)}
										onClick={() => void openActivityLink(botAuthorizationUrl(request))
											.catch((cause) => onError(cause, "Couldn’t open Discord bot authorization"))} />
									<Button text="Review approval" size="sm" variant="secondary" onClick={() => { setReviewError(""); setReview({ request, decision: "approved" }); }} />
									<Button text="Decline" size="sm" variant="critical-primary" onClick={() => { setReviewError(""); setReview({ request, decision: "declined" }); }} />
								</div>
							</div>
						</Card>
					))}
			</div>
			<Modal open={review !== null} onClose={() => { if (!busy) setReview(null); }} dismissable={!busy} size="md">
				<ModalHeader title={review?.decision === "approved" ? "Approve bot registration?" : "Decline bot request?"} subtitle={review?.request.serverName} />
				<ModalBody>
					{review && <div className="form-stack">
						<Text variant="text-sm/normal">Bot {review.request.botId} · requester {review.request.requesterId}</Text>
						<Text variant="text-sm/normal">{review.decision === "approved" ? "Register this bot with the requester as maintainer. The bot must already be in the server." : "Close this request without changing the registry."}</Text>
						{reviewError && <Text variant="text-sm/medium" color="none" tag="p" role="alert" className="activity-dialog-error">{reviewError}</Text>}
					</div>}
				</ModalBody>
				<ModalActionBar className={review?.decision === "approved" ? "test-bot-approve-action-bar" : undefined} actions={[
					{ text: "Cancel", variant: "secondary", disabled: busy, onClick: () => setReview(null) },
					{ text: review?.decision === "approved" ? "Approve registration" : "Decline request", variant: review?.decision === "approved" ? "primary" : "critical-primary", disabled: busy, loading: busy, onClick: () => void decide() },
				]} />
			</Modal>
		</details>
	);
}
