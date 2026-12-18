import { StreamerRedaction, useStreamerMode } from "../activity/streamer-mode";
import { useEffect, useEffectEvent, useState } from "react";
import {
	Button,
	Card,
	ChevronSmallDownIcon,
	Chip,
	HashmarkIcon,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	RefreshIcon,
	SearchBar,
	Select,
	Switch,
	Text,
} from "@discord/mana";
import { ActionTooltipButton } from "../action-tooltip-button";
import {
	ActivitySectionHeading,
	ActivitySectionStatus,
} from "../activity/activity-heading";
import { openActivityLink } from "../activity/discord-actions";
import { describeActivityError } from "../activity/http";
import type { ActivityJsonFetcher } from "../activity/request-types";
import { ViewerAvatar } from "../activity/viewer-avatar";

const endpoint = "/api/v1/admin/servers";
type Guild = { id: string; name: string };
type Person = {
	id: string;
	username: string;
	displayName?: string;
	avatarHash?: string;
};
type Channel = {
	id: string;
	name: string;
	category?: string;
	applicationId?: string;
	bot?: Person;
	registered: boolean;
	explicitUsers: Person[];
	hasRoleGrants: boolean;
	everyoneDenied: boolean;
	preview?: boolean;
	protected?: boolean;
};
type Snapshot = {
	channels: Channel[];
	botsWithoutVisibleChannels: Person[];
	unsupportedBots?: Person[] | null;
	preview?: boolean;
};
type Notifications = {
	onError: (cause: unknown, title?: string) => void;
	onSuccess: (message: string) => void;
};
type Props = Notifications & {
	readOnly: boolean;
	initialGuildId?: string | null;
	onOpenRegistryBot: (guildId: string, botId: string) => void;
	fetchActivityJson: ActivityJsonFetcher;
};
const isUnlinked = (channel: Channel) => !channel.applicationId;
const personName = (person: Person) =>
	person.displayName?.trim() || person.username;

export function AdminAppChannels({
	readOnly,
	onOpenRegistryBot,
	initialGuildId,
	fetchActivityJson,
	onError,
	onSuccess,
}: Props) {
	const [guilds, setGuilds] = useState<Guild[] | null>(null);
	const [guildId, setGuildId] = useState("");
	const [error, setError] = useState("");
	const [reload, setReload] = useState(0);
	const request = useEffectEvent((signal: AbortSignal) =>
		fetchActivityJson<Guild[]>(endpoint, { signal }),
	);
	useEffect(() => {
		const controller = new AbortController();
		void request(controller.signal)
			.then((result) => {
				if (controller.signal.aborted) return;
				setGuilds(result);
				setGuildId((previous) =>
					result.find(({ id }) => id === previous)?.id ??
					result.find(({ id }) => id === initialGuildId)?.id ??
					result[0]?.id ??
					"",
				);
			})
			.catch((cause) => {
				if (!controller.signal.aborted)
					setError(
						describeActivityError(cause, "Could not load servers."),
					);
			});
		return () => controller.abort();
	}, [initialGuildId, reload]);

	if (!guilds)
		return (
			<section
				className="admin-content-section admin-app-channels"
				aria-label="App channel inventory"
			>
				<ActivitySectionHeading title="App Channels" />
				<ActivitySectionStatus
					loading={!error}
					error={!!error}
					onRetry={
						error
							? () => {
									setError("");
									setReload((value) => value + 1);
								}
							: undefined
					}
				>
					{error || "Loading servers…"}
				</ActivitySectionStatus>
			</section>
		);
	const guild = guilds.find((entry) => entry.id === guildId);
	return guild ? (
		<AppChannelInventory
			key={guild.id}
			guild={guild}
			guilds={guilds}
			onGuildChange={setGuildId}
			onOpenRegistryBot={onOpenRegistryBot}
			readOnly={readOnly}
			fetchActivityJson={fetchActivityJson}
			onError={onError}
			onSuccess={onSuccess}
		/>
	) : (
		<section
			className="admin-content-section admin-app-channels"
			aria-label="App channel inventory"
		>
			<ActivitySectionHeading title="App Channels" />
			<ActivitySectionStatus>
				No configured servers.
			</ActivitySectionStatus>
		</section>
	);
}

function AppChannelInventory({
	guild,
	guilds,
	onGuildChange,
	onOpenRegistryBot,
	readOnly,
	fetchActivityJson,
	onError,
	onSuccess,
}: Props & {
	guild: Guild;
	guilds: Guild[];
	onGuildChange: (id: string) => void;
}) {
	const path =
		endpoint + "/" + encodeURIComponent(guild.id) + "/app-channels";
	const [snapshot, setSnapshot] = useState<Snapshot | null>(null);
	const [query, setQuery] = useState("");
	const [unlinkedOnly, setUnlinkedOnly] = useState(false);
	const streamerMode = useStreamerMode();
	const [unsupportedOnly, setUnsupportedOnly] = useState(false);
	const [reload, setReload] = useState(0);
	const [loading, setLoading] = useState(true);
	const [loadError, setLoadError] = useState("");
	const [expandedChannelId, setExpandedChannelId] = useState<string | null>(null);
	const [deleting, setDeleting] = useState<Channel | null>(null);
	const [deleteError, setDeleteError] = useState("");
	const [busy, setBusy] = useState(false);
	const request = useEffectEvent((signal: AbortSignal) =>
		fetchActivityJson<Snapshot>(path, { signal }),
	);

	useEffect(() => {
		const controller = new AbortController();
		void request(controller.signal)
			.then((result) => {
				if (controller.signal.aborted) return;
				setSnapshot(result);
			})
			.catch((cause) => {
				if (!controller.signal.aborted)
					setLoadError(
						describeActivityError(
							cause,
							"Could not load app channels.",
						),
					);
			})
			.finally(() => {
				if (!controller.signal.aborted) setLoading(false);
			});
		return () => controller.abort();
	}, [reload]);

	function refresh() {
		setLoading(true);
		setLoadError("");
		setReload((value) => value + 1);
	}

	async function remove() {
		if (!deleting || deleting.protected || readOnly || busy) return;
		setBusy(true);
		setDeleteError("");
		try {
			const result = await fetchActivityJson<{ deleted: boolean }>(
				path + "/" + encodeURIComponent(deleting.id),
				{ method: "DELETE" },
			);
			if (!result.deleted)
				throw new Error("Discord did not confirm deletion.");
			setDeleting(null);
			refresh();
			onSuccess(
				deleting.preview
					? "Preview app channel deleted."
					: "App channel deleted.",
			);
		} catch (cause) {
			setDeleteError(
				describeActivityError(
					cause,
					"Could not delete the app channel.",
				),
			);
		} finally {
			setBusy(false);
		}
	}

	const term = query.trim().toLowerCase();
	const matches = (...values: (string | undefined)[]) =>
		values.some((value) => value?.toLowerCase().includes(term));
	const rows =
		snapshot?.channels.filter(
			(channel) =>
				(!unlinkedOnly || isUnlinked(channel)) &&
				(!term ||
					matches(
						channel.id,
						channel.name,
						channel.category,
						channel.applicationId,
						channel.bot?.displayName,
						channel.bot?.username,
						...channel.explicitUsers.flatMap((person) => [
							person.id,
							person.displayName,
							person.username,
						]),
					)),
		) ?? [];
	const showingUnsupported = unsupportedOnly && snapshot?.unsupportedBots != null;
	const unsupported = snapshot?.unsupportedBots?.filter(
		(bot) => !term || matches(bot.id, bot.displayName, bot.username),
	) ?? [];
	const missing =
		snapshot?.botsWithoutVisibleChannels.filter(
			(bot) => !term || matches(bot.id, bot.displayName, bot.username),
		) ?? [];

	function identity(person: Person, preview = false) {
		return (
			<span className="admin-app-channel-person" key={person.id}>
				{!preview && (
					<ViewerAvatar
						viewer={person}
						onError={onError}
						className="test-bot-avatar"
					/>
				)}
				<Text variant="text-sm/normal" tag="span" title={streamerMode ? undefined : person.id}>
					{personName(person)}
				</Text>
			</span>
		);
	}

	return (
		<section
			className="admin-content-section admin-app-channels"
			aria-label="App channel inventory"
		>
			<ActivitySectionHeading
				title="App Channels"
				description="Only channels you can see in Discord are listed. Direct grants don’t show everyone who can view a channel through server permissions or roles."
			/>
			<div className="admin-access-content test-bot-registry" aria-busy={loading}>
				<div className="admin-list-tools test-bot-toolbar">
					<Select<string>
						label="Server"
						options={guilds.map(({ id, name }) => ({ value: id, label: name }))}
						value={guild.id}
						onChange={onGuildChange}
						disabled={busy || !!deleting}
					/>
					<div className="admin-feature-search">
						<SearchBar
							aria-label="Search app channels"
							placeholder="Search channels, bots, or users"
							query={query}
							onChange={setQuery}
							size="md"
						/>
					</div>
					<ActionTooltipButton
						aria-label="Refresh app channels"
						tooltip="Refresh app channels"
						icon={RefreshIcon}
						onClick={refresh}
						loading={loading}
						disabled={loading || busy || !!deleting}
						size="md"
						variant="secondary"
					/>
				</div>
				{snapshot && !loadError && (
					<div className="admin-app-channel-filters">
						<Switch
							label="Show only unlinked channels"
							disabled={showingUnsupported}
							checked={unlinkedOnly}
							onChange={setUnlinkedOnly}
						/>
						{snapshot.unsupportedBots != null && (
							<Switch
								label="Show only apps without App Channel support"
								checked={unsupportedOnly}
								onChange={setUnsupportedOnly}
							/>
						)}
					</div>
				)}

				{loadError ? (
					<ActivitySectionStatus error onRetry={refresh}>
						{loadError}
					</ActivitySectionStatus>
				) : loading ? (
					<ActivitySectionStatus loading>
						Loading app channels…
					</ActivitySectionStatus>
				) : (
					snapshot && (
						<>
							<Text
								variant="text-sm/medium"
								color="text-secondary"
								role="status"
							>
								{snapshot.channels.length} visible ·{" "}
								{snapshot.channels.filter(isUnlinked).length}{" "}
								without an app ID
								{snapshot.unsupportedBots != null && (
									<> · {snapshot.unsupportedBots.length} registered apps without App Channel support</>
								)}
							</Text>
							{showingUnsupported && (
								<Card padding={12}>
									<Text variant="text-sm/semibold">Registered apps without App Channel support</Text>
									{unsupported.length > 0 ? (
										<ul className="activity-list admin-app-channel-list" aria-label="Registered apps without App Channel support">
											{unsupported.map((person) => (
												<li key={person.id} className="activity-list-item admin-app-channel-unsupported-row">
													{identity(person, snapshot.preview)}
													<Button
														text="Manage bot"
														aria-label={"Manage bot: " + personName(person)}
														variant="secondary"
														size="sm"
														onClick={() => onOpenRegistryBot(guild.id, person.id)}
													/>
												</li>
											))}
										</ul>
									) : (
										<Text variant="text-sm/normal" color="text-secondary">
											{term ? "No matching apps." : "None confirmed."}
										</Text>
									)}
								</Card>
							)}
							{!showingUnsupported && missing.length > 0 && (
								<Card padding={12}>
									<details className="admin-app-channel-missing">
										<summary>
											Registered bots with no visible channel
											({missing.length})
										</summary>
										<div className="admin-app-channel-people">
											{missing.map((person) =>
												identity(person, snapshot.preview),
											)}
										</div>
									</details>
								</Card>
							)}
							{!showingUnsupported && !rows.length && (
								<Text
									variant="text-sm/normal"
									color="text-secondary"
								>
									{term
										? "No matching app channels."
										: unlinkedOnly
											? "No app channels without an app ID."
											: "No visible app channels."}
								</Text>
							)}
							{!showingUnsupported && rows.length > 0 && (
								<ul
									className="activity-list admin-app-channel-list"
									aria-label="Visible app channels"
								>
									{rows.map((channel) => (
										<AppChannelRow
											key={channel.id}
											guildId={guild.id}
											channel={channel}
											expanded={expandedChannelId === channel.id}
											onToggle={() => setExpandedChannelId((current) => current === channel.id ? null : channel.id)}
											onError={onError}
											onDelete={readOnly || channel.protected ? undefined : () => {
												setDeleteError("");
												setDeleting(channel);
											}}
											identity={identity}
										/>
									))}
								</ul>
							)}
						</>
					)
				)}
			</div>
			<Modal
				open={!readOnly && deleting !== null}
				onClose={() => {
					if (!busy) setDeleting(null);
				}}
				dismissable={!busy}
				role="alertdialog"
				size="sm"
			>
				<ModalHeader
					title="Delete app channel?"
					subtitle={
						deleting
							? "#" + deleting.name + " · " + guild.name
							: guild.name
					}
				/>
				<ModalBody>
					<Text tag="p" variant="text-sm/normal">
						{deleting?.preview
							? "This removes only the sample channel in this preview."
							: "This permanently deletes the Discord channel and its messages. It won’t remove the bot or its registration."}
					</Text>
					{deleteError && (
						<Text
							role="alert"
							color="text-feedback-critical"
							variant="text-sm/normal"
						>
							{deleteError}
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
							text: "Delete app channel",
							variant: "critical-primary",
							disabled: busy || !deleting,
							loading: busy,
							onClick: () => void remove(),
						},
					]}
				/>
			</Modal>
		</section>
	);
}

function AppChannelRow({
	guildId,
	channel,
	expanded,
	onToggle,
	onError,
	onDelete,
	identity,
}: {
	guildId: string;
	channel: Channel;
	expanded: boolean;
	onToggle: () => void;
	onError: Notifications["onError"];
	onDelete?: () => void;
	identity: (person: Person, preview?: boolean) => React.ReactNode;
}) {
	const detailsId = "admin-app-channel-details-" + channel.id;
	const url = "https://discord.com/channels/" + guildId + "/" + channel.id;
	return (
		<li className="activity-list-item test-bot-row admin-app-channel-row">
			<div className="test-bot-row-header">
				<HashmarkIcon size={20} aria-hidden="true" />
				<button
					type="button"
					className="test-bot-disclosure"
					aria-label={"Details for #" + channel.name}
					aria-expanded={expanded}
					aria-controls={detailsId}
					onClick={onToggle}
				>
					<Text variant="text-md/semibold" tag="span">{channel.name}</Text>
					{channel.category && (
						<Text variant="text-xs/normal" color="text-subtle" tag="span">
							{channel.category}
						</Text>
					)}
				</button>
				<ChevronSmallDownIcon className="tracker-media-chevron" size={20} aria-hidden="true" />
			</div>
			<div id={detailsId} className="test-bot-row-details" hidden={!expanded}>
				<div className="test-bot-detail-columns">
					<section className="test-bot-detail-group" aria-labelledby={detailsId + "-app"}>
						<Text id={detailsId + "-app"} variant="text-sm/semibold" tag="h3">Channel</Text>
						<dl className="test-bot-facts">
							<div>
								<dt>App</dt>
								<dd>{channel.bot ? identity(channel.bot, channel.preview) : (channel.applicationId ? <StreamerRedaction>{channel.applicationId}</StreamerRedaction> : "None linked")}</dd>
							</div>
							<div>
								<dt>Tracker registration</dt>
								<dd>{channel.registered ? "Registered" : "Not registered"}</dd>
							</div>
						</dl>
					</section>
					<section className="test-bot-detail-group" aria-labelledby={detailsId + "-access"}>
						<Text id={detailsId + "-access"} variant="text-sm/semibold" tag="h3">Access</Text>
						<dl className="test-bot-facts">
							<div>
								<dt>Direct user grants</dt>
								<dd className="admin-app-channel-people">
									{channel.explicitUsers.length ? channel.explicitUsers.map((person) => identity(person, channel.preview)) : "None"}
								</dd>
							</div>
							<div>
								<dt>Other access</dt>
								<dd>
									{channel.everyoneDenied ? "Restricted" : "Not restricted by an @everyone deny"}
									{channel.hasRoleGrants ? "; also grants access by role" : ""}
								</dd>
							</div>
						</dl>
					</section>
				</div>
				<div className="test-bot-actions">
					{channel.protected && <Chip text="Protected" />}
					{!channel.preview && (
						<a
							className="test-bot-channel-link"
							href={url}
							target="_blank"
							rel="noreferrer"
							onClick={(event) => {
								if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
								event.preventDefault();
								void openActivityLink(url).catch((cause) => onError(cause, "Couldn't open app channel"));
							}}
						>
							Open in Discord
						</a>
					)}
					{onDelete && (
						<Button
							text="Delete app channel"
							aria-label={"Delete app channel " + channel.name}
							variant="critical-primary"
							size="sm"
							onClick={onDelete}
						/>
					)}
				</div>
			</div>
		</li>
	);
}
