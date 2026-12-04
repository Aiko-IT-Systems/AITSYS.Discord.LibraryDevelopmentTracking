import { useEffect, useEffectEvent, useMemo, useRef, useState } from "react";
import { Button, Card, Checkbox, Chip, Combobox, Modal, ModalActionBar, ModalBody, ModalHeader, SearchBar, Select, Text, TextInput } from "@discord/mana";
import { ActionTooltipButton } from "./action-tooltip-button";
import { describeActivityError } from "./auth";
import { ViewerAvatar } from "./functions";
import { EditIcon, RefreshIcon } from "./icons";

type RegistryOption = { id: string; name: string };
type RegistryMember = { id: string; username: string; displayName?: string | null; avatarHash?: string | null; isBot: boolean };
type MemberDirectory = { members: RegistryMember[]; available: boolean; botGuilds?: Record<string, string[]> };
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
type RegistrySnapshot = {
	guilds: RegistryOption[];
	libraries: RegistryOption[];
	bots: RegistryBot[];
	people?: RegistryMember[];
	botGuilds?: Record<string, string[]>;
};
type Draft = {
	botId: string;
	botName: string;
	maintainers: string[];
	purpose: string;
	libraryId: string;
	revision: number | null;
};
type Confirmation = { draft: Draft; action: "save" | "retire" };
type ActivityFetch = <T>(input: RequestInfo | URL, init?: RequestInit) => Promise<T>;

const endpoint = "/api/admin/tracker/test-bots";
const emptyDraft: Draft = { botId: "", botName: "", maintainers: [], purpose: "", libraryId: "", revision: null };
const emptyPeople: RegistryMember[] = [];
const toDraft = (bot: RegistryBot): Draft => ({
	botId: bot.botId,
	botName: bot.botName,
	maintainers: bot.maintainerIds,
	purpose: bot.purpose ?? "",
	libraryId: bot.libraryId ?? "",
	revision: bot.revision,
});
const memberName = (member: RegistryMember) => member.displayName?.trim() || member.username;
const parseIds = (input: string) => [...new Set(input.trim().split(/[\s,]+/).filter(Boolean))];
const validId = (id: string) => /^[1-9]\d{0,19}$/.test(id) && BigInt(id) <= 18446744073709551615n;

function MemberPicker({ label, members, selected, multiple = false, onChange }: {
	label: string;
	members: RegistryMember[];
	selected: string[];
	multiple?: boolean;
	onChange: (selected: string[]) => void;
}) {
	const [query, setQuery] = useState("");
	const options = useMemo(() => {
		const term = query.toLowerCase();
		const chosen = new Set(selected);
		const results: { value: string; label: string; disabled?: boolean }[] = [];
		let count = 0;
		for (const person of members) {
			const name = memberName(person);
			const label = (name === person.username ? name : name + " (@" + person.username + ")") + " · " + person.id;
			const isSelected = chosen.delete(person.id);
			if (isSelected || (count < 30 && label.toLowerCase().includes(term))) {
				results.push({ value: person.id, label, disabled: multiple && selected.length >= 10 && !isSelected });
				if (!isSelected) count++;
			}
		}
		for (const id of chosen) results.push({ value: id, label: id });
		return results;
	}, [members, multiple, query, selected]);

	return (
		<div className="test-bot-picker"
			onInputCapture={(event) => {
				if (event.target instanceof HTMLInputElement) setQuery(event.target.value);
			}}
			onBlur={(event) => {
				if (!event.currentTarget.contains(event.relatedTarget)) setQuery("");
			}}
			onKeyDown={(event) => {
				// Mana's combobox handles Escape before the surrounding modal sees it.
				if (event.key === "Escape" && event.defaultPrevented) {
					event.stopPropagation();
					setQuery("");
				}
			}}>
			<Text variant="text-sm/medium" tag="span">{label}</Text>
			<Combobox aria-label={label} multiple={multiple} value={multiple ? selected : selected[0] ?? ""}
				placeholder="Search by name, username or ID" options={options} onChange={(value) => {
					setQuery("");
					onChange(typeof value === "string" ? (value ? [value] : []) : value);
				}} />
		</div>
	);
}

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
	const [directory, setDirectory] = useState<MemberDirectory | null>(null);
	const [manualIds, setManualIds] = useState(false);
	const [manualMaintainers, setManualMaintainers] = useState("");
	const [dialogError, setDialogError] = useState("");
	const [busy, setBusy] = useState(false);
	const activeRequest = useRef(false);

	const editing = draft !== null;
	const fetchDirectory = useEffectEvent((server: string, signal: AbortSignal) =>
		fetchActivityJson<MemberDirectory>(endpoint + "/members?" + new URLSearchParams({ guildId: server }), { signal }));
	useEffect(() => {
		if (!editing || !guildId) return;
		const controller = new AbortController();
		void fetchDirectory(guildId, controller.signal)
			.then((result) => {
				if (!controller.signal.aborted) setDirectory(result);
			}).catch(() => {
				if (!controller.signal.aborted) setDirectory({ members: [], available: false });
			});
		return () => controller.abort();
	}, [editing, guildId]);

	const candidates = directory?.members ?? emptyPeople;
	const botCandidates = useMemo(() => candidates.filter((person) => person.isBot), [candidates]);
	const humanCandidates = useMemo(() => {
		const members = new Map((snapshot?.people ?? emptyPeople).filter((person) => !person.isBot)
			.filter((person) => draft?.maintainers.includes(person.id)).map((person) => [person.id, person]));
		for (const person of candidates) if (!person.isBot) members.set(person.id, person);
		return [...members.values()];
	}, [candidates, draft?.maintainers, snapshot?.people]);
	const profiles = useMemo(() => new Map([...(snapshot?.people ?? emptyPeople), ...candidates]
		.map((person) => [person.id, person])), [snapshot?.people, candidates]);

	function openEditor(next: Draft) {
		setDirectory(null);
		setManualIds(false);
		setManualMaintainers(next.maintainers.join(", "));
		setDialogError("");
		setDraft(next);
	}

	function closeEditor() {
		if (activeRequest.current) return;
		setDraft(null);
		setConfirmation(null);
		setDirectory(null);
		setDialogError("");
	}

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
			setDirectory(null);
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
		setDialogError("");
		try {
			const updated = await fetchActivityJson<RegistryBot>(endpoint, {
				method: "POST",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify({
					guildId,
					botId: pending.botId.trim(),
					botName: pending.botName.trim(),
					maintainerIds: pending.maintainers,
					purpose: pending.purpose.trim(),
					libraryId: pending.libraryId || null,
					expectedRevision: pending.revision,
					action,
				}),
			});
			setSnapshot((current) => current && ({
				...current,
				people: [...profiles.values()].filter((profile) => (current.people ?? emptyPeople).some((person) => person.id === profile.id)
					|| profile.id === updated.botId || updated.maintainerIds.includes(profile.id)),
				bots: [...current.bots.filter((bot) => bot.botId !== updated.botId), updated],
				botGuilds: { ...current.botGuilds, [updated.botId]: cachedGuildIds(updated.botId) },
			}));
			setDraft(null);
			setConfirmation(null);
			setDirectory(null);
			onSuccess?.(action === "retire" ? "Test bot retired." : pending.revision === null ? "Test bot registered." : "Test bot updated.");
		} catch (cause) {
			setDialogError(describeActivityError(cause, "Couldn't apply the test bot change."));
		} finally {
			activeRequest.current = false;
			setBusy(false);
		}
	}

	const guildName = snapshot?.guilds.find((guild) => guild.id === guildId)?.name ?? guildId;
	const libraryName = (id: string | null) => snapshot?.libraries.find((library) => library.id === id)?.name ?? (id ? "Unavailable library" : "No library");
	const term = query.trim().toLowerCase();
	const visibleBots = snapshot?.bots.filter((bot) => (showRetired || !bot.retiredAt)
		&& [bot.botName, bot.botId, ...bot.maintainerIds, bot.purpose ?? "", libraryName(bot.libraryId),
			...[bot.botId, ...bot.maintainerIds].flatMap((id) => {
				const person = profiles.get(id);
				return person ? [person.username, memberName(person)] : [];
			})].some((value) => value.toLowerCase().includes(term)))
		.sort((left, right) => Number(!!left.retiredAt) - Number(!!right.retiredAt) || left.botName.localeCompare(right.botName)) ?? [];

	const cachedGuildIds = (id: string) => [...new Set([
		...(snapshot?.botGuilds?.[id] ?? []),
		...(directory?.botGuilds?.[id] ?? []),
		...(botCandidates.some((candidate) => candidate.id === id) ? [guildId] : []),
	])];
	const guildLocations = (id: string) => {
		const cached = cachedGuildIds(id);
		return snapshot?.guilds.filter((guild) => cached.includes(guild.id)).map((guild) => guild.name) ?? [];
	};
	const avatar = (id: string, fallback: string) => <ViewerAvatar key={id}
		viewer={profiles.get(id) ?? { id, username: fallback }} className="test-bot-avatar" onError={onError} />;
	const personLabel = (id: string) => {
		const member = profiles.get(id);
		return member ? memberName(member) : id;
	};
	const renderMaintainers = (ids: string[]) => (
		<div className="test-bot-maintainers">
			<Text variant="text-sm/normal" tag="span">Maintainers:</Text>
			{ids.map((id) => <span className="test-bot-identity" key={id}>
				{avatar(id, "Discord user " + id)} <Text variant="text-sm/normal" tag="span">{personLabel(id)}</Text>
			</span>)}
		</div>
	);
	const renderLocations = (botId: string) => {
		const locations = guildLocations(botId);
		return <Text variant="text-sm/normal" color="text-secondary" tag="p">
			{locations.length ? "Seen in member cache: " + locations.join(", ") : "No server match in member cache"}
		</Text>;
	};

	const canReview = draft && validId(draft.botId.trim()) && draft.botName.trim().length > 0
		&& draft.maintainers.length > 0 && draft.maintainers.length <= 10 && draft.maintainers.every(validId);
	const modalTitle = confirmation
		? confirmation.action === "retire" ? "Retire test bot?" : "Confirm test bot details"
		: draft?.revision === null ? "Register a test bot" : "Edit test bot";
	const closeConfirmation = () => {
		if (activeRequest.current) return;
		if (confirmation?.action === "retire") closeEditor();
		else {
			setConfirmation(null);
			setDialogError("");
		}
	};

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
							<ActionTooltipButton aria-label="Refresh test bots" tooltip="Refresh test bots" variant="secondary" size="sm"
								icon={RefreshIcon} loading={busy} disabled={!!draft || !!confirmation} onClick={() => void load()} />
							<Button text="Register bot" size="sm" variant={draft || confirmation ? "secondary" : "primary"}
								disabled={busy || !guildId || !!draft || !!confirmation} onClick={() => openEditor(emptyDraft)} />
						</div>
						<div className="test-bot-filters">
							<Checkbox label="Show retired bots" checked={showRetired} onChange={setShowRetired} />
						</div>
						{!visibleBots.length && !busy && <Text variant="text-sm/normal">{query ? "No bots match this search." : "No bots listed here yet."}</Text>}
						<div className="test-bot-list">
							{visibleBots.map((bot) => (
								<Card key={bot.botId} padding={16} className="test-bot-row">
									<div className="test-bot-title">
										<span className="test-bot-identity">
											{avatar(bot.botId, bot.botName)}
											<Text variant="text-md/semibold" tag="span">{bot.botName}</Text>
											{profiles.get(bot.botId)?.username && profiles.get(bot.botId)?.username !== bot.botName
												&& <Text variant="text-sm/normal" color="text-secondary" tag="span">{"@" + profiles.get(bot.botId)?.username}</Text>}
										</span>
										{bot.retiredAt && <Chip text="Retired" />}
									</div>
									<Text variant="text-sm/normal" color="text-secondary">Bot ID: {bot.botId}</Text>
									{renderMaintainers(bot.maintainerIds)}
									<Text variant="text-sm/normal">Library: {libraryName(bot.libraryId)}</Text>
									{bot.purpose && <Text variant="text-sm/normal">{bot.purpose}</Text>}
									{renderLocations(bot.botId)}
									<Text variant="text-sm/normal" color="text-secondary">Last observed: {bot.lastSeenAt ? new Date(bot.lastSeenAt).toLocaleString() : "Not observed yet"}</Text>
									{!bot.retiredAt && (
										<div className="test-bot-actions">
											<ActionTooltipButton aria-label={"Edit " + bot.botName} tooltip="Edit test bot" icon={EditIcon}
												variant="secondary" size="sm" disabled={busy || !!draft || !!confirmation} onClick={() => openEditor(toDraft(bot))} />
											<Button text="Retire" variant="secondary" size="sm" disabled={busy || !!draft || !!confirmation}
												onClick={() => {
													setDialogError("");
													setConfirmation({ draft: toDraft(bot), action: "retire" });
												}} />
										</div>
									)}
								</Card>
							))}
						</div>
						<Modal open={!!(draft || confirmation)} onClose={closeEditor} dismissable={!busy} size="md">
							<ModalHeader title={modalTitle} subtitle={guildName} />
							<ModalBody>
								{confirmation ? (
									<div className="form-stack">
										<div className="test-bot-identity">
											{avatar(confirmation.draft.botId.trim(), confirmation.draft.botName)}
											<Text variant="text-sm/semibold">{confirmation.draft.botName} ({confirmation.draft.botId})</Text>
										</div>
										{confirmation.action === "retire" ? (
											<Text variant="text-sm/normal">This hides the bot from the active registry without deleting its record or changing Discord.</Text>
										) : (
											<>
												{renderMaintainers(confirmation.draft.maintainers)}
												<Text variant="text-sm/normal">Library: {libraryName(confirmation.draft.libraryId || null)}</Text>
												{confirmation.draft.purpose.trim() && <Text variant="text-sm/normal">Purpose: {confirmation.draft.purpose.trim()}</Text>}
											</>
										)}
									</div>
								) : draft && (
									<div className="form-stack">
										{draft.revision !== null ? (
											<div className="test-bot-identity">
												{avatar(draft.botId, draft.botName)}
												<div>
													<Text variant="text-sm/semibold">{profiles.has(draft.botId) ? personLabel(draft.botId) : draft.botName}</Text>
													<Text variant="text-sm/normal" color="text-subtle">Bot ID: {draft.botId}</Text>
												</div>
											</div>
										) : manualIds ? (
											<TextInput label="Bot user ID" value={draft.botId} maxLength={20} required
												onChange={(botId) => setDraft({ ...draft, botId })} />
										) : (
											<MemberPicker label="Bot account" members={botCandidates} selected={draft.botId ? [draft.botId] : []}
												onChange={([botId]) => {
													const profile = botId ? profiles.get(botId) : undefined;
													const previous = profiles.get(draft.botId);
													const label = draft.botName;
													setDraft({ ...draft, botId: botId ?? "", botName: profile && (!label || (previous && label === memberName(previous)))
														? memberName(profile).slice(0, 100) : label });
												}} />
										)}
										{draft.botId && renderLocations(draft.botId)}
										<TextInput label="Bot label" value={draft.botName} maxLength={100}
											onChange={(botName) => setDraft({ ...draft, botName })} required />
										{manualIds ? (
											<TextInput label="Maintainer user IDs" value={manualMaintainers} placeholder="Separate IDs with commas or spaces"
												onChange={(value) => {
													setManualMaintainers(value);
													setDraft({ ...draft, maintainers: parseIds(value) });
												}} required />
										) : (
											<MemberPicker label="Maintainers" members={humanCandidates} selected={draft.maintainers} multiple
												onChange={(maintainers) => {
													setDraft({ ...draft, maintainers });
													setManualMaintainers(maintainers.join(", "));
												}} />
										)}
										{draft.maintainers.length > 0 && renderMaintainers(draft.maintainers)}
										{!directory && <Text variant="text-sm/normal" color="text-subtle" role="status">Loading member suggestions…</Text>}
										{directory && !directory.available && <Text variant="text-sm/normal" color="text-subtle">Member suggestions aren’t available for this server. You can enter IDs instead.</Text>}
										<Checkbox label="Enter Discord IDs manually" checked={manualIds} onChange={setManualIds} />
										<Select<string> label="Library (optional)" value={draft.libraryId}
											options={[{ label: "No library", value: "" }, ...snapshot.libraries.map((library) => ({ label: library.name, value: library.id })),
												...(draft.libraryId && !snapshot.libraries.some((library) => library.id === draft.libraryId)
													? [{ label: "Unavailable library (keep link)", value: draft.libraryId }] : [])]}
											onChange={(libraryId) => setDraft({ ...draft, libraryId })} />
										<TextInput label="Purpose (optional)" value={draft.purpose} maxLength={500}
											onChange={(purpose) => setDraft({ ...draft, purpose })} />
									</div>
								)}
								{dialogError && <Text variant="text-sm/medium" color="none" tag="p" role="alert" className="activity-dialog-error">{dialogError}</Text>}
							</ModalBody>
							<ModalActionBar actions={confirmation ? [
								{ text: confirmation.action === "retire" ? "Cancel" : "Back", variant: "secondary", disabled: busy, onClick: closeConfirmation },
								{ text: confirmation.action === "retire" ? "Retire bot" : "Save bot",
									variant: confirmation.action === "retire" ? "critical-primary" : "primary", disabled: busy, loading: busy, onClick: () => void apply() },
							] : [
								{ text: "Cancel", variant: "secondary", onClick: closeEditor },
								{ text: "Review changes", variant: "primary", disabled: !canReview,
									onClick: () => { if (draft && canReview) setConfirmation({ draft, action: "save" }); } },
							]} />
						</Modal>
					</>
				)}
			</div>
		</details>
	);
}
