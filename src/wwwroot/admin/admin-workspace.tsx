import { TabBar } from "@discord/mana";
import { TestBotRequestQueue } from "../activity/test-bot-self-service";
import type { ActivityJsonFetcher, TrackerLoader } from "../activity/request-types";
import { GitHubSyncPanel } from "./github-sync";
import { LibraryManagementPanel } from "./library-management";
import { SystemHealthPanel } from "./system-health";
import { TestBotRegistryPanel } from "./test-bots/registry-panel";
import { TrackerAdminPanel } from "./tracker-admin-panel";
import type { FeatureAdminController } from "./use-feature-admin";

export function AdminWorkspace({ featureAdmin, fetchActivityJson, showError, clearError, loadTrackers }: {
	featureAdmin: FeatureAdminController;
	fetchActivityJson: ActivityJsonFetcher;
	showError: (cause: unknown, title?: string) => void;
	clearError: () => void;
	loadTrackers: TrackerLoader;
}) {
	return (
		<TabBar.Panel id="admin" aria-label="Administration">
			<TrackerAdminPanel controller={featureAdmin}>
				<SystemHealthPanel
					load={() => fetchActivityJson("/api/admin/tracker/system-health")}
					onError={showError}
				/>
				<GitHubSyncPanel
					load={(search) => fetchActivityJson("/api/admin/tracker/github-sync?" + new URLSearchParams({ search }))}
					onError={showError}
				/>
				<LibraryManagementPanel
					load={(search, active) => fetchActivityJson("/api/admin/tracker/libraries?" + new URLSearchParams({ search, active: String(active) }))}
					loadUsage={(id) => fetchActivityJson(`/api/admin/tracker/libraries/${encodeURIComponent(id)}/usage`)}
					createLibrary={(request) => fetchActivityJson("/api/admin/tracker/libraries", {
						method: "POST",
						headers: { "Content-Type": "application/json" },
						body: JSON.stringify(request),
					})}
					editLibrary={(id, request) => fetchActivityJson(`/api/admin/tracker/libraries/${encodeURIComponent(id)}`, {
						method: "PUT",
						headers: { "Content-Type": "application/json" },
						body: JSON.stringify(request),
					})}
					changeLibrary={(id, action, request) => fetchActivityJson(
						`/api/admin/tracker/libraries/${encodeURIComponent(id)}${action === "delete" ? "" : "/" + action}`,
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
				<TestBotRequestQueue fetchActivityJson={fetchActivityJson} onError={showError} />
				<TestBotRegistryPanel
					fetchActivityJson={fetchActivityJson}
					onError={showError}
					onSuccess={(message) => {
						clearError();
						featureAdmin.setAdminStatus(message);
					}}
				/>
			</TrackerAdminPanel>
		</TabBar.Panel>
	);
}
