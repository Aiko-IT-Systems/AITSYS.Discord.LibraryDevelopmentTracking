import { ActivityPageHeading } from "../activity/activity-heading";
import { useEffect, useState, type ReactNode } from "react";
import { TabBar, Text } from "@discord/mana";
import { TestBotRequestQueue } from "../activity/testing-self-service";
import type {
	ActivityJsonFetcher,
	TrackerLoader,
} from "../activity/request-types";
import { GitHubSyncPanel } from "./github-sync";
import { LibraryManagementPanel } from "./library-management";
import { ServerSettingsPanel } from "./server-settings";
import { AdminAppChannels } from "./app-channels";
import { SystemHealthPanel } from "./system-health";
import { TestBotRegistryPanel } from "./test-bots/registry-panel";
import { DocsBundlesPanel } from "./docs-bundles";
import { DocsCollectionsPanel } from "./docs-collections";
import { TrackerAdminPanel } from "./tracker-admin-panel";
import type { FeatureAdminController } from "./use-feature-admin";

function AdminDocsPanel({
	active,
	bundles,
	collections,
}: {
	active: boolean;
	bundles?: (active: boolean) => ReactNode;
	collections?: (active: boolean) => ReactNode;
}) {
	const [selected, setSelected] = useState(collections ? "admin-docs-collections" : "admin-docs-bundles");
	const [visited, setVisited] = useState(() => new Set([selected]));
	const sections = [
		...(collections ? [{ id: "admin-docs-collections", label: "Collections", content: collections }] : []),
		...(bundles ? [{ id: "admin-docs-bundles", label: "Bundles", content: bundles }] : []),
	];
	const current = sections.find(({ id }) => id === selected) ?? sections[0];
	if (!current) return null;
	if (sections.length === 1) return current.content(active);

	return (
		<>
			<TabBar
				type="top-pill"
				selectedItem={current.id}
				onItemSelect={(id) => {
					if (typeof id !== "string" || !sections.some((section) => section.id === id))
						return;
					setSelected(id);
					setVisited((previous) =>
						previous.has(id) ? previous : new Set([...previous, id]),
					);
				}}
				aria-label="Docs administration"
				className="admin-section-tabs"
			>
				{sections.map(({ id, label }) => (
					<TabBar.Item key={id} id={id}>{label}</TabBar.Item>
				))}
			</TabBar>
			{sections.map(({ id, label, content }) => (
				<TabBar.Panel key={id} id={id} aria-label={label} hidden={current.id !== id} className="admin-section-panel">
					{visited.has(id) || current.id === id ? content(active && current.id === id) : null}
				</TabBar.Panel>
			))}
		</>
	);
}

export function AdminWorkspace({
	readOnly,
	initialGuildId,
	showDocsBundles,
	showDocsCollections,
	onServerSettingsSaved,
	featureAdmin,
	fetchActivityJson,
	showError,
	clearError,
	loadTrackers,
	openRequestsVersion,
	onRequestsChanged,
}: {
	readOnly: boolean;
	initialGuildId?: string | null;
	showDocsBundles: boolean;
	showDocsCollections: boolean;
	onServerSettingsSaved: () => void;
	featureAdmin: FeatureAdminController;
	fetchActivityJson: ActivityJsonFetcher;
	showError: (cause: unknown, title?: string) => void;
	clearError: () => void;
	loadTrackers: TrackerLoader;
	openRequestsVersion: number;
	onRequestsChanged: () => void;
}) {
	const [selected, setSelected] = useState("admin-trackers");
	const [visited, setVisited] = useState(() => new Set(["admin-trackers"]));
	const [registryTarget, setRegistryTarget] = useState<{
		guildId: string;
		botId: string;
		visit: number;
	} | null>(null);
	const openRegistryBot = (guildId: string, botId: string) => {
		setRegistryTarget((previous) => ({
			guildId,
			botId,
			visit: (previous?.visit ?? 0) + 1,
		}));
		setSelected("admin-bots");
		setVisited((previous) =>
			previous.has("admin-bots")
				? previous
				: new Set([...previous, "admin-bots"]),
		);
	};
	useEffect(() => {
		if (!openRequestsVersion) return;
		setSelected("admin-bots");
		setVisited((previous) =>
			previous.has("admin-bots")
				? previous
				: new Set([...previous, "admin-bots"]),
		);
	}, [openRequestsVersion]);
	const sections = [
		{
			id: "admin-trackers",
			label: "Trackers",
			content: (
				<TrackerAdminPanel
					readOnly={readOnly}
					controller={featureAdmin}
				/>
			),
		},
		{
			id: "admin-libraries",
			label: "Libraries",
			content: (
				<LibraryManagementPanel
					readOnly={readOnly}
					load={(search, active) =>
						fetchActivityJson(
							"/api/v1/admin/libraries?" +
								new URLSearchParams({
									search,
									active: String(active),
								}),
						)
					}
					loadUsage={(id) =>
						fetchActivityJson(
							`/api/v1/admin/libraries/${encodeURIComponent(id)}/usage`,
						)
					}
					createLibrary={(request) =>
						fetchActivityJson("/api/v1/admin/libraries", {
							method: "POST",
							headers: { "Content-Type": "application/json" },
							body: JSON.stringify(request),
						})
					}
					editLibrary={(id, request) =>
						fetchActivityJson(
							`/api/v1/admin/libraries/${encodeURIComponent(id)}`,
							{
								method: "PUT",
								headers: { "Content-Type": "application/json" },
								body: JSON.stringify(request),
							},
						)
					}
					changeLibrary={(id, action, request) =>
						fetchActivityJson(
							`/api/v1/admin/libraries/${encodeURIComponent(id)}${action === "delete" ? "" : "/" + action}`,
							{
								method: action === "delete" ? "DELETE" : "POST",
								headers: { "Content-Type": "application/json" },
								body: JSON.stringify(request),
							},
						)
					}
					onError={showError}
					onSuccess={(message) => {
						clearError();
						featureAdmin.setAdminStatus(message);
						void loadTrackers(true);
					}}
				/>
			),
		},
		{
			id: "admin-bots",
			label: "Bots",
			content: (
				<>
					<TestBotRequestQueue
						readOnly={readOnly}
						active={selected === "admin-bots"}
						onReviewed={onRequestsChanged}
						fetchActivityJson={fetchActivityJson}
						onError={showError}
					/>
					<TestBotRegistryPanel
						key={registryTarget?.visit ?? 0}
						readOnly={readOnly}
						initialGuildId={registryTarget?.guildId ?? initialGuildId}
						initialBotId={registryTarget?.botId}
						fetchActivityJson={fetchActivityJson}
						onError={showError}
						onSuccess={(message) => {
							clearError();
							featureAdmin.setAdminStatus(message);
						}}
					/>
				</>
			),
		},
		{
			id: "admin-app-channels",
			label: "App Channels",
			content: (
				<AdminAppChannels
					onOpenRegistryBot={openRegistryBot}
					readOnly={readOnly}
					initialGuildId={initialGuildId}
					fetchActivityJson={fetchActivityJson}
					onError={showError}
					onSuccess={(message) => {
						clearError();
						featureAdmin.setAdminStatus(message);
					}}
				/>
			),
		},
		...(showDocsCollections || showDocsBundles
			? [{
				id: "admin-docs",
				label: "Docs",
				content: (
					<AdminDocsPanel
						active={selected === "admin-docs"}
						collections={showDocsCollections ? (active) => (
							<DocsCollectionsPanel active={active} readOnly={readOnly} fetchActivityJson={fetchActivityJson} />
						) : undefined}
						bundles={showDocsBundles ? (active) => (
							<DocsBundlesPanel
								readOnly={readOnly}
								active={active}
								trackers={featureAdmin.featureVisibility}
								fetchActivityJson={fetchActivityJson}
								canAssign={!featureAdmin.featureEditId && !featureAdmin.featureEditIsNew}
								onError={showError}
								onSuccess={(message) => {
									clearError();
									featureAdmin.setAdminStatus(message);
								}}
								onAssign={featureAdmin.assignGremlinCommit}
							/>
						) : undefined}
					/>
				),
			}]
			: []),
		{
			id: "admin-servers",
			label: "Servers",
			content: (
				<ServerSettingsPanel
					readOnly={readOnly}
					initialGuildId={initialGuildId}
					showDocsCollections={showDocsCollections}
					fetchActivityJson={fetchActivityJson}
					onSaved={() => {
						onServerSettingsSaved();
						clearError();
						featureAdmin.setAdminStatus("Server settings saved.");
					}}
				/>
			),
		},
		{
			id: "admin-system",
			label: "System",
			content: (
				<>
					<SystemHealthPanel
						load={() =>
							fetchActivityJson("/api/v1/admin/system/health")
						}
						onError={showError}
					/>
					<GitHubSyncPanel
						load={(search) =>
							fetchActivityJson(
								"/api/v1/admin/system/github-sync?" +
									new URLSearchParams({ search }),
							)
						}
						onError={showError}
					/>
				</>
			),
		},
	];
	const current = sections.some(({ id }) => id === selected) ? selected : "admin-trackers";
	return (
		<TabBar.Panel id="admin" aria-label="Administration">
			<section
				className="activity-page"
				aria-labelledby="admin-page-heading"
			>
				<ActivityPageHeading
					id="admin-page-heading"
					title="Administration"
					description={
						readOnly
							? "Read-only access"
							: "Manage settings and access."
					}
				/>
				<div className="admin-section-surface">
					<TabBar
						type="top-pill"
						selectedItem={current}
						onItemSelect={(id) => {
							if (
								typeof id !== "string" ||
								!sections.some((section) => section.id === id)
							)
								return;
							setSelected(id);
							setVisited((previous) =>
								previous.has(id)
									? previous
									: new Set([...previous, id]),
							);
						}}
						aria-label="Administration sections"
						className="admin-section-tabs"
					>
						{sections.map(({ id, label }) => (
							<TabBar.Item key={id} id={id}>
								{label}
							</TabBar.Item>
						))}
					</TabBar>
					<div className="admin-sections">
						{sections.map(({ id, label, content }) => (
							<TabBar.Panel
								key={id}
								id={id}
								aria-label={label}
								hidden={current !== id}
								className="admin-section-panel"
							>
								{visited.has(id) ? content : null}
							</TabBar.Panel>
						))}
					</div>
				</div>
			</section>
		</TabBar.Panel>
	);
}
