import { type ReactNode, useEffect, useEffectEvent, useState } from "react";
import { Button, Combobox, Modal, ModalActionBar, ModalBody, ModalHeader, Select, Switch, Text } from "@discord/mana";
import { describeActivityError } from "../activity/http";
import type { ActivityJsonFetcher } from "../activity/request-types";

const endpoint = "/api/admin/tracker/server-settings";
const none = "none";
type RoleField = "applicationRoleId" | "libraryDeveloperRoleId" | "botDeveloperRoleId" | "userRoleId";
type Draft = Record<RoleField, string | null> & { libraryMappings: Record<string, string>; libraryRoleMappingsEnabled: boolean; autoAssignApplicationRole: boolean; libraryDevelopersCanViewUnpublished: boolean; botDevelopersCanViewUnpublished: boolean };
type Guild = { id: string; name: string; isPrimary: boolean };
type Role = { id: string; name: string; assignableToBots: boolean };
type Library = { id: string; name: string; isActive: boolean };
type Snapshot = Draft & { revision: number; roles: Role[]; libraries: Library[] };
type Editor = { snapshot: Snapshot; draft: Draft };
const roleFields: { key: RoleField; label: string; description: string }[] = [
	{ key: "applicationRoleId", label: "Application role", description: "Choose the role to use when auto-assigning roles to new bots." },
	{ key: "libraryDeveloperRoleId", label: "Library Developer role", description: "Lets members use Test Bots. If library role mappings are on, members can also edit the libraries linked to their other roles." },
	{ key: "botDeveloperRoleId", label: "Bot Developer role", description: "Lets members request, claim, and manage their own test bots in this server." },
	{ key: "userRoleId", label: "User role", description: "Lets members request, claim, and manage their own test bots. Does not grant tracker editing or unpublished tracker access." },
];

function SettingRow({ label, description, children }: { label: string; description?: string; children: ReactNode }) {
	return <div className="server-setting-row">
		<div className="server-setting-copy">
			<Text tag="p" variant="text-md/semibold">{label}</Text>
			{description && <Text tag="p" variant="text-sm/normal" color="text-secondary">{description}</Text>}
		</div>
		<div className="server-setting-value">{children}</div>
	</div>;
}

function disableMappings(draft: Draft): Pick<Draft, "libraryRoleMappingsEnabled" | "libraryMappings"> {
	return { libraryRoleMappingsEnabled: false, libraryMappings: Object.fromEntries(
		Object.entries(draft.libraryMappings).filter(([, library]) => !!library),
	) };
}

function draftOf(value: Snapshot): Draft {
	return {
		applicationRoleId: value.applicationRoleId, autoAssignApplicationRole: value.autoAssignApplicationRole ?? false,
		libraryDeveloperRoleId: value.libraryDeveloperRoleId, libraryDevelopersCanViewUnpublished: value.libraryDevelopersCanViewUnpublished ?? false,
		botDevelopersCanViewUnpublished: value.botDevelopersCanViewUnpublished ?? false,
		libraryRoleMappingsEnabled: value.libraryRoleMappingsEnabled ?? false,
		botDeveloperRoleId: value.botDeveloperRoleId, userRoleId: value.userRoleId, libraryMappings: { ...value.libraryMappings },
	};
}

export function ServerSettingsPanel({ fetchActivityJson, onSaved }: { fetchActivityJson: ActivityJsonFetcher; onSaved: () => void }) {
	const [guilds, setGuilds] = useState<Guild[] | null>(null);
	const [guildId, setGuildId] = useState("");
	const [editors, setEditors] = useState<Record<string, Editor>>({});
	const [loadError, setLoadError] = useState("");
	const [saveError, setSaveError] = useState("");
	const [reload, setReload] = useState(0);
	const [confirm, setConfirm] = useState(false);
	const [busy, setBusy] = useState(false);
	const request = useEffectEvent((path: string, signal: AbortSignal) =>
		path ? fetchActivityJson<Snapshot>(endpoint + "/" + encodeURIComponent(path), { signal })
			: fetchActivityJson<Guild[]>(endpoint, { signal }));
	const editor = editors[guildId];

	useEffect(() => {
		const controller = new AbortController();
		void request("", controller.signal).then((result) => {
			if (controller.signal.aborted || !Array.isArray(result)) return;
			setGuilds(result);
			setGuildId((previous) => previous || result[0]?.id || "");
		}).catch((cause) => { if (!controller.signal.aborted) setLoadError(describeActivityError(cause)); });
		return () => controller.abort();
	}, [reload]);

	useEffect(() => {
		if (!guildId || editor) return;
		const controller = new AbortController();
		void request(guildId, controller.signal).then((result) => {
			if (controller.signal.aborted || Array.isArray(result)) return;
			setEditors((previous) => ({ ...previous, [guildId]: { snapshot: result, draft: draftOf(result) } }));
		}).catch((cause) => { if (!controller.signal.aborted) setLoadError(describeActivityError(cause)); });
		return () => controller.abort();
	}, [guildId, reload, editor]);

	function updateDraft(edit: (draft: Draft) => Draft) {
		setEditors((previous) => ({ ...previous, [guildId]: { ...previous[guildId], draft: edit(previous[guildId].draft) } }));
	}

	async function save() {
		if (!editor || busy) return;
		setBusy(true);
		setSaveError("");
		try {
			const draft = editor.draft;
			const result = await fetchActivityJson<{ revision: number }>(endpoint + "/" + encodeURIComponent(guildId), {
				method: "PUT", headers: { "Content-Type": "application/json" },
				body: JSON.stringify({ ...draft, expectedRevision: editor.snapshot.revision }),
			});
			setEditors((previous) => ({ ...previous, [guildId]: { snapshot: { ...editor.snapshot, ...draft, revision: result.revision }, draft } }));
			setConfirm(false);
			onSaved();
		} catch (cause) {
			setSaveError(describeActivityError(cause));
		} finally {
			setBusy(false);
		}
	}

	const draft = editor?.draft;
	const testBotsEnabled = !!(draft?.libraryDeveloperRoleId || draft?.botDeveloperRoleId || draft?.userRoleId);
	const guild = guilds?.find((item) => item.id === guildId);
	const dirty = !!editor && JSON.stringify(editor.draft) !== JSON.stringify(draftOf(editor.snapshot));

	function renderRoleField(key: RoleField) {
		if (!editor || !draft) return null;
		const { label, description } = roleFields.find((role) => role.key === key)!;
		const options = editor.snapshot.roles.filter((role) => key !== "applicationRoleId" || role.assignableToBots)
			.map((role) => ({ value: role.id, label: role.name, disabled: false }));
		const current = draft[key];
		const privateGrant = key === "libraryDeveloperRoleId" ? "libraryDevelopersCanViewUnpublished"
			: key === "botDeveloperRoleId" ? "botDevelopersCanViewUnpublished" : null;
		if (current && !options.some((role) => role.value === current))
			options.push({ value: current, label: "Unavailable role " + current, disabled: true });
		return <SettingRow key={key} label={label} description={description}>
			<Combobox aria-label={label} value={current ?? none} disabled={busy}
				options={[{ value: none, label: "Off", disabled: false }, ...options]}
				onChange={(value) => {
					if (typeof value !== "string") return;
					updateDraft((previous) => ({
						...previous, [key]: value === none ? null : value,
						autoAssignApplicationRole: key === "applicationRoleId" && value === none ? false : previous.autoAssignApplicationRole,
						...(key === "libraryDeveloperRoleId" && value === none ? disableMappings(previous) : {}),
						...(privateGrant && previous[key] !== value ? { [privateGrant]: false } : {}),
					}));
				}} />
				{key === "applicationRoleId" && <div className="server-setting-toggle">
					<Switch label="Auto-assign to new bots" checked={draft.autoAssignApplicationRole} disabled={!draft.applicationRoleId || busy}
						onChange={(checked) => updateDraft((previous) => ({ ...previous, autoAssignApplicationRole: checked }))} />
				</div>}
				{privateGrant && <div className="server-setting-toggle">
					<Switch label="Can view unpublished trackers" checked={draft[privateGrant]} disabled={!current || busy}
						onChange={(checked) => updateDraft((previous) => ({ ...previous, [privateGrant]: checked }))} />
				</div>}
			</SettingRow>;
	}

	return <section className="form-stack server-settings-panel" aria-label="Server settings">
		<header className="server-settings-header">
			<Text tag="h2" variant="heading-lg/semibold">Server settings</Text>
			{!!guilds?.length && <div className="server-settings-server-picker">
			<Select<string> label="Server" fullWidth value={guildId} disabled={busy}
				options={guilds.map(({ id, name, isPrimary }) => ({ value: id, label: isPrimary ? name + " (Primary)" : name }))}
				onChange={(value) => { setLoadError(""); setGuildId(value); }} />
			</div>}
		</header>
		{loadError ? <>
			<Text tag="p" variant="text-sm/normal" color="text-feedback-critical" role="alert">{loadError}</Text>
			<div><Button text="Retry" variant="secondary" onClick={() => { setLoadError(""); setReload((value) => value + 1); }} /></div>
		</> : !guilds || (!editor && guildId) ? <Text tag="p" variant="text-sm/normal" role="status">Loading server settings…</Text> : null}
		{guilds?.length === 0 && <Text tag="p" variant="text-sm/normal">No servers are configured.</Text>}
		{editor && draft && <div className="form-stack">
			<section className="server-setting-group" aria-labelledby="server-bot-setup-heading">
				<Text id="server-bot-setup-heading" tag="h3" variant="heading-sm/semibold">Bot setup</Text>
				{renderRoleField("applicationRoleId")}
			</section>
			<section className="server-setting-group" aria-labelledby="server-library-access-heading">
				<Text id="server-library-access-heading" tag="h3" variant="heading-sm/semibold">Library access</Text>
				{renderRoleField("libraryDeveloperRoleId")}
				<SettingRow label="Library role mappings" description="Link server roles to specific libraries. Turning this off keeps the mappings but stops granting editing access through them.">
					<Switch label="Enable library role mappings" checked={draft.libraryRoleMappingsEnabled}
						disabled={!draft.libraryDeveloperRoleId || busy}
						onChange={(checked) => updateDraft((previous) => ({ ...previous,
							...(checked ? { libraryRoleMappingsEnabled: true } : disableMappings(previous)),
						}))} />
				</SettingRow>
				{draft.libraryDeveloperRoleId && draft.libraryRoleMappingsEnabled && <details key={guildId} className="tracker-media-details server-library-mappings">
					<summary className="tracker-media-summary">
						<Text tag="span" variant="text-sm/semibold">Manage mappings ({Object.keys(draft.libraryMappings).length})</Text>
						<svg className="tracker-media-chevron" viewBox="0 0 24 24" aria-hidden="true"><path d="m6 9 6 6 6-6" /></svg>
					</summary>
					<div className="server-setting-group">
						{editor.snapshot.roles.filter((role) => role.id in draft.libraryMappings).map((role) => {
							const value = draft.libraryMappings[role.id];
							const choices = editor.snapshot.libraries.filter((library) => library.isActive)
								.map((library) => ({ value: library.id, label: library.name }));
							if (value && !choices.some((library) => library.value === value))
								choices.push({ value, label: editor.snapshot.libraries.find((library) => library.id === value)?.name ?? value });
							return <SettingRow key={role.id} label={role.name}>
								<Select<string> label={role.name + " library"} fullWidth value={value || none}
								options={[{ value: none, label: "Remove mapping" }, ...choices]}
								onChange={(next) => updateDraft((previous) => {
									const mappings = { ...previous.libraryMappings };
									if (next === none) delete mappings[role.id]; else mappings[role.id] = next;
									return { ...previous, libraryMappings: mappings };
								})} />
							</SettingRow>;
						})}
						{Object.keys(draft.libraryMappings).filter((id) => !editor.snapshot.roles.some((role) => role.id === id)).map((id) =>
							<div key={id}><Button text={`Remove unavailable role ${id}`} size="sm" variant="secondary"
								onClick={() => updateDraft((previous) => {
									const mappings = { ...previous.libraryMappings };
									delete mappings[id];
									return { ...previous, libraryMappings: mappings };
								})} /></div>)}
						{editor.snapshot.roles.some((role) => !(role.id in draft.libraryMappings)) &&
							<SettingRow label="Add a mapping" description="Pick a Discord role, then choose its library.">
							<Combobox aria-label="Add a library role mapping" placeholder="Search roles" value="" disabled={busy}
								options={editor.snapshot.roles.filter((role) => !(role.id in draft.libraryMappings))
									.map((role) => ({ value: role.id, label: role.name }))}
								onChange={(role) => { if (typeof role === "string" && role) updateDraft((previous) => ({ ...previous, libraryMappings: { ...previous.libraryMappings, [role]: "" } })); }} />
							</SettingRow>}
					</div>
				</details>}
			</section>
			<section className="server-setting-group" aria-labelledby="server-test-bots-heading">
				<Text id="server-test-bots-heading" tag="h3" variant="heading-sm/semibold">Test Bots access</Text>
				<Text tag="p" variant="text-sm/normal" color="text-secondary">Members need at least one configured Library Developer, Bot Developer, or User role in this server.</Text>
				{renderRoleField("botDeveloperRoleId")}
				{renderRoleField("userRoleId")}
				{!testBotsEnabled && <Text tag="p" variant="text-sm/normal" color="text-secondary">Test Bots is off for this server.</Text>}
			</section>
			<div><Button text="Review changes" variant="primary" disabled={!dirty || busy || draft.libraryRoleMappingsEnabled
				&& Object.values(draft.libraryMappings).some((value) => !value)}
				onClick={() => { setSaveError(""); setConfirm(true); }} /></div>
			<Modal open={confirm} onClose={() => setConfirm(false)} dismissable={!busy} size="md">
				<ModalHeader title="Save server settings?" subtitle={guild?.name} />
				<ModalBody>
					<Text tag="p" variant="text-sm/normal">{testBotsEnabled
						? "Test Bots will be available to members with at least one configured Library Developer, Bot Developer, or User role." : "Test Bots will be unavailable to members of this server."}</Text>
					<Text tag="p" variant="text-sm/normal">{[draft.libraryDevelopersCanViewUnpublished ? "Library Developers" : null,
						draft.botDevelopersCanViewUnpublished ? "Bot Developers" : null].filter(Boolean).join(" and ") || "No developer role"}
						{draft.libraryDevelopersCanViewUnpublished || draft.botDevelopersCanViewUnpublished
							? " will be able to view unpublished trackers." : " will grant access to unpublished trackers."}</Text>
					{editor.snapshot.libraryRoleMappingsEnabled && !draft.libraryRoleMappingsEnabled && <Text tag="p" variant="text-sm/normal">Library role mappings will stop granting edit access. The mappings will be kept.</Text>}
					{saveError && <Text tag="p" variant="text-sm/normal" color="text-feedback-critical" role="alert">{saveError}</Text>}
				</ModalBody>
				<ModalActionBar actions={[
					{ text: "Cancel", variant: "secondary", disabled: busy, onClick: () => setConfirm(false) },
					{ text: "Save settings", variant: "primary", loading: busy, onClick: () => void save() },
				]} />
			</Modal>
		</div>}
	</section>;
}
