import { Combobox, TabBar, RefreshIcon } from "@discord/mana";
import { ActionTooltipButton } from "../action-tooltip-button";
import { AppBrandingIcon } from "../icons";
import type { TrackerListItem } from "../tracker/model";
import type { TrackerLoader } from "./request-types";
import type { ViewerIdentity } from "./session";
import type { TestingSelfServiceSnapshot } from "./testing-self-service";
import { ActivityInbox } from "./activity-inbox";
import { ViewerAvatar } from "./viewer-avatar";

export function ActivityNavigation({
	adminView, testingView, canUseTesting, canViewAdmin, selectActivityView, trackers, selectedId, loadingTrackers, selectTracker,
	inboxOpen, setInboxOpen, localPendingPreview, pendingWorkByFeature, refreshing, loadTrackers, viewer, showError, botSnapshot, staffPending, onOpenStaffRequests,
}: {
	adminView: boolean;
	testingView: boolean;
	canUseTesting: boolean;
	canViewAdmin: boolean;
	selectActivityView: (view: string | number) => void;
	trackers: TrackerListItem[];
	selectedId: string | null;
	loadingTrackers: boolean;
	selectTracker: (id: string) => Promise<unknown>;
	inboxOpen: boolean;
	setInboxOpen: (open: boolean) => void;
	localPendingPreview: boolean;
	pendingWorkByFeature: Record<string, string[]>;
	refreshing: boolean;
	loadTrackers: TrackerLoader;
	viewer?: ViewerIdentity;
	botSnapshot: TestingSelfServiceSnapshot | null;
	staffPending: number;
	onOpenStaffRequests: () => void;
	showError: (cause: unknown, title?: string) => void;
}) {
	const trackerOptions = trackers.map((tracker) => ({
		value: tracker.id,
		label: tracker.isActive ? tracker.name : `${tracker.name} (Disabled)`,
	}));
	return (
		<aside
			className="sidebar sticky-navigation"
			aria-label="Activity navigation"
		>
			<div className="navigation-primary" data-tracker-view={!adminView && !testingView}>
				<header className="sidebar-header">
					<AppBrandingIcon className="small" />
					{(canViewAdmin || canUseTesting) && (
						<TabBar
							type="top-pill"
							selectedItem={adminView ? "admin" : testingView ? "test-bots" : "trackers"}
							onItemSelect={selectActivityView}
							aria-label="Activity view"
							className="activity-view-tabs"
						>
							<TabBar.Item id="trackers">Trackers</TabBar.Item>
							{canUseTesting && <TabBar.Item id="test-bots">Testing</TabBar.Item>}
							{canViewAdmin && <TabBar.Item id="admin">Admin</TabBar.Item>}
						</TabBar>
					)}
				</header>
				{!adminView && !testingView && (
					<div className="topbar-tracker-controls">
						<Combobox options={trackerOptions} value={selectedId ?? ""}
							placeholder={loadingTrackers ? "Loading trackers…" : "Select a tracker"}
							aria-label="Search and select a tracker" className="topbar-tracker-select"
							disabled={!trackers.length} onChange={(value) => { if (typeof value === "string") void selectTracker(value); }} />
						<ActionTooltipButton aria-label="Refresh tracker list" tooltip="Refresh tracker list"
							size="md" icon={RefreshIcon} variant="secondary" loading={refreshing}
							onClick={() => void loadTrackers(true, undefined, false)} />
					</div>
				)}
				<div className="sidebar-tools">
					<ActivityInbox open={inboxOpen} onOpenChange={setInboxOpen} trackers={trackers} pendingWork={pendingWorkByFeature}
						localPreview={localPendingPreview} viewerId={viewer?.id} botSnapshot={botSnapshot} staffPending={staffPending}
						onOpenTesting={() => selectActivityView("test-bots")} onOpenStaffRequests={onOpenStaffRequests}
						onOpenTracker={(id) => {
							selectActivityView("trackers");
							void selectTracker(id);
						}} />
					{viewer && (
						<ViewerAvatar
							viewer={viewer}
							onError={showError}
						/>
					)}
				</div>
			</div>
		</aside>
	);
}
