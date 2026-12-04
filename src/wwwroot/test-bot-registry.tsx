import { useEffect, useEffectEvent, useId, useMemo, useRef, useState } from "react";
import { Button, Card, Checkbox, Chip, Modal, ModalActionBar, ModalBody, ModalHeader, SearchBar, Select, Switch, TagGroup, Text, TextInput } from "@discord/mana";
import { ActionTooltipButton } from "./action-tooltip-button";
import { describeActivityError } from "./auth";
import { ViewerAvatar } from "./functions";
import { BotImportIcon, EditIcon, RefreshIcon } from "./icons";

type RegistryOption = { id: string; name: string };
type RegistryMember = { id: string; username: string; displayName?: string | null; avatarHash?: string | null; isBot: boolean };
type MemberDirectory = { members: RegistryMember[]; available: boolean; botGuilds?: Record<string, string[]> };
type RegistryBot = {
	botId: string;
	registrationGuildId?: string;
	maintainerIds: string[];
	purpose: string | null;
	libraryId: string | null;
	updatedAt: string;
	retiredAt: string | null;
	lastSeenAt: string | null;
	revision: number;
};
type JoinHint = { botId: string; installerId: string; joinedAt: string };
type RosterPreview = { guildId: string; bots: RegistryMember[] };
type RosterImport = { added: number; skipped: number };
type RegistrySnapshot = {
	guilds: RegistryOption[];
	libraries: RegistryOption[];
	bots: RegistryBot[];
	people?: RegistryMember[];
	suggestions?: JoinHint[];
	recentInstallerHints?: JoinHint[];
	importAvailable?: boolean;
	botGuilds?: Record<string, string[]>;
};
type Draft = {
	botId: string;
	maintainers: string[];
	purpose: string;
	libraryId: string;
	revision: number | null;
};
type Confirmation = { draft: Draft; action: "save" | "retire" | "restore" };
type ActivityFetch = <T>(input: RequestInfo | URL, init?: RequestInit) => Promise<T>;

const endpoint = "/api/admin/tracker/test-bots";
const emptyDraft: Draft = { botId: "", maintainers: [], purpose: "", libraryId: "", revision: null };
const emptyPeople: RegistryMember[] = [];
const emptyIds: string[] = [];
const toDraft = (bot: RegistryBot): Draft => ({
	botId: bot.botId,
	maintainers: bot.maintainerIds,
	purpose: bot.purpose ?? "",
	libraryId: bot.libraryId ?? "",
	revision: bot.revision,
});
const memberName = (member: RegistryMember) => member.displayName?.trim() || member.username;
const parseIds = (input: string) => [...new Set(input.trim().split(/[\s,]+/).filter(Boolean))];
const validId = (id: string) => /^[1-9]\d{0,19}$/.test(id) && BigInt(id) <= 18446744073709551615n;

type PickerOption = { value: string; label: string };

function RegistrySearchPicker({ label, selected, selectedLabel, placeholder, disabled = false, findOptions, onChange }: {
	label: string;
	selected: string;
	selectedLabel: string;
	placeholder: string;
	disabled?: boolean;
	findOptions: (term: string) => PickerOption[];
	onChange: (id: string) => void;
}) {
	// Keep the input and filtering on the same query so async options never write to the field.
	const [query, setQuery] = useState<string | null>(null);
	const [highlightedId, setHighlightedId] = useState<string | null>(null);
	const listboxId = useId();
	const listRef = useRef<HTMLUListElement>(null);
	const open = query !== null && !disabled;
	const options = open ? findOptions(query.trim().toLowerCase()) : [];
	const activeOption = options.find((option) => option.value === highlightedId) ?? options[0];
	const getOptionId = (id: string) => listboxId + "-" + id;

	useEffect(() => {
		const list = listRef.current;
		if (!list || !highlightedId || activeOption?.value !== highlightedId) return;
		const option = document.getElementById(listboxId + "-" + highlightedId);
		if (!option) return;
		const bounds = option.getBoundingClientRect();
		const viewport = list.getBoundingClientRect();
		if (bounds.top < viewport.top) list.scrollTop += bounds.top - viewport.top;
		else if (bounds.bottom > viewport.bottom) list.scrollTop += bounds.bottom - viewport.bottom;
	}, [activeOption?.value, highlightedId, listboxId]);

	function startSearch() {
		setQuery((current) => current ?? "");
	}

	function closeSearch() {
		setQuery(null);
		setHighlightedId(null);
	}

	function select(id: string) {
		closeSearch();
		onChange(id);
	}

	return (
		<div className="test-bot-picker">
			<TextInput aria-label={label} role="combobox" aria-autocomplete="list" aria-expanded={open}
				aria-controls={open ? listboxId : undefined}
				aria-activedescendant={open && activeOption ? getOptionId(activeOption.value) : undefined}
				autoComplete="off" disabled={disabled} fullWidth value={query ?? selectedLabel}
				placeholder={placeholder}
				onFocus={startSearch} onClick={startSearch} onBlur={closeSearch}
				onChange={(value) => {
					if (listRef.current) listRef.current.scrollTop = 0;
					setQuery(value);
					setHighlightedId(null);
				}}
				onKeyDown={(event) => {
					if (event.nativeEvent.isComposing || event.nativeEvent.keyCode === 229) return;
					if (event.key === "Escape" && open) {
						event.preventDefault();
						event.stopPropagation();
						closeSearch();
					} else if (event.key === "ArrowDown" || event.key === "ArrowUp") {
						event.preventDefault();
						if (!open) startSearch();
						else if (options.length) {
							const index = options.findIndex((option) => option.value === activeOption?.value);
							const next = (index + (event.key === "ArrowDown" ? 1 : -1) + options.length) % options.length;
							setHighlightedId(options[next].value);
						}
					} else if (event.key === "Enter" && open && activeOption) {
						event.preventDefault();
						select(activeOption.value);
					}
				}} />
			{open && <ul id={listboxId} ref={listRef} role="listbox" aria-label={label}
				className="mana-combobox-popout test-bot-picker-options"
				onMouseDown={(event) => { if ((event.target as Element).closest('[role="option"]')) event.preventDefault(); }}>
				{options.length ? options.map((option) => (
					<li key={option.value} id={getOptionId(option.value)} role="option"
						aria-selected={option.value === selected} className="mana-combobox-option"
						data-active={option.value === activeOption?.value ? "" : undefined}
						onClick={() => select(option.value)}>
						<span className="test-bot-option-label">{option.label}</span>
					</li>
				)) : <li role="presentation" className="mana-combobox-empty">No matches</li>}
			</ul>}
		</div>
	);
}

function MemberPicker({ label, members, selected = "", excluded = emptyIds, disabled = false, onChange }: {
	label: string;
	members: RegistryMember[];
	selected?: string;
	excluded?: string[];
	disabled?: boolean;
	onChange: (id: string) => void;
}) {
	const selectedPerson = selected ? members.find((person) => person.id === selected) : undefined;
	const selectedLabel = selectedPerson ? memberName(selectedPerson) : selected;
	function findMembers(term: string) {
		const excludedIds = new Set(excluded);
		const results: PickerOption[] = [];
		for (const person of members) {
			if (excludedIds.has(person.id)) continue;
			const name = memberName(person);
			const username = person.username && name !== person.username ? " (@" + person.username + ")" : "";
			const named = name + username;
			const matchesName = named.toLowerCase().includes(term);
			const matchesId = !!term && person.id.includes(term);
			if (matchesName || matchesId)
				results.push({ value: person.id, label: matchesId && !matchesName ? named + " · " + person.id : named });
			if (results.length >= 30) break;
		}
		return results;
	}

	return <RegistrySearchPicker label={label} selected={selected} selectedLabel={selectedLabel} disabled={disabled}
		placeholder={disabled ? "10 maintainers selected" : "Search by name, username or ID"}
		findOptions={findMembers} onChange={onChange} />;
}

function LibraryPicker({ libraries, selected, onChange }: {
	libraries: RegistryOption[];
	selected: string;
	onChange: (id: string) => void;
}) {
	const selectedLibrary = libraries.find((library) => library.id === selected);
	const unavailableLabel = "Unavailable library (keep link)";
	const emptyOption = { value: "", label: "No library" };
	const options = [emptyOption, ...libraries.map(({ id, name }) => ({ value: id, label: name }))];
	if (selected && !selectedLibrary) options.push({ value: selected, label: unavailableLabel });

	return (
		<div className="test-bot-picker">
			<Text variant="text-sm/medium" tag="span">Library (optional)</Text>
			<RegistrySearchPicker label="Library (optional)" selected={selected}
				selectedLabel={selectedLibrary?.name ?? (selected ? unavailableLabel : "")}
				placeholder="Search libraries" onChange={onChange}
				findOptions={(term) => options.filter((option) => option.label.toLowerCase().includes(term))} />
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
	const [expandedBot, setExpandedBot] = useState<{ guildId: string; botId: string } | null>(null);
	const registryId = useId();
	const [draft, setDraft] = useState<Draft | null>(null);
	const [confirmation, setConfirmation] = useState<Confirmation | null>(null);
	const [directory, setDirectory] = useState<MemberDirectory | null>(null);
	const [manualIds, setManualIds] = useState(false);
	const [manualMaintainers, setManualMaintainers] = useState("");
	const [dialogError, setDialogError] = useState("");
	const [busy, setBusy] = useState(false);
	const [readingRoster, setReadingRoster] = useState(false);
	const [importPreview, setImportPreview] = useState<RosterPreview | null>(null);
	const [importError, setImportError] = useState("");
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

	async function previewImport() {
		if (!guildId || activeRequest.current) return;
		activeRequest.current = true;
		setBusy(true);
		setReadingRoster(true);
		setImportError("");
		try {
			const result = await fetchActivityJson<RosterPreview>(endpoint + "/import?" + new URLSearchParams({ guildId }));
			if (result.guildId === guildId) setImportPreview(result);
		} catch (cause) {
			onError(cause, "Couldn't load the server's bot roster");
		} finally {
			activeRequest.current = false;
			setBusy(false);
			setReadingRoster(false);
		}
	}

	async function applyImport() {
		if (!importPreview?.bots.length || activeRequest.current) return;
		const preview = importPreview;
		activeRequest.current = true;
		setBusy(true);
		setImportError("");
		let result: RosterImport | null = null;
		try {
			result = await fetchActivityJson<RosterImport>(endpoint + "/import", {
				method: "POST",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify({ guildId: preview.guildId, botIds: preview.bots.map((bot) => bot.id) }),
			});
			setImportPreview(null);
			setShowRetired(false);
			setExpandedBot(null);
			setQuery("");
		} catch (cause) {
			setImportError(describeActivityError(cause, "Couldn't import the bots."));
		} finally {
			activeRequest.current = false;
			setBusy(false);
		}
		if (result) {
			await load(preview.guildId);
			const summary = "Added " + result.added + (result.added === 1 ? " bot." : " bots.");
			onSuccess?.(summary + (result.skipped ? " Skipped " + result.skipped + " no longer eligible." : ""));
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
			onSuccess?.(action === "restore" ? "Test bot restored." : action === "retire" ? "Test bot retired."
				: pending.revision === null ? "Test bot registered." : "Test bot updated.");
		} catch (cause) {
			setDialogError(describeActivityError(cause, "Couldn't apply the test bot change."));
		} finally {
			activeRequest.current = false;
			setBusy(false);
		}
	}

	const guildName = snapshot?.guilds.find((guild) => guild.id === guildId)?.name ?? guildId;
	const libraryName = (id: string | null) => snapshot?.libraries.find((library) => library.id === id)?.name ?? (id ? "Unavailable library" : "No library");
	const botDisplayName = (id: string) => {
		const person = profiles.get(id);
		return (person?.isBot && memberName(person)) || (id ? "Bot " + id : "Unknown bot");
	};
	const personLabel = (id: string) => {
		const member = profiles.get(id);
		return member ? memberName(member) : id;
	};
	const term = query.trim().toLowerCase();
	const visibleBots = snapshot?.bots.filter((bot) => (showRetired === !!bot.retiredAt)
		&& [botDisplayName(bot.botId), bot.botId, ...bot.maintainerIds, bot.purpose ?? "", libraryName(bot.libraryId),
			...[bot.botId, ...bot.maintainerIds].flatMap((id) => {
				const person = profiles.get(id);
				return person ? [person.username, memberName(person)] : [];
			})].some((value) => value.toLowerCase().includes(term)))
		.sort((left, right) => Number(!!left.retiredAt) - Number(!!right.retiredAt) || botDisplayName(left.botId).localeCompare(botDisplayName(right.botId))) ?? [];

	const installerHints = new Map(snapshot?.recentInstallerHints?.map((hint) => [hint.botId, hint]));
	const suggestions = (snapshot?.suggestions ?? []).filter((hint) => !snapshot?.bots.some((bot) => bot.botId === hint.botId)
		&& [botDisplayName(hint.botId), hint.botId, personLabel(hint.installerId)].some((value) => value.toLowerCase().includes(term)));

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
	const maintainerTag = (id: string) => {
		const hash = profiles.get(id)?.avatarHash;
		return { id, label: personLabel(id), accessibilityHint: "Delete to remove", icon: hash ? {
			type: "avatar" as const, src: "https://cdn.discordapp.com/avatars/" + encodeURIComponent(id) + "/" + encodeURIComponent(hash) + ".webp?size=32",
		} : undefined };
	};
	const renderMaintainers = (ids: string[], showLabel = true) => (
		<div className="test-bot-maintainers">
			{showLabel && <Text variant="text-sm/normal" tag="span">Maintainers:</Text>}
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

	const draftSuggestion = draft ? installerHints.get(draft.botId) ?? snapshot?.suggestions?.find((hint) => hint.botId === draft.botId) : undefined;
	const mayLeaveUnassigned = draft?.revision != null && snapshot?.bots.some((bot) => bot.botId === draft.botId && bot.maintainerIds.length === 0);
	const canReview = draft && validId(draft.botId.trim())
		&& (mayLeaveUnassigned || draft.maintainers.length > 0) && draft.maintainers.length <= 10 && draft.maintainers.every(validId);
	const modalTitle = confirmation
		? confirmation.action === "retire" ? "Retire test bot?" : confirmation.action === "restore" ? "Restore test bot?" : "Confirm test bot details"
		: draft?.revision === null ? "Register a test bot" : "Edit test bot";
	const closeConfirmation = () => {
		if (activeRequest.current) return;
		if (confirmation?.action !== "save") closeEditor();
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
								onChange={(value) => { setQuery(""); setExpandedBot(null); void load(value); }} />
							<div className="admin-feature-search">
								<SearchBar query={query} size="md" placeholder="Search bots, maintainers or libraries"
									aria-label="Search test bots" onChange={setQuery} />
							</div>
							<ActionTooltipButton aria-label="Refresh test bots" tooltip="Refresh test bots" variant="secondary" size="md"
								icon={RefreshIcon} loading={busy} disabled={!!draft || !!confirmation} onClick={() => void load()} />
							<Button text="Import bots from server" icon={BotImportIcon} size="md" variant="secondary"
								loading={readingRoster} disabled={!snapshot.importAvailable || busy || !!draft || !!confirmation || !!importPreview}
								onClick={() => void previewImport()} />
							<Button text="Register bot" size="md" variant={draft || confirmation || importPreview ? "secondary" : "primary"}
								disabled={busy || !guildId || !!draft || !!confirmation || !!importPreview} onClick={() => openEditor(emptyDraft)} />
						</div>
						{snapshot.importAvailable === false && <Text variant="text-sm/normal" color="text-secondary">Roster import needs a live Discord connection and is unavailable in design preview.</Text>}
						{!showRetired && suggestions.length > 0 && (
							<details className="tracker-media-details">
								<summary className="tracker-media-summary">
									<Text variant="text-sm/semibold" tag="span">Suggested registrations ({suggestions.length})</Text>
									<svg className="tracker-media-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6" /></svg>
								</summary>
								<div className="test-bot-list test-bot-suggestions" role="region" aria-label="Suggested test bots" tabIndex={0}>
									{suggestions.map((hint) => {
										const name = botDisplayName(hint.botId);
										return <Card className="test-bot-suggestion" key={hint.botId} padding={12}>
											<div className="test-bot-identity">
												{avatar(hint.botId, name)}
												<div>
													<Text variant="text-sm/semibold">{name}</Text>
													<Text variant="text-sm/normal" color="text-secondary">Added by {personLabel(hint.installerId)}</Text>
												</div>
											</div>
											<Button text="Review bot" size="sm" variant="secondary" disabled={busy || !!draft || !!confirmation}
												onClick={() => openEditor({ ...emptyDraft, botId: hint.botId })} />
										</Card>;
									})}
								</div>
							</details>
						)}
						<Switch label="Show retired bots" checked={showRetired} onChange={(value) => { setShowRetired(value); setExpandedBot(null); }} />
						{!visibleBots.length && !busy && <Text variant="text-sm/normal">{query ? "No bots match this search." : showRetired ? "No retired bots listed here." : "No active bots listed here."}</Text>}
						<div key={guildId + ":" + showRetired} className="test-bot-list" role="region" aria-label="Test bot results" tabIndex={0}>
							{visibleBots.map((bot) => {
								const name = botDisplayName(bot.botId);
								const registrationGuildId = bot.registrationGuildId;
								const registeredElsewhere = !!registrationGuildId && registrationGuildId !== guildId;
								const registrationServer = snapshot.guilds.find((guild) => guild.id === bot.registrationGuildId)?.name;
								const isExpanded = expandedBot?.guildId === guildId && expandedBot.botId === bot.botId;
								const detailsId = registryId + "-details-" + bot.botId;
								const locations = guildLocations(bot.botId);
								const join = installerHints.get(bot.botId);
								const shownMaintainers = bot.maintainerIds.slice(0, 4);
								const moreMaintainers = bot.maintainerIds.length - shownMaintainers.length;
								return (
									<Card key={bot.botId} padding={12} className="test-bot-row">
										<div className="test-bot-row-header">
											{avatar(bot.botId, name)}
											<button type="button" className="test-bot-disclosure" aria-label={"Details for " + name}
												aria-expanded={isExpanded} aria-controls={detailsId}
												onClick={() => setExpandedBot(isExpanded ? null : { guildId, botId: bot.botId })}>
												<Text variant="text-md/semibold" tag="span">{name}</Text>
											</button>
											<div className="test-bot-maintainer-preview" role="group" aria-label="Maintainers">
												{shownMaintainers.map((id) => avatar(id, "Discord user " + id))}
												{moreMaintainers > 0 && <span title={moreMaintainers + " more maintainers"}>+{moreMaintainers}</span>}
											</div>
											<svg className="tracker-media-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6" /></svg>
										</div>
										<div id={detailsId} className="test-bot-row-details" hidden={!isExpanded}>
											{bot.retiredAt && <div><Chip text="Retired" /></div>}
											<dl className="test-bot-facts">
												<div>
													<dt>Library</dt>
													<dd>{libraryName(bot.libraryId)}</dd>
												</div>
												<div>
													<dt>Bot ID</dt>
													<dd className="test-bot-snowflake">{bot.botId}</dd>
												</div>
												<div>
													<dt>Last observed</dt>
													<dd>{bot.lastSeenAt ? new Date(bot.lastSeenAt).toLocaleString() : "Not observed yet"}</dd>
												</div>
												<div>
													<dt>Seen in</dt>
													<dd>{locations.length ? locations.join(", ") : "No match in member cache"}</dd>
												</div>
												{registeredElsewhere && registrationServer && <div>
													<dt>Registered in</dt>
													<dd>{registrationServer}</dd>
												</div>}
												{join && <div>
													<dt>Added by</dt>
													<dd className="test-bot-identity">{avatar(join.installerId, "Discord user " + join.installerId)} {personLabel(join.installerId)}</dd>
												</div>}
												<div className="test-bot-fact-wide">
													<dt>Maintainers</dt>
													<dd>{bot.maintainerIds.length ? renderMaintainers(bot.maintainerIds, false) : "None assigned"}</dd>
												</div>
												{bot.purpose && <div className="test-bot-fact-wide">
													<dt>Purpose</dt>
													<dd className="test-bot-purpose">{bot.purpose}</dd>
												</div>}
											</dl>
											{registeredElsewhere ? (
												<div className="test-bot-actions">
													<Button text="Open registration server" variant="secondary" size="sm" disabled={busy || !!draft || !!confirmation}
														onClick={() => {
															setQuery(bot.botId);
															setExpandedBot({ guildId: registrationGuildId, botId: bot.botId });
															void load(registrationGuildId);
														}} />
												</div>
											) : (
												<div className="test-bot-actions">
													{!bot.retiredAt && <ActionTooltipButton aria-label={"Edit " + name} tooltip="Edit test bot" icon={EditIcon}
														variant="secondary" size="sm" disabled={busy || !!draft || !!confirmation} onClick={() => openEditor(toDraft(bot))} />}
													<Button text={bot.retiredAt ? "Restore" : "Retire"} variant="secondary" size="sm" disabled={busy || !!draft || !!confirmation}
														onClick={() => {
															setDialogError("");
															setConfirmation({ draft: toDraft(bot), action: bot.retiredAt ? "restore" : "retire" });
														}} />
												</div>
											)}
										</div>
									</Card>
								);
							})}
						</div>
						<Modal open={importPreview !== null} onClose={() => { if (!activeRequest.current) setImportPreview(null); }} dismissable={!busy} size="md">
							<ModalHeader title="Import bots from server" subtitle={guildName} />
							<ModalBody>
								{importPreview && <div className="form-stack">
									{importPreview.bots.length ? <>
										<Text variant="text-sm/normal">
											Only missing bots will be added. Maintainers are left blank and existing registrations stay untouched.
										</Text>
										<div className="test-bot-list" role="region" aria-label="Bots to import" tabIndex={0}>
											{importPreview.bots.map((bot) => (
												<div className="test-bot-identity" key={bot.id}>
													<ViewerAvatar viewer={bot} className="test-bot-avatar" onError={onError} />
													<Text variant="text-sm/semibold" tag="span">{memberName(bot)}</Text>
												</div>
											))}
										</div>
									</> : <Text variant="text-sm/normal">No missing bots found in this server.</Text>}
									{importError && <Text variant="text-sm/medium" color="none" tag="p" role="alert" className="activity-dialog-error">{importError}</Text>}
								</div>}
							</ModalBody>
							<ModalActionBar actions={importPreview?.bots.length ? [
								{ text: "Cancel", variant: "secondary", disabled: busy, onClick: () => setImportPreview(null) },
								{ text: "Import " + importPreview.bots.length + (importPreview.bots.length === 1 ? " bot" : " bots"),
									variant: "primary", disabled: busy, loading: busy, onClick: () => void applyImport() },
							] : [{ text: "Okay", variant: "secondary", onClick: () => setImportPreview(null) }]} />
						</Modal>
						<Modal open={!!(draft || confirmation)} onClose={closeEditor} dismissable={!busy} size="md">
							<ModalHeader title={modalTitle} subtitle={guildName} />
							<ModalBody>
								{confirmation ? (
									<div className="form-stack">
										<div className="test-bot-identity">
											{avatar(confirmation.draft.botId.trim(), botDisplayName(confirmation.draft.botId.trim()))}
											<Text variant="text-sm/semibold">{botDisplayName(confirmation.draft.botId.trim())}</Text>
										</div>
										<Text variant="text-sm/normal" color="text-subtle">Bot ID: {confirmation.draft.botId}</Text>
										{confirmation.action === "retire" ? (
											<Text variant="text-sm/normal">This hides the bot from the active registry without deleting its record or changing Discord.</Text>
										) : confirmation.action === "restore" ? (
											<Text variant="text-sm/normal">This returns the bot to the active registry and keeps its existing details and history.</Text>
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
												{avatar(draft.botId, botDisplayName(draft.botId))}
												<div>
													<Text variant="text-sm/semibold">{botDisplayName(draft.botId)}</Text>
													<Text variant="text-sm/normal" color="text-subtle">Bot ID: {draft.botId}</Text>
												</div>
											</div>
										) : manualIds ? (
											<TextInput label="Bot user ID" value={draft.botId} maxLength={20} required
												onChange={(botId) => setDraft({ ...draft, botId })} />
										) : (
											<div className="test-bot-picker">
												<Text variant="text-sm/medium" tag="span">Bot account</Text>
												<MemberPicker label="Bot account" members={botCandidates} selected={draft.botId}
													onChange={(botId) => setDraft({ ...draft, botId })} />
											</div>
										)}
										{draft.botId && renderLocations(draft.botId)}
										{draftSuggestion && (
											<div className="test-bot-identity">
												<Text variant="text-sm/normal" color="text-secondary">
													Discord shows {personLabel(draftSuggestion.installerId)} added this bot. Check who maintains it before saving.
												</Text>
												{validId(draftSuggestion.installerId) && draft.maintainers.length < 10
													&& !draft.maintainers.includes(draftSuggestion.installerId) && (
														<Button text="Use installer" size="sm" variant="secondary" onClick={() => {
															const maintainers = [...draft.maintainers, draftSuggestion.installerId];
															setDraft({ ...draft, maintainers });
															setManualMaintainers(maintainers.join(", "));
														}} />
													)}
											</div>
										)}
										{manualIds ? (
											<TextInput label="Maintainer user IDs" value={manualMaintainers} placeholder="Separate IDs with commas or spaces"
												onChange={(value) => {
													setManualMaintainers(value);
													setDraft({ ...draft, maintainers: parseIds(value) });
												}} required />
										) : (
											<div className="test-bot-picker">
												<Text variant="text-sm/medium" tag="span">Maintainers</Text>
												{draft.maintainers.length > 0 && <TagGroup label="Selected maintainers" layout="inline" className="test-bot-tags"
													items={draft.maintainers.map(maintainerTag)} onRemove={(ids) => {
														const maintainers = draft.maintainers.filter((id) => !ids.includes(id));
														setDraft({ ...draft, maintainers });
														setManualMaintainers(maintainers.join(", "));
													}} />}
												<MemberPicker label="Add maintainer" members={humanCandidates} excluded={draft.maintainers}
													disabled={draft.maintainers.length >= 10} onChange={(id) => {
														const maintainers = [...new Set([...draft.maintainers, id])];
														setDraft({ ...draft, maintainers });
														setManualMaintainers(maintainers.join(", "));
													}} />
											</div>
										)}
										{!directory && <Text variant="text-sm/normal" color="text-subtle" role="status">Loading member suggestions…</Text>}
										{directory && !directory.available && <Text variant="text-sm/normal" color="text-subtle">Member suggestions aren’t available for this server. You can enter IDs instead.</Text>}
										<Checkbox label="Enter Discord IDs manually" checked={manualIds} onChange={setManualIds} />
										<LibraryPicker libraries={snapshot.libraries} selected={draft.libraryId}
											onChange={(libraryId) => setDraft({ ...draft, libraryId })} />
										<TextInput label="Purpose (optional)" value={draft.purpose} maxLength={500}
											onChange={(purpose) => setDraft({ ...draft, purpose })} />
									</div>
								)}
								{dialogError && <Text variant="text-sm/medium" color="none" tag="p" role="alert" className="activity-dialog-error">{dialogError}</Text>}
							</ModalBody>
							<ModalActionBar actions={confirmation ? [
								{ text: confirmation.action === "save" ? "Back" : "Cancel", variant: "secondary", disabled: busy, onClick: closeConfirmation },
								{ text: confirmation.action === "retire" ? "Retire bot" : confirmation.action === "restore" ? "Restore bot" : "Save bot",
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
