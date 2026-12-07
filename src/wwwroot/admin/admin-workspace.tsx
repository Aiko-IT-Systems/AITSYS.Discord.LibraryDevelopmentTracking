import { useEffect, useState } from "react";
import { Heading, TabBar, Text } from "@discord/mana";
import { TestBotRequestQueue } from "../activity/testing-self-service";
import type { ActivityJsonFetcher, TrackerLoader } from "../activity/request-types";
import { GitHubSyncPanel } from "./github-sync";
import { LibraryManagementPanel } from "./library-management";
import { ServerSettingsPanel } from "./server-settings";
import { AdminAppChannels } from "./app-channels";
import { SystemHealthPanel } from "./system-health";
import { TestBotRegistryPanel } from "./test-bots/registry-panel";
import { TrackerAdminPanel } from "./tracker-admin-panel";
import type { FeatureAdminController } from "./use-feature-admin";

export function AdminWorkspace({ readOnly, featureAdmin, fetchActivityJson, showError, clearError, loadTrackers, openRequestsVersion, onRequestsChanged }: {
	readOnly: boolean;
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
	useEffect(() => {
		if (!openRequestsVersion) return;
		setSelected("admin-bots");
		setVisited((previous) => previous.has("admin-bots") ? previous : new Set([...previous, "admin-bots"]));
	}, [openRequestsVersion]);
	const sections = [
		{ id: "admin-trackers", label: "Trackers", content: <TrackerAdminPanel readOnly={readOnly} controller={featureAdmin} /> },
		{ id: "admin-libraries", label: "Libraries", content:
				<LibraryManagementPanel readOnly={readOnly}
					load={(search, active) => fetchActivityJson("/api/v1/admin/libraries?" + new URLSearchParams({ search, active: String(active) }))}
					loadUsage={(id) => fetchActivityJson(`/api/v1/admin/libraries/${encodeURIComponent(id)}/usage`)}
					createLibrary={(request) => fetchActivityJson("/api/v1/admin/libraries", {
						method: "POST",
						headers: { "Content-Type": "application/json" },
						body: JSON.stringify(request),
					})}
					editLibrary={(id, request) => fetchActivityJson(`/api/v1/admin/libraries/${encodeURIComponent(id)}`, {
						method: "PUT",
						headers: { "Content-Type": "application/json" },
						body: JSON.stringify(request),
					})}
					changeLibrary={(id, action, request) => fetchActivityJson(
						`/api/v1/admin/libraries/${encodeURIComponent(id)}${action === "delete" ? "" : "/" + action}`,
						{
							method: action === "delete" ? "DELETE" : "POST",
							headers: { "Content-Type": "application/json" },
							body: JSON.stringify(request),
						},
					)}
					onError={showError}
					onSuccess={(message) => {
						clearError();
						featureAdmin.setAdminStatus(message);
						void loadTrackers(true);
					}}
				/>
		},
		{ id: "admin-bots", label: "Bots", content: <>
				<TestBotRequestQueue readOnly={readOnly} active={selected === "admin-bots"} onReviewed={onRequestsChanged} fetchActivityJson={fetchActivityJson} onError={showError} />
				<TestBotRegistryPanel readOnly={readOnly}
					fetchActivityJson={fetchActivityJson}
					onError={showError}
					onSuccess={(message) => {
						clearError();
						featureAdmin.setAdminStatus(message);
					}}
				/>
		</> },
		{ id: "admin-app-channels", label: "App Channels", content: <AdminAppChannels readOnly={readOnly} fetchActivityJson={fetchActivityJson}
			onError={showError} onSuccess={(message) => { clearError(); featureAdmin.setAdminStatus(message); }} /> },
		{ id: "admin-servers", label: "Servers", content: <ServerSettingsPanel readOnly={readOnly} fetchActivityJson={fetchActivityJson} onSaved={() => {
			clearError();
			featureAdmin.setAdminStatus("Server settings saved.");
		}} /> },
		{ id: "admin-system", label: "System", content: <>
				<SystemHealthPanel
					load={() => fetchActivityJson("/api/v1/admin/system/health")}
					onError={showError}
				/>
				<GitHubSyncPanel
					load={(search) => fetchActivityJson("/api/v1/admin/system/github-sync?" + new URLSearchParams({ search }))}
					onError={showError}
				/>
		</> },
	];
	return (
		<TabBar.Panel id="admin" aria-label="Administration">
			<section className="admin-page" aria-labelledby="admin-page-heading">
				<header className="admin-page-header">
					<Heading level={1} id="admin-page-heading">Administration</Heading>
					<Text variant="text-md/normal" color="text-subtle" tag="p">{readOnly ? "Read-only access" : "Manage settings and access"}</Text>
				</header>
				<div className="admin-section-surface">
					<TabBar type="top-pill" selectedItem={selected} onItemSelect={(id) => {
						if (typeof id !== "string" || !sections.some((section) => section.id === id)) return;
						setSelected(id);
						setVisited((previous) => previous.has(id) ? previous : new Set([...previous, id]));
					}} aria-label="Administration sections" className="admin-section-tabs">
						{sections.map(({ id, label }) => <TabBar.Item key={id} id={id}>{label}</TabBar.Item>)}
					</TabBar>
					<div className="admin-sections">
						{sections.map(({ id, label, content }) => (
							<TabBar.Panel key={id} id={id} aria-label={label} hidden={selected !== id} className="admin-section-panel">
								{visited.has(id) ? content : null}
							</TabBar.Panel>
						))}
					</div>
				</div>
			</section>
		</TabBar.Panel>
	);
}
