import { useEffect, useEffectEvent, useState } from "react";
import { Card, Chip, Modal, ModalActionBar, ModalBody, ModalHeader, RefreshIcon, SearchBar, Select, Switch, Text, TrashIcon } from "@discord/mana";
import { ActionTooltipButton } from "../action-tooltip-button";
import { openActivityLink } from "../activity/discord-actions";
import { describeActivityError } from "../activity/http";
import type { ActivityJsonFetcher } from "../activity/request-types";
import { ViewerAvatar } from "../activity/viewer-avatar";
import "./app-channels.css";

const endpoint = "/api/v1/admin/servers";
type Guild = { id: string; name: string };
type Person = { id: string; username: string; displayName?: string; avatarHash?: string };
type Channel = {
	id: string; name: string; category?: string; applicationId?: string; bot?: Person; registered: boolean;
	explicitUsers: Person[]; hasRoleGrants: boolean; everyoneDenied: boolean; preview?: boolean; protected?: boolean;
};
type Snapshot = { channels: Channel[]; botsWithoutVisibleChannels: Person[]; preview?: boolean };
type Notifications = {
	onError: (cause: unknown, title?: string) => void;
	onSuccess: (message: string) => void;
};
type Props = Notifications & { readOnly: boolean; fetchActivityJson: ActivityJsonFetcher };
const isUnlinked = (channel: Channel) => !channel.applicationId;
const personName = (person: Person) => person.displayName?.trim() || person.username;

export function AdminAppChannels({ readOnly, fetchActivityJson, onError, onSuccess }: Props) {
	const [guilds, setGuilds] = useState<Guild[] | null>(null);
	const [guildId, setGuildId] = useState("");
	const [error, setError] = useState("");
	const [reload, setReload] = useState(0);
	const request = useEffectEvent((signal: AbortSignal) => fetchActivityJson<Guild[]>(endpoint, { signal }));
	useEffect(() => {
		const controller = new AbortController();
		void request(controller.signal).then((result) => {
			if (controller.signal.aborted) return;
			setGuilds(result);
			setGuildId((previous) => result.some((guild) => guild.id === previous) ? previous : result[0]?.id ?? "");
		}).catch((cause) => {
			if (!controller.signal.aborted) setError(describeActivityError(cause, "Could not load servers."));
		});
		return () => controller.abort();
	}, [reload]);

	if (!guilds) return <Card padding={16}>
		<Text role={error ? "alert" : "status"} variant="text-sm/normal">{error || "Loading servers…"}</Text>
		{error && <ActionTooltipButton aria-label="Retry loading servers" tooltip="Retry loading servers" icon={RefreshIcon}
			onClick={() => { setError(""); setReload((value) => value + 1); }} size="md" variant="secondary" />}
	</Card>;
	const guild = guilds.find((entry) => entry.id === guildId);
	return guild ? <AppChannelInventory key={guild.id} guild={guild} guilds={guilds} onGuildChange={setGuildId}
		readOnly={readOnly} fetchActivityJson={fetchActivityJson} onError={onError} onSuccess={onSuccess} />
		: <Card padding={16}><Text variant="text-sm/normal">No configured servers.</Text></Card>;
}

function AppChannelInventory({ guild, guilds, onGuildChange, readOnly, fetchActivityJson, onError, onSuccess }: Props & {
	guild: Guild; guilds: Guild[]; onGuildChange: (id: string) => void;
}) {
	const path = endpoint + "/" + encodeURIComponent(guild.id) + "/app-channels";
	const [snapshot, setSnapshot] = useState<Snapshot | null>(null);
	const [query, setQuery] = useState("");
	const [unlinkedOnly, setUnlinkedOnly] = useState(false);
	const [reload, setReload] = useState(0);
	const [loading, setLoading] = useState(true);
	const [loadError, setLoadError] = useState("");
	const [deleting, setDeleting] = useState<Channel | null>(null);
	const [deleteError, setDeleteError] = useState("");
	const [busy, setBusy] = useState(false);
	const request = useEffectEvent((signal: AbortSignal) => fetchActivityJson<Snapshot>(path, { signal }));

	useEffect(() => {
		const controller = new AbortController();
		void request(controller.signal).then((result) => {
			if (controller.signal.aborted) return;
			setSnapshot(result);
		}).catch((cause) => {
			if (!controller.signal.aborted) setLoadError(describeActivityError(cause, "Could not load app channels."));
		}).finally(() => {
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
			const result = await fetchActivityJson<{ deleted: boolean }>(path + "/" + encodeURIComponent(deleting.id), { method: "DELETE" });
			if (!result.deleted) throw new Error("Discord did not confirm deletion.");
			setDeleting(null);
			refresh();
			onSuccess(deleting.preview ? "Preview app channel deleted." : "App channel deleted.");
		} catch (cause) {
			setDeleteError(describeActivityError(cause, "Could not delete the app channel."));
		} finally {
			setBusy(false);
		}
	}

	const term = query.trim().toLowerCase();
	const matches = (...values: (string | undefined)[]) => values.some((value) => value?.toLowerCase().includes(term));
	const rows = snapshot?.channels.filter((channel) => (!unlinkedOnly || isUnlinked(channel))
		&& (!term || matches(channel.id, channel.name, channel.category, channel.applicationId,
		channel.bot?.displayName, channel.bot?.username, ...channel.explicitUsers.flatMap((person) => [person.id, person.displayName, person.username])))) ?? [];
	const missing = snapshot?.botsWithoutVisibleChannels.filter((bot) => !term || matches(bot.id, bot.displayName, bot.username)) ?? [];

	function identity(person: Person, preview = false) {
		return <span className="admin-app-channel-person" key={person.id}>
			{!preview && <ViewerAvatar viewer={person} onError={onError} className="test-bot-avatar" />}
			<Text variant="text-sm/normal" tag="span" title={person.id}>{personName(person)}</Text>
		</span>;
	}

	return <section className="admin-app-channels" aria-label="App channel inventory">
		<Card padding={16} className="admin-app-channel-toolbar">
			<div className="admin-app-channel-heading">
				<Text variant="heading-lg/semibold" tag="h2">App Channels</Text>
				<div className="admin-app-channel-tools">
					<Select<string> label="Server" options={guilds.map(({ id, name }) => ({ value: id, label: name }))}
						value={guild.id} onChange={onGuildChange} disabled={busy || !!deleting} fullWidth />
					<ActionTooltipButton aria-label="Refresh app channels" tooltip="Refresh app channels" icon={RefreshIcon}
						onClick={refresh} disabled={loading || !!deleting} size="md" variant="secondary" />
				</div>
			</div>
			<Text tag="p" variant="text-sm/normal" color="text-secondary">Only channels you can see in Discord are listed. Direct grants don’t show everyone who can view a channel through server permissions or roles.</Text>
			{snapshot && !loadError && <>
				<SearchBar aria-label="Search app channels" placeholder="Search channels, bots, or users"
					query={query} onChange={setQuery} />
				<Switch label="Show only unlinked channels" checked={unlinkedOnly} onChange={setUnlinkedOnly} />
			</>}
		</Card>
		{loadError ? <Text role="alert" variant="text-sm/normal">{loadError}</Text>
			: loading ? <Text role="status" variant="text-sm/normal">Loading app channels…</Text>
			: snapshot && <>
				<Text variant="text-sm/medium" color="text-secondary" role="status">
					{snapshot.channels.length} visible · {snapshot.channels.filter(isUnlinked).length} without an app ID
				</Text>
				{missing.length > 0 && <Card padding={12}>
					<details className="admin-app-channel-missing">
						<summary>Registered bots with no visible channel ({missing.length})</summary>
						<div className="admin-app-channel-people">{missing.map((person) => identity(person, snapshot.preview))}</div>
					</details>
				</Card>}
				{!rows.length && <Text variant="text-sm/normal" color="text-secondary">{term ? "No matching app channels." : unlinkedOnly ? "No app channels without an app ID." : "No visible app channels."}</Text>}
				{rows.map((channel) => {
					const url = "https://discord.com/channels/" + guild.id + "/" + channel.id;
					return <Card key={channel.id} padding={12}>
						<div className="admin-app-channel-heading">
							<div className="admin-app-channel-title">
								<Text variant="text-md/semibold" tag="h3">
									{channel.preview ? "#" + channel.name : <a href={url} target="_blank" rel="noreferrer" onClick={(event) => {
										if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
										event.preventDefault();
										void openActivityLink(url).catch((cause) => onError(cause, "Couldn't open app channel"));
									}}>#{channel.name}</a>}
								</Text>
								{isUnlinked(channel) && <Chip text="No app ID" />}
								{channel.everyoneDenied && <Chip text="Restricted" />}
								{channel.protected && <Chip text="Protected" />}
							</div>
							{!readOnly && !channel.protected && <ActionTooltipButton aria-label={"Delete app channel " + channel.name}
								tooltip="Delete app channel" icon={TrashIcon} size="sm" variant="critical-primary"
								onClick={() => { setDeleteError(""); setDeleting(channel); }} />}
						</div>
						{channel.category && <Text variant="text-xs/normal" color="text-subtle">{channel.category}</Text>}
						<dl className="admin-app-channel-facts">
							<div><dt>App</dt><dd>{channel.bot ? identity(channel.bot, channel.preview) : "No application ID reported by Discord"}</dd></div>
							<div><dt>Direct user grants</dt><dd>{channel.explicitUsers.length
								? channel.explicitUsers.map((person) => identity(person, channel.preview)) : "None"}</dd></div>
						</dl>
						{channel.hasRoleGrants && <Text variant="text-xs/normal" color="text-subtle">Also has role-based view grants.</Text>}
					</Card>;
				})}
			</>}
		<Modal open={!readOnly && deleting !== null} onClose={() => { if (!busy) setDeleting(null); }} dismissable={!busy} size="md">
			<ModalHeader title="Delete app channel?" subtitle={deleting ? "#" + deleting.name + " · " + guild.name : guild.name} />
			<ModalBody>
				<Text tag="p" variant="text-sm/normal">{deleting?.preview
					? "This removes only the sample channel in this preview."
					: "This permanently deletes the Discord channel and its messages. It won’t remove the bot or its registration."}</Text>
				{deleteError && <Text role="alert" color="text-feedback-critical" variant="text-sm/normal">{deleteError}</Text>}
			</ModalBody>
			<ModalActionBar actions={[
				{ text: "Cancel", variant: "secondary", disabled: busy, onClick: () => setDeleting(null) },
				{ text: "Delete app channel", variant: "critical-primary", disabled: busy || !deleting,
					loading: busy, onClick: () => void remove() },
			]} />
		</Modal>
	</section>;
}
