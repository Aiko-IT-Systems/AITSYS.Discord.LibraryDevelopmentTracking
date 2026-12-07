import { useState, useId, useRef, useEffectEvent, useEffect, useMemo } from "react";
import {
	type RegistrySnapshot,
	type Draft,
	type Confirmation,
	type MemberDirectory,
	type RosterPreview,
	endpoint,
	emptyPeople,
	type RosterImport,
	type RegistryBot,
	type RegistryMember,
	memberName,
	validId,
	emptyDraft,
	toDraft,
	parseIds,
} from "./model";
import type { ActivityJsonFetcher } from "../../activity/request-types";
import { describeActivityError } from "../../activity/http";
import { openActivityLink } from "../../activity/discord-actions";
import { ViewerAvatar } from "../../activity/viewer-avatar";
import {
	Text,
	Select,
	SearchBar,
	Button,
	Card,
	Switch,
	Chip,
	Modal,
	ModalHeader,
	ModalBody,
	ModalActionBar,
	TextInput,
	Combobox,
	Checkbox,
	ChevronSmallDownIcon,
	PencilIcon,
	RefreshIcon,
} from "@discord/mana";
import { ActionTooltipButton } from "../../action-tooltip-button";
import { BotImportIcon } from "../../icons";
import { MemberPicker, LibraryPicker } from "./pickers";

export function TestBotRegistryPanel({ readOnly, fetchActivityJson, onError, onSuccess }: {
	readOnly: boolean;
	fetchActivityJson: ActivityJsonFetcher;
	onError: (cause: unknown, title: string) => void;
	onSuccess?: (message: string) => void;
}) {
	const [snapshot, setSnapshot] = useState<RegistrySnapshot | null>(null);
	const [guildId, setGuildId] = useState("");
	const [query, setQuery] = useState("");
	const [showRetired, setShowRetired] = useState(false);
	const [expandedBot, setExpandedBot] = useState<{ guildId: string; botId: string } | null>(null);
	const registryId = useId();
	const maintainerLabelId = useId();
	const [draft, setDraft] = useState<Draft | null>(null);
	const [confirmation, setConfirmation] = useState<Confirmation | null>(null);
	const [removal, setRemoval] = useState<{ guildId: string; guildName: string; botId: string; botName: string; integrationId: string } | null>(null);
	const [removalError, setRemovalError] = useState("");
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
			onError(cause, "Couldn't load the bot registry");
		} finally {
			activeRequest.current = false;
			setBusy(false);
		}
	}

	async function removeIntegration() {
		if (!removal || removal.guildId !== guildId || readOnly || activeRequest.current) return;
		activeRequest.current = true;
		setBusy(true);
		setRemovalError("");
		let refreshGuild = "";
		try {
			const { guildId: selected, botId, integrationId, guildName: server } = removal;
			const result = await fetchActivityJson<{ simulated: boolean; retired: boolean; channelCleanupIncomplete?: boolean }>(endpoint + "/remove-integration", {
				method: "POST",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify({ guildId: selected, botId, integrationId }),
			});
			setRemoval(null);
			refreshGuild = selected;
			onSuccess?.(result.simulated ? "Removal previewed. No Discord changes were made."
				: result.channelCleanupIncomplete ? `Bot kicked from ${server}, but channel cleanup was incomplete.`
				: result.retired ? `Bot removed from ${server} and retired.` : `Bot removed from ${server}.`);
		} catch (cause) {
			setRemovalError(describeActivityError(cause));
		} finally {
			activeRequest.current = false;
			setBusy(false);
		}
		if (refreshGuild) await load(refreshGuild);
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
			const { botProfile, ...updated } = await fetchActivityJson<RegistryBot & { botProfile?: RegistryMember | null }>(endpoint, {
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
				people: [...profiles.values(), ...(botProfile && !profiles.has(updated.botId) ? [botProfile] : [])]
					.filter((profile) => (current.people ?? emptyPeople).some((person) => person.id === profile.id)
						|| profile.id === updated.botId || updated.maintainerIds.includes(profile.id)),
				bots: [...current.bots.filter((bot) => bot.botId !== updated.botId), updated],
				botGuilds: { ...current.botGuilds, [updated.botId]: cachedGuildIds(updated.botId) },
			}));
			setDraft(null);
			setConfirmation(null);
			setDirectory(null);
			onSuccess?.(action === "restore" ? "Bot restored." : action === "retire" ? "Bot retired."
				: pending.revision === null ? "Bot registered." : "Bot updated.");
		} catch (cause) {
			setDialogError(describeActivityError(cause, "Couldn't apply the bot change."));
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
	const serverBots = useMemo(() => snapshot?.bots.filter((bot) => showRetired === !!bot.retiredAt) ?? [], [snapshot, showRetired]);
	const missingMaintainers = serverBots.filter((bot) => bot.maintainerIds.length === 0).length;
	const visibleBots = serverBots.filter((bot) =>
		[botDisplayName(bot.botId), bot.botId, ...bot.maintainerIds, bot.purpose ?? "", libraryName(bot.libraryId),
			...[bot.botId, ...bot.maintainerIds].flatMap((id) => {
				const person = profiles.get(id);
				return person ? [person.username, memberName(person)] : [];
			})].some((value) => value.toLowerCase().includes(term)))
		.sort((left, right) => Number(!!left.retiredAt) - Number(!!right.retiredAt) || botDisplayName(left.botId).localeCompare(botDisplayName(right.botId)));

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

	const renderMaintainers = (ids: string[], showLabel = true) => (
		<div className="test-bot-maintainers">
			{showLabel && <Text variant="text-sm/normal" tag="span">{ids.length ? "Maintainers:" : "Maintainers: None assigned"}</Text>}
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
	const canReview = draft && validId(draft.botId.trim())
		&& draft.maintainers.length <= 10 && draft.maintainers.every(validId);
	const modalTitle = confirmation
		? confirmation.action === "retire" ? "Retire bot?" : confirmation.action === "restore" ? "Restore bot?" : "Confirm bot details"
		: draft?.revision === null ? "Register a bot" : "Edit bot";
	const closeConfirmation = () => {
		if (activeRequest.current) return;
		if (confirmation?.action !== "save") closeEditor();
		else {
			setConfirmation(null);
			setDialogError("");
		}
	};

	const loadInitial = useEffectEvent(load);
	useEffect(() => { void loadInitial(); }, []);

	return (
		<section className="admin-content-section" aria-label="Bot Registry">
			<header className="admin-content-section-heading">
				<Text variant="heading-lg/semibold" tag="h2">Bot Registry</Text>
			</header>
			<div className="admin-access-content test-bot-registry" aria-busy={busy}>
				<Text variant="text-sm/normal" color="text-secondary">Keep track of bots, who maintains them, and what they’re testing.</Text>
				{snapshot && !snapshot.guilds.length && <Text variant="text-sm/normal">No registry servers are configured.</Text>}
				{snapshot && snapshot.guilds.length > 0 && (
					<>
						<div className="admin-list-tools test-bot-toolbar">
							<Select<string> label="Registry server" value={guildId} disabled={busy || !!draft || !!confirmation || !!removal}
								options={snapshot.guilds.map((guild) => ({ label: guild.name, value: guild.id }))}
								onChange={(value) => { setQuery(""); setExpandedBot(null); void load(value); }} />
							<div className="admin-feature-search">
								<SearchBar query={query} size="md" placeholder="Search bots, maintainers or libraries"
									aria-label="Search bots" onChange={setQuery} />
							</div>
							<ActionTooltipButton aria-label="Refresh bots" tooltip="Refresh bots" variant="secondary" size="md"
								icon={RefreshIcon} loading={busy} disabled={!!draft || !!confirmation} onClick={() => void load()} />
							<Button text="Import bots from server" icon={BotImportIcon} size="md" variant="secondary"
								loading={readingRoster} disabled={readOnly || !snapshot.importAvailable || busy || !!draft || !!confirmation || !!importPreview}
								onClick={() => void previewImport()} />
							<Button text="Register bot" size="md" variant={draft || confirmation || importPreview ? "secondary" : "primary"}
								disabled={readOnly || busy || !guildId || !!draft || !!confirmation || !!importPreview} onClick={() => openEditor(emptyDraft)} />
						</div>
						{!readOnly && snapshot.importAvailable === false && <Text variant="text-sm/normal" color="text-secondary">Roster import needs a live Discord connection and is unavailable in design preview.</Text>}
						{!showRetired && suggestions.length > 0 && (
							<details className="tracker-media-details">
								<summary className="tracker-media-summary">
									<Text variant="text-sm/semibold" tag="span">Suggested registrations ({suggestions.length})</Text>
									<ChevronSmallDownIcon className="tracker-media-chevron" size={20} aria-hidden="true" />
								</summary>
								<div className="test-bot-list test-bot-suggestions" role="region" aria-label="Suggested bots" tabIndex={0}>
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
											<Button text="Review bot" size="sm" variant="secondary" disabled={readOnly || busy || !!draft || !!confirmation}
												onClick={() => openEditor({ ...emptyDraft, botId: hint.botId })} />
										</Card>;
									})}
								</div>
							</details>
						)}
						<div className="test-bot-list-tools">
							<div className="test-bot-counts" role="status">
								<Text variant="text-sm/semibold" tag="span">
									{serverBots.length} {showRetired ? "retired" : "active"} {serverBots.length === 1 ? "bot" : "bots"}
								</Text>
								<span aria-hidden="true">·</span>
								<Text variant="text-sm/normal" color="text-secondary" tag="span">{missingMaintainers} without a maintainer</Text>
							</div>
							<Switch label="Show retired bots" checked={showRetired} onChange={(value) => { setShowRetired(value); setExpandedBot(null); }} />
						</div>
						{!visibleBots.length && !busy && <Text variant="text-sm/normal">{query ? "No bots match this search." : showRetired ? "No retired bots listed here." : "No active bots listed here."}</Text>}
						<div key={guildId + ":" + showRetired} className="test-bot-list" role="region" aria-label="Bot results" tabIndex={0}>
							{visibleBots.map((bot) => {
								const name = botDisplayName(bot.botId);
								const registrationGuildId = bot.registrationGuildId;
								const registeredElsewhere = !!registrationGuildId && registrationGuildId !== guildId;
								const registrationServer = snapshot.guilds.find((guild) => guild.id === bot.registrationGuildId)?.name;
								const isExpanded = expandedBot?.guildId === guildId && expandedBot.botId === bot.botId;
								const detailsId = registryId + "-details-" + bot.botId;
								const locations = guildLocations(bot.botId);
								const appChannels = snapshot.appChannels?.[bot.botId] ?? [];
								const installerId = installerHints.get(bot.botId)?.installerId ?? snapshot.integrationInstallers?.[bot.botId];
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
											<ChevronSmallDownIcon className="tracker-media-chevron" size={20} aria-hidden="true" />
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
												<div className="test-bot-fact-wide">
													<dt>App channels in this server</dt>
													<dd>{snapshot.appChannels == null ? "Unavailable" : appChannels.length === 0 ? "None visible" :
														<div className="test-bot-counts">{appChannels.map((channel) => {
															if (channel.preview)
																return <button key={channel.id} type="button" className="test-bot-channel-link"
																	onClick={() => onSuccess?.("This is a sample channel. Live channel links open in Discord.")}>#{channel.name}</button>;
															const href = "https://discord.com/channels/" + guildId + "/" + channel.id;
															return <a key={channel.id} className="test-bot-channel-link" href={href} target="_blank" rel="noopener noreferrer"
																onClick={(event) => {
																	if (event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
																	event.preventDefault();
																	void openActivityLink(href).catch((cause) => onError(cause, "Couldn't open the app channel"));
																}}>#{channel.name}</a>;
														})}</div>}</dd>
												</div>
												{registeredElsewhere && registrationServer && <div>
													<dt>Registered in</dt>
													<dd>{registrationServer}</dd>
												</div>}
												{installerId && <div>
													<dt>Added by</dt>
													<dd className="test-bot-identity">{avatar(installerId, "Discord user " + installerId)} {personLabel(installerId)}</dd>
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
											<div className="test-bot-actions">
												{registeredElsewhere ? (
													<Button text="Open registration server" variant="secondary" size="sm" disabled={busy || !!draft || !!confirmation}
														onClick={() => {
															setQuery(bot.botId);
															setExpandedBot({ guildId: registrationGuildId, botId: bot.botId });
															void load(registrationGuildId);
														}} />
												) : (<>
													{!bot.retiredAt && <ActionTooltipButton aria-label={"Edit " + name} tooltip="Edit bot" icon={PencilIcon}
														variant="secondary" size="sm" disabled={readOnly || busy || !!draft || !!confirmation} onClick={() => openEditor(toDraft(bot))} />}
													<Button text={bot.retiredAt ? "Restore" : "Retire"} variant="secondary" size="sm" disabled={readOnly || busy || !!draft || !!confirmation}
														onClick={() => {
															setDialogError("");
															setConfirmation({ draft: toDraft(bot), action: bot.retiredAt ? "restore" : "retire" });
														}} />
												</>)}
												{snapshot?.integrationRemovalTargets?.[bot.botId] && <Button text="Remove bot" variant="critical-primary" size="sm"
													disabled={readOnly || busy || !!draft || !!confirmation || !!removal || !!importPreview} onClick={() => {
														const integrationId = snapshot?.integrationRemovalTargets?.[bot.botId];
														if (!guildId || !integrationId) return;
														setRemovalError("");
														setRemoval({ guildId, guildName, botId: bot.botId, botName: name, integrationId });
													}} />}
											</div>
										</div>
									</Card>
								);
							})}
						</div>
						<Modal open={removal !== null} onClose={() => { if (!activeRequest.current) setRemoval(null); }} dismissable={!busy} size="md">
							<ModalHeader title="Remove bot?" subtitle={removal?.guildName} />
							<ModalBody>
								{removal && <div className="form-stack">
									<Text variant="text-sm/normal">Kick {removal.botName} from {removal.guildName} and delete channels Discord links to its app? Other servers won’t be affected.</Text>
									{removalError && <Text variant="text-sm/medium" color="none" tag="p" role="alert" className="activity-dialog-error">{removalError}</Text>}
								</div>}
							</ModalBody>
							<ModalActionBar actions={[
								{ text: "Cancel", variant: "secondary", disabled: busy, onClick: () => setRemoval(null) },
								{ text: "Kick and clean up", variant: "critical-primary", disabled: readOnly || busy || removal?.guildId !== guildId,
									loading: busy, onClick: () => void removeIntegration() },
							]} />
						</Modal>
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
											<TextInput label="Maintainer user IDs (optional)" value={manualMaintainers} placeholder="Separate IDs with commas or spaces"
												onChange={(value) => {
													setManualMaintainers(value);
													setDraft({ ...draft, maintainers: parseIds(value) });
												}} />
										) : (
											<div className="test-bot-picker test-bot-maintainer-field" onKeyDown={(event) => {
												// Mana handles Escape for the listbox; don't also dismiss the editor.
												if (event.key === "Escape" && event.defaultPrevented) event.stopPropagation();
											}}>
												<Text id={maintainerLabelId} variant="text-sm/medium" tag="span">Maintainers (optional)</Text>
												<Combobox className="test-bot-maintainer-combobox" multiple aria-labelledby={maintainerLabelId}
													placeholder="Search by name or username" value={draft.maintainers}
													options={[...new Set([...draft.maintainers, ...humanCandidates.map((person) => person.id)])].map((id) => {
														const person = profiles.get(id);
														const name = personLabel(id);
														return { value: id, label: person && name !== person.username ? name + " (@" + person.username + ")" : name,
															disabled: draft.maintainers.length >= 10 && !draft.maintainers.includes(id) };
													})}
													onChange={(value) => {
														if (!Array.isArray(value) || value.length > 10) return;
														setDraft({ ...draft, maintainers: value });
														setManualMaintainers(value.join(", "));
													}} />
												{draft.maintainers.length >= 10 && <Text variant="text-xs/normal" color="text-secondary">10 maintainers selected</Text>}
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
		</section>
	);
}
