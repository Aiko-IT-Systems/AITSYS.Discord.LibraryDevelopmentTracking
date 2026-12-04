import { useRef, useState } from "react";
import { Button, Card, Checkbox, Chip, IconButton, SearchBar, Select, Text, TextInput } from "@discord/mana";
import { RefreshIcon } from "./icons";

type RegistryOption = { id: string; name: string };
type RegistryBot = {
	botId: string;
	botName: string;
	maintainerIds: string[];
	purpose: string | null;
	libraryId: string | null;
	updatedAt: string;
	retiredAt: string | null;
	lastSeenAt: string | null;
	revision: number;
};
type RegistrySnapshot = { guilds: RegistryOption[]; libraries: RegistryOption[]; bots: RegistryBot[] };

type Draft = {
	botId: string;
	botName: string;
	maintainers: string;
	purpose: string;
	libraryId: string;
	revision: number | null;
};
type Confirmation = { draft: Draft; action: "save" | "retire" };
type ActivityFetch = <T>(input: RequestInfo | URL, init?: RequestInit) => Promise<T>;

const endpoint = "/api/admin/tracker/test-bots";
const emptyDraft: Draft = { botId: "", botName: "", maintainers: "", purpose: "", libraryId: "", revision: null };
const toDraft = (bot: RegistryBot): Draft => ({
	botId: bot.botId,
	botName: bot.botName,
	maintainers: bot.maintainerIds.join(", "),
	purpose: bot.purpose ?? "",
	libraryId: bot.libraryId ?? "",
	revision: bot.revision,
});
const maintainerIds = (input: string) => [...new Set(input.trim().split(/[\s,]+/).filter(Boolean))];

export function TestBotRegistryPanel({ fetchActivityJson, onError, onSuccess }: {
	fetchActivityJson: ActivityFetch;
	onError: (cause: unknown, title: string) => void;
	onSuccess?: (message: string) => void;
}) {
	const [snapshot, setSnapshot] = useState<RegistrySnapshot | null>(null);
	const [guildId, setGuildId] = useState("");
	const [query, setQuery] = useState("");
	const [showRetired, setShowRetired] = useState(false);
	const [draft, setDraft] = useState<Draft | null>(null);
	const [confirmation, setConfirmation] = useState<Confirmation | null>(null);
	const [busy, setBusy] = useState(false);
	const activeRequest = useRef(false);

	async function load(nextGuildId = guildId) {
		if (activeRequest.current) return;
		activeRequest.current = true;
		setBusy(true);
		try {
			const url = (id: string) => id ? endpoint + "?" + new URLSearchParams({ guildId: id }) : endpoint;
			const result = await fetchActivityJson<RegistrySnapshot>(url(nextGuildId));
			const first = result.guilds[0]?.id;
			const resolved = nextGuildId || first || "";
			const selected = !nextGuildId && first ? await fetchActivityJson<RegistrySnapshot>(url(first)) : result;
			setSnapshot(selected);
			setGuildId(resolved);
		} catch (cause) {
			onError(cause, "Couldn't load the test bot registry");
		} finally {
			activeRequest.current = false;
			setBusy(false);
		}
	}

	async function apply() {
		if (!confirmation || !guildId || activeRequest.current) return;
		const { draft: pending, action } = confirmation;
		activeRequest.current = true;
		setBusy(true);
		try {
			const updated = await fetchActivityJson<RegistryBot>(endpoint, {
				method: "POST",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify({
					guildId,
					botId: pending.botId.trim(),
					botName: pending.botName.trim(),
					maintainerIds: maintainerIds(pending.maintainers),
					purpose: pending.purpose.trim(),
					libraryId: pending.libraryId || null,
					expectedRevision: pending.revision,
					action,
				}),
			});
			setSnapshot((current) => current && ({
				...current,
				bots: [...current.bots.filter((bot) => bot.botId !== updated.botId), updated],
			}));
			setDraft(null);
			setConfirmation(null);
			onSuccess?.(action === "retire" ? "Test bot retired." : pending.revision === null ? "Test bot registered." : "Test bot updated.");
		} catch (cause) {
			onError(cause, "Couldn't apply the test bot change");
		} finally {
			activeRequest.current = false;
			setBusy(false);
		}
	}

	const guildName = snapshot?.guilds.find((guild) => guild.id === guildId)?.name ?? guildId;
	const libraryName = (id: string | null) => snapshot?.libraries.find((library) => library.id === id)?.name ?? (id ? "Unavailable library" : "No library");
	const term = query.trim().toLowerCase();
	const visibleBots = snapshot?.bots.filter((bot) => (showRetired || !bot.retiredAt)
		&& [bot.botName, bot.botId, ...bot.maintainerIds, bot.purpose ?? "", libraryName(bot.libraryId)]
			.some((value) => value.toLowerCase().includes(term)))
		.sort((left, right) => Number(!!left.retiredAt) - Number(!!right.retiredAt) || left.botName.localeCompare(right.botName)) ?? [];

	return (
		<details className="tracker-media-details admin-access-section" onToggle={(event) => {
			if (event.currentTarget.open && !snapshot) void load();
		}}>
			<summary className="tracker-media-summary">
				<Text variant="text-md/semibold" tag="span">Test Bot Registry</Text>
				<svg className="tracker-media-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6" /></svg>
			</summary>
			<div className="admin-access-content test-bot-registry" aria-busy={busy}>
				<Text variant="text-sm/normal" color="text-secondary">Keep track of test bots, who maintains them, and what they’re testing.</Text>
				{snapshot && !snapshot.guilds.length && <Text variant="text-sm/normal">No registry servers are configured.</Text>}
				{snapshot && snapshot.guilds.length > 0 && (
					<>
						<div className="admin-list-tools test-bot-toolbar">
							<Select<string> label="Registry server" value={guildId} disabled={busy || !!draft || !!confirmation}
								options={snapshot.guilds.map((guild) => ({ label: guild.name, value: guild.id }))}
								onChange={(value) => { setQuery(""); void load(value); }} />
							<div className="admin-feature-search">
								<SearchBar query={query} size="md" placeholder="Search bots, maintainers or libraries"
									aria-label="Search test bots" onChange={setQuery} />
							</div>
							<IconButton aria-label="Refresh test bots" title="Refresh test bots" variant="secondary" size="sm"
								icon={RefreshIcon} loading={busy} disabled={!!draft || !!confirmation} onClick={() => void load()} />
							<Button text="Register bot" size="sm" variant={draft || confirmation ? "secondary" : "primary"}
								disabled={busy || !guildId || !!draft || !!confirmation} onClick={() => setDraft(emptyDraft)} />
						</div>
						<div className="test-bot-filters">
							<Checkbox label="Show retired bots" checked={showRetired} onChange={setShowRetired} />
						</div>
						{confirmation ? (
							<Card padding={16} className="test-bot-form">
								<Text tag="h3" variant="text-md/semibold">{confirmation.action === "retire" ? "Retire test bot?" : "Confirm test bot details"}</Text>
								<Text variant="text-sm/normal">{confirmation.draft.botName} ({confirmation.draft.botId}) in {guildName}.</Text>
								{confirmation.action === "retire" ? (
									<Text variant="text-sm/normal">This hides the bot from the active registry without deleting its record or changing Discord.</Text>
								) : (
									<>
										<Text variant="text-sm/normal">Maintainers: {maintainerIds(confirmation.draft.maintainers).join(", ")}</Text>
										<Text variant="text-sm/normal">Library: {libraryName(confirmation.draft.libraryId || null)}</Text>
										{confirmation.draft.purpose.trim() && <Text variant="text-sm/normal">Purpose: {confirmation.draft.purpose.trim()}</Text>}
									</>
								)}
								<div className="test-bot-actions">
									<Button text={confirmation.action === "retire" ? "Retire bot" : "Save bot"}
										variant={confirmation.action === "retire" ? "critical-primary" : "primary"}
										loading={busy} onClick={() => void apply()} />
									<Button text={confirmation.action === "retire" ? "Cancel" : "Back"} variant="secondary"
										disabled={busy} onClick={() => setConfirmation(null)} />
								</div>
							</Card>
						) : draft ? (
							<Card padding={16} className="test-bot-form">
								<Text tag="h3" variant="text-md/semibold">{draft.revision === null ? "Register a test bot" : "Edit test bot"}</Text>
								<TextInput label="Bot user ID" value={draft.botId} maxLength={20} disabled={draft.revision !== null}
									onChange={(botId) => setDraft({ ...draft, botId })} required />
								<TextInput label="Bot label" value={draft.botName} maxLength={100}
									onChange={(botName) => setDraft({ ...draft, botName })} required />
								<TextInput label="Maintainer user IDs" value={draft.maintainers} maxLength={240} placeholder="Separate IDs with commas or spaces"
									onChange={(maintainers) => setDraft({ ...draft, maintainers })} required />
								<Select<string> label="Library (optional)" value={draft.libraryId}
									options={[{ label: "No library", value: "" }, ...snapshot.libraries.map((library) => ({ label: library.name, value: library.id })),
										...(draft.libraryId && !snapshot.libraries.some((library) => library.id === draft.libraryId)
											? [{ label: "Unavailable library (keep link)", value: draft.libraryId }] : [])]}
									onChange={(libraryId) => setDraft({ ...draft, libraryId })} />
								<TextInput label="Purpose (optional)" value={draft.purpose} maxLength={500}
									onChange={(purpose) => setDraft({ ...draft, purpose })} />
								<div className="test-bot-actions">
									<Button text="Review changes" variant="primary"
										disabled={!draft.botId.trim() || !draft.botName.trim() || !maintainerIds(draft.maintainers).length}
										onClick={() => setConfirmation({ draft, action: "save" })} />
									<Button text="Cancel" variant="secondary" onClick={() => setDraft(null)} />
								</div>
							</Card>
						) : null}
						{!visibleBots.length && !busy && <Text variant="text-sm/normal">{query ? "No bots match this search." : "No bots listed here yet."}</Text>}
						<div className="test-bot-list">
							{visibleBots.map((bot) => (
								<Card key={bot.botId} padding={16} className="test-bot-row">
									<div className="test-bot-title">
										<Text variant="text-md/semibold">{bot.botName}</Text>
										{bot.retiredAt && <Chip text="Retired" />}
									</div>
									<Text variant="text-sm/normal" color="text-secondary">Bot ID: {bot.botId}</Text>
									<Text variant="text-sm/normal">Maintainers: {bot.maintainerIds.join(", ")}</Text>
									<Text variant="text-sm/normal">Library: {libraryName(bot.libraryId)}</Text>
									{bot.purpose && <Text variant="text-sm/normal">{bot.purpose}</Text>}
									<Text variant="text-sm/normal" color="text-secondary">Last observed: {bot.lastSeenAt ? new Date(bot.lastSeenAt).toLocaleString() : "Not observed yet"}</Text>
									{!bot.retiredAt && (
										<div className="test-bot-actions">
											<Button text="Edit" variant="secondary" size="sm" disabled={busy || !!draft || !!confirmation}
												onClick={() => setDraft(toDraft(bot))} />
											<Button text="Retire" variant="secondary" size="sm" disabled={busy || !!draft || !!confirmation}
												onClick={() => setConfirmation({ draft: toDraft(bot), action: "retire" })} />
										</div>
									)}
								</Card>
							))}
						</div>
					</>
				)}
			</div>
		</details>
	);
}
