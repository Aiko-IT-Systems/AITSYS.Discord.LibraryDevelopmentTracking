import {
	ActivitySectionHeading,
	ActivitySectionStatus,
} from "../activity/activity-heading";
import { type ReactNode, useEffect, useEffectEvent, useState } from "react";
import {
	Button,
	Combobox,
	Modal,
	ModalActionBar,
	ModalBody,
	ModalHeader,
	Select,
	Switch,
	TabBar,
	Text,
	ChevronSmallDownIcon,
} from "@discord/mana";
import { getLanguageIcon } from "../icons";
import { describeActivityError } from "../activity/http";
import type { ActivityJsonFetcher } from "../activity/request-types";

import { docsCollectionsEndpoint, type DocsCollectionSummary } from "./docs-collections";

const endpoint = "/api/v1/admin/servers";
const none = "none";
type RoleField =
	| "applicationRoleId"
	| "libraryDeveloperRoleId"
	| "botDeveloperRoleId"
	| "userRoleId";
const startingPages = [
	{ value: "trackers", label: "Tracker" },
	{ value: "test-bots", label: "Manage Apps" },
	{ value: "docs", label: "Docs" },
] as const;
type StartingPage = (typeof startingPages)[number]["value"];
type Draft = Record<RoleField, string | null> & {
	startingPage: StartingPage;
	hideDocsTab: boolean;
	docsCollectionId: string;
	hideTrackerTab: boolean;
	libraryMappings: Record<string, string>;
	libraryRoleMappingsEnabled: boolean;
	autoAssignApplicationRole: boolean;
	libraryDevelopersCanViewUnpublished: boolean;
	botDevelopersCanViewUnpublished: boolean;
	allowTestingShowcases: boolean;
	allowAppChannelCreation: boolean;
	allowAppChannelCategories: boolean;
	appChannelCategoryId: string | null;
	appChannelBeforeCategoryId: string | null;
};
type Guild = { id: string; name: string; isPrimary: boolean };
type Role = { id: string; name: string; assignableToBots: boolean };
type Library = {
	id: string;
	name: string;
	isActive: boolean;
	discordRoleId?: string | null;
	language?: string | null;
};
type Snapshot = Draft & {
	revision: number;
	roles: Role[];
	libraries: Library[];
	categories?: { id: string; name: string }[];
};
type Editor = { snapshot: Snapshot; draft: Draft };
const settingsTabs = [
	{ id: "server-roles", label: "Roles" },
	{ id: "server-activity", label: "Activity" },
	{ id: "server-library", label: "Library access" },
	{ id: "server-channels", label: "App channels" },
] as const;
type SettingsTab = (typeof settingsTabs)[number]["id"];
const roleFields: { key: RoleField; label: string; description?: string }[] = [
	{
		key: "applicationRoleId",
		label: "Application role",
		description: "For newly added bots.",
	},
	{
		key: "libraryDeveloperRoleId",
		label: "Library Developer role",
		description: "Can edit libraries assigned through role mappings.",
	},
	{
		key: "botDeveloperRoleId",
		label: "Bot Developer role",
	},
	{
		key: "userRoleId",
		label: "User role",
		description: "No extra tracker access.",
	},
];

function SettingRow({
	label,
	icon,
	description,
	children,
}: {
	label: string;
	icon?: ReactNode;
	description?: string;
	children: ReactNode;
}) {
	return (
		<div className="server-setting-row">
			<div className="server-setting-copy">
				<Text tag="p" variant="text-md/semibold">
					{icon ? (
						<span className="server-setting-library-label">
							{icon}
							<span>{label}</span>
						</span>
					) : (
						label
					)}
				</Text>
				{description && (
					<Text
						tag="p"
						variant="text-sm/normal"
						color="text-secondary"
					>
						{description}
					</Text>
				)}
			</div>
			<div className="server-setting-value">{children}</div>
		</div>
	);
}

function resolveMapping(
	libraries: Library[],
	roleId: string,
	value: string,
): Library | undefined {
	if (
		/^[\da-f]{8}-[\da-f]{4}-[\da-f]{4}-[\da-f]{4}-[\da-f]{12}$/i.test(value)
	)
		return libraries.find(
			(library) => library.id.toLowerCase() === value.toLowerCase(),
		);

	return (
		libraries.find((library) => library.discordRoleId === roleId) ??
		libraries.find(
			(library) =>
				!library.discordRoleId &&
				library.name.toLowerCase() === value.toLowerCase(),
		) ??
		libraries.find((library) => library.id === value)
	);
}

function LibraryMappingsEditor({
	libraries,
	roles,
	mappings,
	disabled,
	onChange,
}: {
	libraries: Library[];
	roles: Role[];
	mappings: Record<string, string>;
	disabled: boolean;
	onChange: (mappings: Record<string, string>) => void;
}) {
	const mappedRoles = new Map<string, string[]>();
	const unresolved: [string, string][] = [];
	for (const [roleId, value] of Object.entries(mappings)) {
		const library = resolveMapping(libraries, roleId, value);
		if (library)
			mappedRoles.set(library.id, [
				...(mappedRoles.get(library.id) ?? []),
				roleId,
			]);
		else unresolved.push([roleId, value]);
	}
	const roleName = (id: string) =>
		roles.find((role) => role.id === id)?.name ?? "Unavailable role " + id;

	return (
		<div className="server-setting-group">
			{libraries
				.filter(
					(library) =>
						library.isActive || mappedRoles.has(library.id),
				)
				.map((library) => {
					const assigned = mappedRoles.get(library.id) ?? [];
					const current =
						assigned.length > 1
							? "multiple"
							: (assigned[0] ?? none);
					const options = [
						{ value: none, label: "Unmapped" },
						...roles
							.filter(
								(role) =>
									assigned.includes(role.id) ||
									(library.isActive &&
										!(role.id in mappings)),
							)
							.map((role) => ({
								value: role.id,
								label: role.name,
							})),
						...assigned
							.filter(
								(id) => !roles.some((role) => role.id === id),
							)
							.map((id) => ({
								value: id,
								label: roleName(id),
								disabled: true,
							})),
						...(assigned.length > 1
							? [
									{
										value: "multiple",
										label: "Multiple roles",
										disabled: true,
									},
								]
							: []),
					];
					const LanguageIcon = getLanguageIcon(
						library.language ?? "",
					);
					return (
						<SettingRow
							key={library.id}
							label={library.name}
							icon={
								<LanguageIcon
									size={20}
									className="library-language-icon"
								/>
							}
							description={
								assigned.length > 1
									? "Existing roles: " +
										assigned.map(roleName).join(", ") +
										". Choose one role to replace them."
									: library.isActive
										? undefined
										: "Archived library"
							}
						>
							<Combobox
								aria-label={library.name + " role"}
								options={options}
								value={current}
								disabled={disabled}
								onChange={(value) => {
									if (
										typeof value !== "string" ||
										value === current ||
										value === "multiple"
									)
										return;
									const next = { ...mappings };
									for (const id of assigned) delete next[id];
									if (value !== none)
										next[value] =
											mappings[value] ?? library.id;
									onChange(next);
								}}
							/>
						</SettingRow>
					);
				})}
			{!libraries.some(
				(library) => library.isActive || mappedRoles.has(library.id),
			) &&
				unresolved.length === 0 && (
					<Text
						tag="p"
						variant="text-sm/normal"
						color="text-secondary"
					>
						No libraries to map.
					</Text>
				)}
			{unresolved.map(([roleId, value]) => (
				<SettingRow
					key={roleId}
					label={value}
					description={
						roleName(roleId) +
						" is mapped to a library no longer in the catalog."
					}
				>
					<Button
						text="Remove mapping"
						variant="secondary"
						size="sm"
						disabled={disabled}
						onClick={() => {
							const next = { ...mappings };
							delete next[roleId];
							onChange(next);
						}}
					/>
				</SettingRow>
			))}
		</div>
	);
}

function draftOf(value: Snapshot): Draft {
	return {
		applicationRoleId: value.applicationRoleId,
		autoAssignApplicationRole: value.autoAssignApplicationRole ?? false,
		libraryDeveloperRoleId: value.libraryDeveloperRoleId,
		libraryDevelopersCanViewUnpublished:
			value.libraryDevelopersCanViewUnpublished ?? false,
		botDevelopersCanViewUnpublished:
			value.botDevelopersCanViewUnpublished ?? false,
		libraryRoleMappingsEnabled: value.libraryRoleMappingsEnabled ?? false,
		allowTestingShowcases: value.allowTestingShowcases ?? false,
		startingPage:
			value.startingPage === "test-bots" || value.startingPage === "docs" ? value.startingPage : "trackers",
		hideDocsTab: value.hideDocsTab ?? false,
		docsCollectionId: value.docsCollectionId ?? "",
	hideTrackerTab: value.hideTrackerTab ?? false,
		allowAppChannelCreation: value.allowAppChannelCreation ?? false,
		allowAppChannelCategories: value.allowAppChannelCategories ?? false,
		appChannelCategoryId: value.appChannelCategoryId ?? null,
		appChannelBeforeCategoryId: value.appChannelBeforeCategoryId ?? null,
		botDeveloperRoleId: value.botDeveloperRoleId,
		userRoleId: value.userRoleId,
		libraryMappings: { ...value.libraryMappings },
	};
}

export function ServerSettingsPanel({
	readOnly,
	initialGuildId,
	showDocsCollections,
	docsCollectionsVersion,
	fetchActivityJson,
	onSaved,
}: {
	readOnly: boolean;
	initialGuildId?: string | null;
	showDocsCollections: boolean;
	docsCollectionsVersion: number;
	fetchActivityJson: ActivityJsonFetcher;
	onSaved: () => void;
}) {
	const [section, setSection] = useState<SettingsTab>("server-roles");
	const [guilds, setGuilds] = useState<Guild[] | null>(null);
	const [guildId, setGuildId] = useState("");
	const [editors, setEditors] = useState<Record<string, Editor>>({});
	const [loadError, setLoadError] = useState("");
	const [sync, setSync] = useState<{
		guildId: string;
		message: string;
		busy: boolean;
	} | null>(null);
	const [saveError, setSaveError] = useState("");
	const [reload, setReload] = useState(0);
	const [confirm, setConfirm] = useState(false);
	const [busy, setBusy] = useState(false);
	const request = useEffectEvent((path: string, signal: AbortSignal) =>
		path
			? fetchActivityJson<Snapshot>(
					endpoint + "/" + encodeURIComponent(path) + "/settings",
					{ signal },
				)
			: fetchActivityJson<Guild[]>(endpoint, { signal }),
	);
	const editor = editors[guildId];
	const [docsCollections, setDocsCollections] = useState<DocsCollectionSummary[] | null>(null);
	const [docsCollectionsFailed, setDocsCollectionsFailed] = useState(false);
	const loadCollections = useEffectEvent((signal: AbortSignal) =>
		fetchActivityJson<DocsCollectionSummary[]>(docsCollectionsEndpoint, { signal }));
	useEffect(() => {
		if (!showDocsCollections || section !== "server-activity") return;
		const abort = new AbortController();
		setDocsCollectionsFailed(false);
		void loadCollections(abort.signal).then((items) => {
			if (!abort.signal.aborted) setDocsCollections(items);
		}).catch(() => {
			if (!abort.signal.aborted) setDocsCollectionsFailed(true);
		});
		return () => abort.abort();
	}, [showDocsCollections, section, docsCollectionsVersion]);

	useEffect(() => {
		const controller = new AbortController();
		void request("", controller.signal)
			.then((result) => {
				if (controller.signal.aborted || !Array.isArray(result)) return;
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
					setLoadError(describeActivityError(cause));
			});
		return () => controller.abort();
	}, [initialGuildId, reload]);

	useEffect(() => {
		if (!guildId || editor) return;
		const controller = new AbortController();
		void request(guildId, controller.signal)
			.then((result) => {
				if (controller.signal.aborted || Array.isArray(result)) return;
				setEditors((previous) => ({
					...previous,
					[guildId]: { snapshot: result, draft: draftOf(result) },
				}));
			})
			.catch((cause) => {
				if (!controller.signal.aborted)
					setLoadError(describeActivityError(cause));
			});
		return () => controller.abort();
	}, [guildId, reload, editor]);

	function updateDraft(edit: (draft: Draft) => Draft) {
		setEditors((previous) => ({
			...previous,
			[guildId]: {
				...previous[guildId],
				draft: edit(previous[guildId].draft),
			},
		}));
	}

	async function save() {
		if (!editor || busy || readOnly) return;
		setBusy(true);
		setSaveError("");
		try {
			const draft = editor.draft.libraryRoleMappingsEnabled
				? editor.draft
				: {
						...editor.draft,
						libraryMappings: { ...editor.snapshot.libraryMappings },
					};
			const result = await fetchActivityJson<{ revision: number }>(
				endpoint + "/" + encodeURIComponent(guildId) + "/settings",
				{
					method: "PUT",
					headers: { "Content-Type": "application/json" },
					body: JSON.stringify({
						...draft,
						expectedRevision: editor.snapshot.revision,
					}),
				},
			);
			setEditors((previous) => ({
				...previous,
				[guildId]: {
					snapshot: {
						...editor.snapshot,
						...draft,
						revision: result.revision,
					},
					draft,
				},
			}));
			setConfirm(false);
			onSaved();
		} catch (cause) {
			setSaveError(describeActivityError(cause));
		} finally {
			setBusy(false);
		}
	}

	const draft = editor?.draft;
	const testBotsEnabled = !!(
		draft?.libraryDeveloperRoleId ||
		draft?.botDeveloperRoleId ||
		draft?.userRoleId
	);
	const guild = guilds?.find((item) => item.id === guildId);
	const dirty =
		!!editor &&
		JSON.stringify(editor.draft) !==
			JSON.stringify(draftOf(editor.snapshot));

	function renderRoleField(key: RoleField) {
		if (!editor || !draft) return null;
		const { label, description } = roleFields.find(
			(role) => role.key === key,
		)!;
		const options = editor.snapshot.roles
			.filter(
				(role) => key !== "applicationRoleId" || role.assignableToBots,
			)
			.map((role) => ({
				value: role.id,
				label: role.name,
				disabled: false,
			}));
		const current = draft[key];
		const privateGrant =
			key === "libraryDeveloperRoleId"
				? "libraryDevelopersCanViewUnpublished"
				: key === "botDeveloperRoleId"
					? "botDevelopersCanViewUnpublished"
					: null;
		if (current && !options.some((role) => role.value === current))
			options.push({
				value: current,
				label: "Unavailable role " + current,
				disabled: true,
			});
		return (
			<SettingRow key={key} label={label} description={description}>
				<Combobox
					aria-label={label}
					value={current ?? none}
					disabled={busy || readOnly}
					options={[
						{ value: none, label: "Off", disabled: false },
						...options,
					]}
					onChange={(value) => {
						if (typeof value !== "string") return;
						updateDraft((previous) => ({
							...previous,
							[key]: value === none ? null : value,
							autoAssignApplicationRole:
								key === "applicationRoleId" && value === none
									? false
									: previous.autoAssignApplicationRole,
							...(key === "libraryDeveloperRoleId" &&
							value === none
								? { libraryRoleMappingsEnabled: false }
								: {}),
							...(privateGrant && previous[key] !== value
								? { [privateGrant]: false }
								: {}),
						}));
					}}
				/>
				{key === "applicationRoleId" && (
					<div className="server-setting-toggle">
						<Switch
							label="Auto-assign to new bots"
							checked={draft.autoAssignApplicationRole}
							disabled={
								!draft.applicationRoleId || busy || readOnly
							}
							onChange={(checked) =>
								updateDraft((previous) => ({
									...previous,
									autoAssignApplicationRole: checked,
								}))
							}
						/>
					</div>
				)}
				{privateGrant && (
					<div className="server-setting-toggle">
						<Switch
							label="Can view unpublished trackers"
							checked={draft[privateGrant]}
							disabled={!current || busy || readOnly}
							onChange={(checked) =>
								updateDraft((previous) => ({
									...previous,
									[privateGrant]: checked,
								}))
							}
						/>
					</div>
				)}
			</SettingRow>
		);
	}

	return (
		<section className="server-settings-panel" aria-label="Server settings">
			<ActivitySectionHeading
				title="Server settings"
				className="server-settings-heading"
				description="Roles, Activity tabs, library access, and app channels."
				actions={
					!!guilds?.length && (
						<div className="server-settings-picker">
							<Select<string>
								label="Server"
								fullWidth
								value={guildId}
								disabled={busy}
								options={guilds.map(
									({ id, name, isPrimary }) => ({
										value: id,
										label: name,
										description: isPrimary
											? "Primary server"
											: undefined,
									}),
								)}
								onChange={(value) => {
									setLoadError("");
									setGuildId(value);
								}}
							/>
						</div>
					)
				}
			/>
			{loadError ? (
				<ActivitySectionStatus
					error
					onRetry={() => {
						setLoadError("");
						setReload((value) => value + 1);
					}}
				>
					{loadError}
				</ActivitySectionStatus>
			) : !guilds || (!editor && guildId) ? (
				<ActivitySectionStatus loading>
					Loading server settings…
				</ActivitySectionStatus>
			) : null}
			{guilds?.length === 0 && (
				<ActivitySectionStatus>
					No servers are configured.
				</ActivitySectionStatus>
			)}
			{editor && draft && (
				<div className="server-settings-editor">
					<TabBar
						type="top-pill"
						selectedItem={section}
						aria-label="Server settings sections"
						onItemSelect={(id) => {
							const tab = settingsTabs.find(
								(item) => item.id === id,
							);
							if (tab) setSection(tab.id);
						}}
						className="server-settings-tabs"
					>
						{settingsTabs.map(({ id, label }) => (
							<TabBar.Item key={id} id={id}>
								{label}
							</TabBar.Item>
						))}
					</TabBar>
					<TabBar.Panel
						id="server-roles"
						aria-label="Roles"
						hidden={section !== "server-roles"}
						className="server-settings-fields"
					>
						<section
							className="server-setting-group"
							aria-labelledby="server-bot-setup-heading"
						>
							<Text
								id="server-bot-setup-heading"
								tag="h3"
								variant="heading-sm/semibold"
							>
								Bot setup
							</Text>
							{renderRoleField("applicationRoleId")}
						</section>
						<section
							className="server-setting-group"
							aria-labelledby="server-test-bots-heading"
						>
							<Text
								id="server-test-bots-heading"
								tag="h3"
								variant="heading-sm/semibold"
							>
								Bot registration access
							</Text>
							<Text
								tag="p"
								variant="text-sm/normal"
								color="text-subtle"
							>
								Members with any of these roles can request, claim, and manage bots.
							</Text>
							{renderRoleField("libraryDeveloperRoleId")}
							{renderRoleField("botDeveloperRoleId")}
							{renderRoleField("userRoleId")}
							{!testBotsEnabled && (
								<Text
									tag="p"
									variant="text-sm/normal"
									color="text-subtle"
								>
									Bot registration is off for this server.
								</Text>
							)}
						</section>
					</TabBar.Panel>
					<TabBar.Panel
						id="server-activity"
						aria-label="Activity"
						hidden={section !== "server-activity"}
						className="server-settings-fields"
					>
						<section
							className="server-setting-group"
							aria-labelledby="server-activity-heading"
						>
							<Text
								id="server-activity-heading"
								tag="h3"
								variant="heading-sm/semibold"
							>
								Activity
							</Text>
							<SettingRow
								label="Starting page"
								description="The first page members see when they open the Activity."
							>
								<Select<StartingPage>
									label="Starting page"
									fullWidth
									disabled={busy || readOnly}
									value={
										draft.startingPage === "docs" && !draft.hideDocsTab ? "docs"
											: draft.hideTrackerTab || draft.startingPage === "test-bots" ? "test-bots" : "trackers"
									}
									options={startingPages.filter(({ value }) =>
										(value !== "trackers" || !draft.hideTrackerTab) && (value !== "docs" || !draft.hideDocsTab))}
									onChange={(startingPage) =>
										updateDraft((previous) => ({
											...previous,
											startingPage,
										}))
									}
								/>
							</SettingRow>
							<SettingRow
								label="Tracker tab"
								description="Hide Tracker and Libraries. Members can still start on Docs or Manage Apps."
							>
								<Switch
									label="Hide Tracker tab"
									checked={draft.hideTrackerTab}
									disabled={busy || readOnly}
									onChange={(hideTrackerTab) =>
										updateDraft((previous) => ({
											...previous,
											hideTrackerTab,
										}))
									}
								/>
							</SettingRow>
							<SettingRow
								label="Docs tab"
								description="Hide Docs and Diff in this server. Tracker permissions stay the same."
							>
								<Switch
									label="Hide Docs tab"
									checked={draft.hideDocsTab}
									disabled={busy || readOnly}
									onChange={(hideDocsTab) =>
										updateDraft((previous) => ({
											...previous,
											hideDocsTab,
										}))
									}
								/>
							</SettingRow>
							{showDocsCollections && (
								<SettingRow label="Docs source" description="Collections are visible to members with the User role configured for this server.">
									<Select<string>
										label="Docs source"
										fullWidth
										disabled={busy || readOnly || draft.hideDocsTab || !docsCollections || docsCollectionsFailed}
										value={draft.docsCollectionId || none}
										options={[
											{ value: none, label: "Tracker Docs (default)" },
											...(docsCollections ?? []).map(({ id, name }) => ({ value: id, label: name })),
										]}
										onChange={(source) => updateDraft((previous) => ({ ...previous, docsCollectionId: source === none ? "" : source }))}
									/>
									{docsCollectionsFailed && <Text variant="text-sm/normal" color="text-subtle">Collections could not be loaded.</Text>}
								</SettingRow>
							)}
						</section>
					</TabBar.Panel>
					<TabBar.Panel
						id="server-library"
						aria-label="Library access"
						hidden={section !== "server-library"}
						className="server-settings-fields"
					>
						<section
							className="server-setting-group"
							aria-labelledby="server-library-access-heading"
						>
							<Text
								id="server-library-access-heading"
								tag="h3"
								variant="heading-sm/semibold"
							>
								Library access
							</Text>
							{!draft.libraryDeveloperRoleId && (
								<Text
									tag="p"
									variant="text-sm/normal"
									color="text-subtle"
								>
									Choose a Library Developer role in Roles to
									enable mappings.
								</Text>
							)}
							<SettingRow
								label="Library role mappings"
								description="Give roles edit access to specific libraries. Turning this off keeps your mappings."
							>
								<Switch
									label="Enable library role mappings"
									checked={draft.libraryRoleMappingsEnabled}
									disabled={
										!draft.libraryDeveloperRoleId ||
										busy ||
										readOnly
									}
									onChange={(checked) =>
										updateDraft((previous) => ({
											...previous,
											libraryRoleMappingsEnabled: checked,
										}))
									}
								/>
							</SettingRow>
							{draft.libraryDeveloperRoleId &&
								draft.libraryRoleMappingsEnabled && (
									<details
										key={guildId}
										className="tracker-media-details server-library-mappings"
									>
										<summary className="tracker-media-summary">
											<Text
												tag="span"
												variant="text-sm/semibold"
											>
												Manage mappings (
												{
													Object.keys(
														draft.libraryMappings,
													).length
												}
												)
											</Text>
											<ChevronSmallDownIcon
												className="tracker-media-chevron"
												size={20}
												aria-hidden="true"
											/>
										</summary>
										<LibraryMappingsEditor
											libraries={
												editor.snapshot.libraries
											}
											roles={editor.snapshot.roles}
											mappings={draft.libraryMappings}
											disabled={busy || readOnly}
											onChange={(libraryMappings) =>
												updateDraft((previous) => ({
													...previous,
													libraryMappings,
												}))
											}
										/>
									</details>
								)}
						</section>
						<section
							className="server-setting-group"
							aria-labelledby="server-showcases-heading"
						>
							<Text
								id="server-showcases-heading"
								tag="h3"
								variant="heading-sm/semibold"
							>
								Component showcases
							</Text>
							<SettingRow
								label="Allow testing showcases"
								description="Let members try unreleased components in private replies."
							>
								<Switch
									label="Allow testing showcases"
									checked={draft.allowTestingShowcases}
									disabled={busy || readOnly}
									onChange={(checked) =>
										updateDraft((previous) => ({
											...previous,
											allowTestingShowcases: checked,
										}))
									}
								/>
							</SettingRow>
						</section>
					</TabBar.Panel>
					<TabBar.Panel
						id="server-channels"
						aria-label="App channels"
						hidden={section !== "server-channels"}
						className="server-settings-fields"
					>
						<section
							className="server-setting-group"
							aria-labelledby="server-app-channels-heading"
						>
							<Text
								id="server-app-channels-heading"
								tag="h3"
								variant="heading-sm/semibold"
							>
								App channels
							</Text>
							<SettingRow
								label="Allow app channel creation"
								description="Let maintainers create channels for their bots in Manage Apps."
							>
								<Switch
									label="Allow app channel creation"
									checked={draft.allowAppChannelCreation}
									disabled={busy || readOnly}
									onChange={(checked) =>
										updateDraft((previous) => ({
											...previous,
											allowAppChannelCreation: checked,
											allowAppChannelCategories:
												checked &&
												previous.allowAppChannelCategories,
										}))
									}
								/>
							</SettingRow>
							<SettingRow
								label="Default category"
								description="Where new app channels go."
							>
								<Select<string>
									label="Default category"
									fullWidth
									disabled={busy || readOnly}
									value={draft.appChannelCategoryId ?? none}
									options={[
										{ value: none, label: "Not set" },
										...(
											editor.snapshot.categories ?? []
										).map((category) => ({
											value: category.id,
											label: category.name,
										})),
									]}
									onChange={(value) =>
										updateDraft((previous) => ({
											...previous,
											appChannelCategoryId:
												value === none ? null : value,
										}))
									}
								/>
							</SettingRow>
							<SettingRow
								label="Allow categories"
								description="Let maintainers create categories for app channels."
							>
								<Switch
									label="Allow categories"
									checked={draft.allowAppChannelCategories}
									disabled={
										busy ||
										readOnly ||
										!draft.allowAppChannelCreation
									}
									onChange={(checked) =>
										updateDraft((previous) => ({
											...previous,
											allowAppChannelCategories: checked,
										}))
									}
								/>
							</SettingRow>
							<SettingRow
								label="Category to keep last"
								description="Tracker places its custom categories after the default app category and keeps this category last."
							>
								<Select<string>
									label="Category to keep last"
									fullWidth
									disabled={busy || readOnly}
									value={
										draft.appChannelBeforeCategoryId ?? none
									}
									options={[
										{ value: none, label: "Not set" },
										...(
											editor.snapshot.categories ?? []
										).map((category) => ({
											value: category.id,
											label: category.name,
										})),
									]}
									onChange={(value) =>
										updateDraft((previous) => ({
											...previous,
											appChannelBeforeCategoryId:
												value === none ? null : value,
										}))
									}
								/>
							</SettingRow>
							<SettingRow
								label="Sync existing app channels"
								description="Link channels to registered bots by app ID. Permissions stay the same."
							>
								<Button
									text="Map / sync"
									variant="secondary"
									disabled={
										busy ||
										readOnly ||
										(sync?.guildId === guildId && sync.busy)
									}
									onClick={async () => {
										setSync({
											guildId,
											busy: true,
											message: "",
										});
										try {
											const { matched, unmatched } =
												await fetchActivityJson<{
													matched: number;
													unmatched: number;
												}>(
													endpoint +
														"/" +
														encodeURIComponent(
															guildId,
														) +
														"/app-channels/sync",
													{ method: "POST" },
												);
											setSync({
												guildId,
												busy: false,
												message: `${matched} matched · ${unmatched} unmatched`,
											});
										} catch (cause) {
											setSync({
												guildId,
												busy: false,
												message: describeActivityError(
													cause,
													"Could not sync app channels.",
												),
											});
										}
									}}
								/>
								{sync?.guildId === guildId && sync.message && (
									<Text
										variant="text-sm/normal"
										role="status"
									>
										{sync.message}
									</Text>
								)}
							</SettingRow>
						</section>
					</TabBar.Panel>
					{!readOnly && (
						<footer className="server-settings-footer">
							{dirty && (
								<Text
									variant="text-sm/normal"
									color="text-subtle"
									role="status"
								>
									Unsaved changes
								</Text>
							)}
							<Button
								text="Review changes"
								variant="primary"
								size="sm"
								disabled={!dirty || busy}
								onClick={() => {
									setSaveError("");
									setConfirm(true);
								}}
							/>
						</footer>
					)}
					<Modal
						open={confirm}
						onClose={() => setConfirm(false)}
						dismissable={!busy}
						size="sm"
					>
						<ModalHeader
							title="Save server settings?"
							subtitle={guild?.name}
						/>
						<ModalBody>
							<Text tag="p" variant="text-sm/normal">
								{testBotsEnabled
									? "Bot registration will be available to members with at least one configured Library Developer, Bot Developer, or User role."
									: "Bot registration will be unavailable to members of this server."}
							</Text>
							<Text tag="p" variant="text-sm/normal">
								{[
									draft.libraryDevelopersCanViewUnpublished
										? "Library Developers"
										: null,
									draft.botDevelopersCanViewUnpublished
										? "Bot Developers"
										: null,
								]
									.filter(Boolean)
									.join(" and ") || "No developer role"}
								{draft.libraryDevelopersCanViewUnpublished ||
								draft.botDevelopersCanViewUnpublished
									? " will be able to view unpublished trackers."
									: " will grant access to unpublished trackers."}
							</Text>
							{editor.snapshot.libraryRoleMappingsEnabled &&
								!draft.libraryRoleMappingsEnabled && (
									<Text tag="p" variant="text-sm/normal">
										Library role mappings will stop granting
										edit access. Saved mappings will be
										kept.
									</Text>
								)}
							{draft.startingPage !==
								draftOf(editor.snapshot).startingPage && (
								<Text tag="p" variant="text-sm/normal">
									New Activity launches in this server will
									open{" "}
									{
										startingPages.find(
											(page) =>
												page.value ===
												draft.startingPage,
										)?.label
									}
									, if available.
								</Text>
							)}
							{draft.hideTrackerTab !==
								draftOf(editor.snapshot).hideTrackerTab && (
								<Text tag="p" variant="text-sm/normal">
									{draft.hideTrackerTab
										? "Tracker will be hidden on new Activity launches."
										: "Tracker will be visible again on new Activity launches."}
								</Text>
							)}
							{draft.docsCollectionId !== draftOf(editor.snapshot).docsCollectionId && (
								<Text tag="p" variant="text-sm/normal">Docs source: {docsCollections?.find(({ id }) => id === draft.docsCollectionId)?.name ?? "Tracker Docs (default)"}</Text>
							)}
							{draft.hideDocsTab !==
								draftOf(editor.snapshot).hideDocsTab && (
								<Text tag="p" variant="text-sm/normal">
									{draft.hideDocsTab
										? "Docs and Diff will be unavailable when the Activity launches in this server."
										: "Members with Docs access can open Docs and Diff in this server again."}
								</Text>
							)}
							{draft.allowTestingShowcases !==
								editor.snapshot.allowTestingShowcases && (
								<Text tag="p" variant="text-sm/normal">
									{draft.allowTestingShowcases
										? "Members will be able to run private showcases for features in testing."
										: "Showcases for features in testing will be disabled in this server."}
								</Text>
							)}
							{saveError && (
								<Text
									tag="p"
									variant="text-sm/normal"
									color="text-feedback-critical"
									role="alert"
								>
									{saveError}
								</Text>
							)}
						</ModalBody>
						<ModalActionBar
							actions={[
								{
									text: "Cancel",
									variant: "secondary",
									disabled: busy,
									onClick: () => setConfirm(false),
								},
								{
									text: "Save settings",
									variant: "primary",
									loading: busy,
									onClick: () => void save(),
								},
							]}
						/>
					</Modal>
				</div>
			)}
		</section>
	);
}
