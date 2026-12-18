import { StreamerRedaction, useStreamerMode } from "../../activity/streamer-mode";
import { ActivitySectionHeading } from "../../activity/activity-heading";
import { useState, useId, useEffectEvent, useEffect, useMemo, useRef } from "react";
import { appChannelEligibilityLabel } from "./model";
import { emptyRegistryDraft, isDiscordSnowflake, memberName, toRegistryDraft } from "./model";
import type { ActivityJsonFetcher } from "../../activity/request-types";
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
	ChevronSmallDownIcon,
	PencilIcon,
	RefreshIcon,
} from "@discord/mana";
import { ActionTooltipButton } from "../../action-tooltip-button";
import { BotImportIcon } from "../../icons";
import { useRegistryRoster } from "./use-registry-roster";
import { RegistryEditorDialog, useRegistryEditor } from "./registry-editor";
import { RegistryImportDialog, useRegistryImport } from "./registry-import";
import { RegistryRemovalDialog, useRegistryRemoval } from "./registry-removal";

export function TestBotRegistryPanel({
	readOnly,
	initialGuildId,
	initialBotId,
	fetchActivityJson,
	onError,
	onSuccess,
}: {
	readOnly: boolean;
	initialGuildId?: string | null;
	initialBotId?: string;
	fetchActivityJson: ActivityJsonFetcher;
	onError: (cause: unknown, title: string) => void;
	onSuccess?: (message: string) => void;
}) {
	const streamerMode = useStreamerMode();
	const [query, setQuery] = useState(initialBotId ?? "");
	const [showRetired, setShowRetired] = useState(false);
	const [expandedBot, setExpandedBot] = useState<{
		guildId: string;
		botId: string;
	} | null>(
		initialGuildId && initialBotId
			? { guildId: initialGuildId, botId: initialBotId }
			: null,
	);
	const shouldFocusInitialBot = useRef(Boolean(initialGuildId && initialBotId));
	const initialBotDisclosure = useRef<HTMLButtonElement>(null);
	const registryId = useId();
	const roster = useRegistryRoster(fetchActivityJson, onError, initialGuildId);
	const { guildId, snapshot, setSnapshot, requestGate } = roster;
	const { busy } = requestGate;
	const editor = useRegistryEditor({
		guildId,
		snapshot,
		setSnapshot,
		fetchActivityJson,
		requestGate,
		onSuccess,
	});
	const {
		draft,
		confirmation,
		profiles,
		cachedGuildIds,
		openEditor,
		confirmStatusChange,
	} = editor;
	const load = (id?: string) => roster.load(id, editor.clearDirectory);
	const removal = useRegistryRemoval({
		guildId,
		readOnly,
		fetchActivityJson,
		requestGate,
		load,
		onSuccess,
	});
	const importer = useRegistryImport({
		guildId,
		fetchActivityJson,
		requestGate,
		onError,
		async onImported(server, result) {
			setShowRetired(false);
			setExpandedBot(null);
			setQuery("");
			await load(server);
			const summary =
				"Added " +
				result.added +
				(result.added === 1 ? " bot." : " bots.");
			onSuccess?.(
				summary +
					(result.skipped
						? " Skipped " + result.skipped + " no longer eligible."
						: ""),
			);
		},
	});

	const guildName =
		snapshot?.guilds.find((guild) => guild.id === guildId)?.name ?? guildId;
	const libraryName = (id: string | null) =>
		snapshot?.libraries.find((library) => library.id === id)?.name ??
		(id ? "Unavailable library" : "No library");
	const botDisplayName = (id: string) => {
		const person = profiles.get(id);
		return (
			(person?.isBot && memberName(person)) ||
			(id && !streamerMode ? "Bot " + id : "Unknown bot")
		);
	};
	const personLabel = (id: string) => {
		const member = profiles.get(id);
		return member ? memberName(member) : id;
	};
	const term = query.trim().toLowerCase();
	const serverBots = useMemo(
		() =>
			snapshot?.bots.filter((bot) => showRetired === !!bot.retiredAt) ??
			[],
		[snapshot, showRetired],
	);
	const missingMaintainers = serverBots.filter(
		(bot) => bot.maintainerIds.length === 0,
	).length;
	const visibleBots = serverBots
		.filter((bot) =>
			[
				botDisplayName(bot.botId),
				bot.botId,
				...bot.maintainerIds,
				bot.purpose ?? "",
				libraryName(bot.libraryId),
				...[bot.botId, ...bot.maintainerIds].flatMap((id) => {
					const person = profiles.get(id);
					return person ? [person.username, memberName(person)] : [];
				}),
			].some((value) => value.toLowerCase().includes(term)),
		)
		.sort(
			(left, right) =>
				Number(!!left.retiredAt) - Number(!!right.retiredAt) ||
				botDisplayName(left.botId).localeCompare(
					botDisplayName(right.botId),
				),
		);

	const installerHints = new Map(
		snapshot?.recentInstallerHints?.map((hint) => [hint.botId, hint]),
	);
	const draftInstaller = draft
		? (installerHints.get(draft.botId) ??
			snapshot?.suggestions?.find((hint) => hint.botId === draft.botId))
		: undefined;
	const suggestions = (snapshot?.suggestions ?? []).filter(
		(hint) =>
			!snapshot?.bots.some((bot) => bot.botId === hint.botId) &&
			[
				botDisplayName(hint.botId),
				hint.botId,
				personLabel(hint.installerId),
			].some((value) => value.toLowerCase().includes(term)),
	);

	const guildLocations = (id: string) => {
		const cached = cachedGuildIds(id);
		return (
			snapshot?.guilds
				.filter((guild) => cached.includes(guild.id))
				.map((guild) => guild.name) ?? []
		);
	};
	const avatar = (id: string, fallback: string) => (
		<ViewerAvatar
			key={id}
			viewer={profiles.get(id) ?? { id, username: fallback }}
			className="test-bot-avatar"
			onError={onError}
		/>
	);

	const renderMaintainers = (ids: string[], showLabel = true) => (
		<div className="test-bot-maintainers">
			{showLabel && (
				<Text variant="text-sm/normal" tag="span">
					{ids.length ? "Maintainers:" : "Maintainers: None assigned"}
				</Text>
			)}
			{ids.map((id) => (
				<span className="test-bot-identity" key={id}>
					{avatar(id, "Discord user " + id)}{" "}
					<Text variant="text-sm/normal" tag="span">
						{personLabel(id)}
					</Text>
				</span>
			))}
		</div>
	);
	const renderLocations = (botId: string) => {
		const locations = guildLocations(botId);
		return (
			<Text variant="text-sm/normal" color="text-secondary" tag="p">
				{locations.length
					? "Seen in member cache: " + locations.join(", ")
					: "No server match in member cache"}
			</Text>
		);
	};

	const loadInitial = useEffectEvent(() =>
		load(initialBotId ? initialGuildId ?? undefined : undefined),
	);
	useEffect(() => {
		void loadInitial();
	}, []);
	useEffect(() => {
		if (!shouldFocusInitialBot.current || guildId !== initialGuildId || !initialBotDisclosure.current)
			return;
		shouldFocusInitialBot.current = false;
		initialBotDisclosure.current.focus();
	}, [guildId, initialGuildId, snapshot]);

	return (
		<section className="admin-content-section" aria-label="Bot Registry">
			<ActivitySectionHeading
				title="Bot Registry"
				description="Keep track of bots, who maintains them, and what they’re testing."
			/>
			<div
				className="admin-access-content test-bot-registry"
				aria-busy={busy}
			>
				{snapshot && !snapshot.guilds.length && (
					<Text variant="text-sm/normal">
						No registry servers are configured.
					</Text>
				)}
				{snapshot && snapshot.guilds.length > 0 && (
					<>
						<div className="admin-list-tools test-bot-toolbar">
							<Select<string>
								label="Registry server"
								value={guildId}
								disabled={
									busy ||
									!!draft ||
									!!confirmation ||
									!!removal.removal
								}
								options={snapshot.guilds.map((guild) => ({
									label: guild.name,
									value: guild.id,
								}))}
								onChange={(value) => {
									setQuery("");
									setExpandedBot(null);
									void load(value);
								}}
							/>
							<div className="admin-feature-search">
								<SearchBar
									query={streamerMode && isDiscordSnowflake(query.trim()) ? "" : query}
									size="md"
									placeholder="Search bots, maintainers or libraries"
									aria-label="Search bots"
									onChange={setQuery}
								/>
							</div>
							<ActionTooltipButton
								aria-label="Refresh bots"
								tooltip="Refresh bots"
								variant="secondary"
								size="md"
								icon={RefreshIcon}
								loading={busy}
								disabled={!!draft || !!confirmation}
								onClick={() => void load()}
							/>
							<Button
								text="Import bots from server"
								icon={BotImportIcon}
								size="md"
								variant="secondary"
								loading={importer.readingRoster}
								disabled={
									readOnly ||
									!snapshot.importAvailable ||
									busy ||
									!!draft ||
									!!confirmation ||
									!!importer.preview
								}
								onClick={() => void importer.previewImport()}
							/>
							<Button
								text="Register bot"
								size="md"
								variant={
									draft || confirmation || importer.preview
										? "secondary"
										: "primary"
								}
								disabled={
									readOnly ||
									busy ||
									!guildId ||
									!!draft ||
									!!confirmation ||
									!!importer.preview
								}
								onClick={() => openEditor(emptyRegistryDraft)}
							/>
						</div>
						{!readOnly && snapshot.importAvailable === false && (
							<Text
								variant="text-sm/normal"
								color="text-secondary"
							>
								Roster import needs a live Discord connection
								and is unavailable in design preview.
							</Text>
						)}
						{!showRetired && suggestions.length > 0 && (
							<details className="tracker-media-details">
								<summary className="tracker-media-summary">
									<Text variant="text-sm/semibold" tag="span">
										Suggested registrations (
										{suggestions.length})
									</Text>
									<ChevronSmallDownIcon
										className="tracker-media-chevron"
										size={20}
										aria-hidden="true"
									/>
								</summary>
								<div
									className="test-bot-list test-bot-suggestions"
									role="region"
									aria-label="Suggested bots"
									tabIndex={0}
								>
									{suggestions.map((hint) => {
										const name = botDisplayName(hint.botId);
										return (
											<Card
												className="test-bot-suggestion"
												key={hint.botId}
												padding={12}
											>
												<div className="test-bot-identity">
													{avatar(hint.botId, name)}
													<div>
														<Text variant="text-sm/semibold">
															{name}
														</Text>
														<Text
															variant="text-sm/normal"
															color="text-secondary"
														>
															Added by{" "}
															{personLabel(
																hint.installerId,
															)}
														</Text>
													</div>
												</div>
												<Button
													text="Review bot"
													size="sm"
													variant="secondary"
													disabled={
														readOnly ||
														busy ||
														!!draft ||
														!!confirmation
													}
													onClick={() =>
														openEditor({
															...emptyRegistryDraft,
															botId: hint.botId,
														})
													}
												/>
											</Card>
										);
									})}
								</div>
							</details>
						)}
						<div className="test-bot-list-tools">
							<div className="test-bot-counts" role="status">
								<Text variant="text-sm/semibold" tag="span">
									{serverBots.length}{" "}
									{showRetired ? "retired" : "active"}{" "}
									{serverBots.length === 1 ? "bot" : "bots"}
								</Text>
								<span aria-hidden="true">·</span>
								<Text
									variant="text-sm/normal"
									color="text-secondary"
									tag="span"
								>
									{missingMaintainers} without a maintainer
								</Text>
							</div>
							<Switch
								label="Show retired bots"
								checked={showRetired}
								onChange={(value) => {
									setShowRetired(value);
									setExpandedBot(null);
								}}
							/>
						</div>
						{!visibleBots.length && !busy && (
							<Text variant="text-sm/normal">
								{query
									? "No bots match this search."
									: showRetired
										? "No retired bots listed here."
										: "No active bots listed here."}
							</Text>
						)}
						<div
							key={guildId + ":" + showRetired}
							className="test-bot-list activity-list"
							role="region"
							aria-label="Bot results"
							tabIndex={0}
						>
							{visibleBots.map((bot) => {
								const name = botDisplayName(bot.botId);
								const registrationGuildId =
									bot.registrationGuildId;
								const registeredElsewhere =
									!!registrationGuildId &&
									registrationGuildId !== guildId;
								const registrationServer = snapshot.guilds.find(
									(guild) =>
										guild.id === bot.registrationGuildId,
								)?.name;
								const isExpanded =
									expandedBot?.guildId === guildId &&
									expandedBot.botId === bot.botId;
								const detailsId =
									registryId + "-details-" + bot.botId;
								const locations = guildLocations(bot.botId);
								const appChannels =
									snapshot.appChannels?.[bot.botId] ?? [];
								const eligibility = snapshot.appChannelEligibility?.[bot.botId];
								const installerId =
									installerHints.get(bot.botId)
										?.installerId ??
									snapshot.integrationInstallers?.[bot.botId];
								const shownMaintainers =
									bot.maintainerIds.slice(0, 4);
								const moreMaintainers =
									bot.maintainerIds.length -
									shownMaintainers.length;
								return (
									<article
										key={bot.botId}
										className="activity-list-item test-bot-row"
									>
										<div className="test-bot-row-header">
											{avatar(bot.botId, name)}
											<button
												type="button"
												className="test-bot-disclosure"
												ref={guildId === initialGuildId && bot.botId === initialBotId ? initialBotDisclosure : undefined}
												aria-label={
													"Details for " + name
												}
												aria-expanded={isExpanded}
												aria-controls={detailsId}
												onClick={() =>
													setExpandedBot(
														isExpanded
															? null
															: {
																	guildId,
																	botId: bot.botId,
																},
													)
												}
											>
												<Text
													variant="text-md/semibold"
													tag="span"
												>
													{name}
												</Text>
												{eligibility === "enabled" && (
													<Text variant="text-xs/normal" color="text-subtle" tag="span">
														{appChannelEligibilityLabel(eligibility)}
													</Text>
												)}
												{bot.libraryId && (
													<Text
														variant="text-xs/normal"
														color="text-subtle"
														tag="span"
													>
														{libraryName(
															bot.libraryId,
														)}
													</Text>
												)}
											</button>
											<div
												className="test-bot-maintainer-preview"
												role="group"
												aria-label="Maintainers"
											>
												{shownMaintainers.map((id) =>
													avatar(
														id,
														"Discord user " + id,
													),
												)}
												{moreMaintainers > 0 && (
													<span
														title={
															moreMaintainers +
															" more maintainers"
														}
													>
														+{moreMaintainers}
													</span>
												)}
											</div>
											<ChevronSmallDownIcon
												className="tracker-media-chevron"
												size={20}
												aria-hidden="true"
											/>
										</div>
										<div
											id={detailsId}
											className="test-bot-row-details"
											hidden={!isExpanded}
										>
											{bot.retiredAt && (
												<div>
													<Chip text="Retired" />
												</div>
											)}
											<div className="test-bot-detail-columns">
												<section
													className="test-bot-detail-group"
													aria-labelledby={
														detailsId +
														"-registration"
													}
												>
													<Text
														id={
															detailsId +
															"-registration"
														}
														tag="h3"
														variant="text-sm/semibold"
													>
														Registration
													</Text>
													<dl className="test-bot-facts">
														<div>
															<dt>Bot ID</dt>
															<dd className="test-bot-snowflake">
																<StreamerRedaction>{bot.botId}</StreamerRedaction>
															</dd>
														</div>
														<div>
															<dt>
																Last observed
															</dt>
															<dd>
																{bot.lastSeenAt
																	? new Date(
																			bot.lastSeenAt,
																		).toLocaleString()
																	: "Not observed yet"}
															</dd>
														</div>
														<div>
															<dt>Seen in</dt>
															<dd>
																{locations.length
																	? locations.join(
																			", ",
																		)
																	: "No match in member cache"}
															</dd>
														</div>
														{registeredElsewhere &&
															registrationServer && (
																<div>
																	<dt>
																		Registered
																		in
																	</dt>
																	<dd>
																		{
																			registrationServer
																		}
																	</dd>
																</div>
															)}
														{installerId && (
															<div>
																<dt>
																	Added by
																</dt>
																<dd className="test-bot-identity">
																	{avatar(
																		installerId,
																		"Discord user " +
																			installerId,
																	)}{" "}
																	{personLabel(
																		installerId,
																	)}
																</dd>
															</div>
														)}
														{bot.purpose && (
															<div>
																<dt>Purpose</dt>
																<dd className="test-bot-purpose">
																	<StreamerRedaction>{bot.purpose}</StreamerRedaction>
																</dd>
															</div>
														)}
													</dl>
												</section>
												<section
													className="test-bot-detail-group"
													aria-labelledby={
														detailsId + "-access"
													}
												>
													<Text
														id={
															detailsId +
															"-access"
														}
														tag="h3"
														variant="text-sm/semibold"
													>
														Access
													</Text>
													<dl className="test-bot-facts">
															{eligibility && (
																<div>
																	<dt>App Channel support</dt>
																	<dd>{appChannelEligibilityLabel(eligibility)}</dd>
																</div>
															)}
														<div>
															<dt>
																App channels in
																this server
															</dt>
															<dd>
																{snapshot.appChannels ==
																null ? (
																	"Unavailable"
																) : appChannels.length ===
																  0 ? (
																	"None visible"
																) : (
																	<div className="test-bot-counts">
																		{appChannels.map(
																			(
																				channel,
																			) => {
																				if (
																					channel.preview
																				)
																					return (
																						<button
																							key={
																								channel.id
																							}
																							type="button"
																							className="test-bot-channel-link"
																							onClick={() =>
																								onSuccess?.(
																									"This is a sample channel. Live channel links open in Discord.",
																								)
																							}
																						>
																							#
																							{
																								channel.name
																							}
																						</button>
																					);
																				const href =
																					"https://discord.com/channels/" +
																					guildId +
																					"/" +
																					channel.id;
																				return (
																					<a
																						key={
																							channel.id
																						}
																						className="test-bot-channel-link"
																						href={
																							href
																						}
																						target="_blank"
																						rel="noopener noreferrer"
																						onClick={(
																							event,
																						) => {
																							if (
																								event.metaKey ||
																								event.ctrlKey ||
																								event.shiftKey ||
																								event.altKey
																							)
																								return;
																							event.preventDefault();
																							void openActivityLink(
																								href,
																							).catch(
																								(
																									cause,
																								) =>
																									onError(
																										cause,
																										"Couldn't open the app channel",
																									),
																							);
																						}}
																					>
																						#
																						{
																							channel.name
																						}
																					</a>
																				);
																			},
																		)}
																	</div>
																)}
															</dd>
														</div>
														<div>
															<dt>Maintainers</dt>
															<dd>
																{bot
																	.maintainerIds
																	.length
																	? renderMaintainers(
																			bot.maintainerIds,
																			false,
																		)
																	: "None assigned"}
															</dd>
														</div>
													</dl>
												</section>
											</div>
											<div className="test-bot-actions">
												{registeredElsewhere ? (
													<Button
														text="Open registration server"
														variant="secondary"
														size="sm"
														disabled={
															busy ||
															!!draft ||
															!!confirmation
														}
														onClick={() => {
															setQuery(bot.botId);
															setExpandedBot({
																guildId:
																	registrationGuildId,
																botId: bot.botId,
															});
															void load(
																registrationGuildId,
															);
														}}
													/>
												) : (
													<>
														{!bot.retiredAt && (
															<ActionTooltipButton
																aria-label={
																	"Edit " +
																	name
																}
																tooltip="Edit bot"
																icon={
																	PencilIcon
																}
																variant="secondary"
																size="sm"
																disabled={
																	readOnly ||
																	busy ||
																	!!draft ||
																	!!confirmation
																}
																onClick={() =>
																	openEditor(
																		toRegistryDraft(
																			bot,
																		),
																	)
																}
															/>
														)}
														<Button
															text={
																bot.retiredAt
																	? "Restore"
																	: "Retire"
															}
															variant="secondary"
															size="sm"
															disabled={
																readOnly ||
																busy ||
																!!draft ||
																!!confirmation
															}
															onClick={() =>
																confirmStatusChange(
																	bot,
																)
															}
														/>
													</>
												)}
												{snapshot
													?.integrationRemovalTargets?.[
													bot.botId
												] && (
													<Button
														text="Remove bot"
														variant="critical-primary"
														size="sm"
														disabled={
															readOnly ||
															busy ||
															!!draft ||
															!!confirmation ||
															!!removal.removal ||
															!!importer.preview
														}
														onClick={() => {
															const integrationId =
																snapshot
																	?.integrationRemovalTargets?.[
																	bot.botId
																];
															if (
																!guildId ||
																!integrationId
															)
																return;
															removal.open({
																guildId,
																guildName,
																botId: bot.botId,
																botName: name,
																integrationId,
															});
														}}
													/>
												)}
											</div>
										</div>
									</article>
								);
							})}
						</div>
						<RegistryRemovalDialog
							controller={removal}
							guildId={guildId}
							readOnly={readOnly}
							busy={busy}
						/>
						<RegistryImportDialog
							importer={importer}
							guildName={guildName}
							busy={busy}
							onError={onError}
						/>
						<RegistryEditorDialog
							editor={editor}
							libraries={snapshot.libraries}
							installerId={draftInstaller?.installerId}
							guildName={guildName}
							busy={busy}
							presentation={{
								avatar,
								botDisplayName,
								libraryName,
								personLabel,
								renderLocations,
								renderMaintainers,
							}}
						/>
					</>
				)}
			</div>
		</section>
	);
}
