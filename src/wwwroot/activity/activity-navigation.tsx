import { Combobox, TabBar } from "@discord/mana";
import { ActionTooltipButton } from "../action-tooltip-button";
import { AppBrandingIcon, RefreshIcon } from "../icons";
import type { TrackerListItem } from "../tracker/model";
import type { TrackerLoader } from "./request-types";
import type { ViewerIdentity } from "./session";
import type { TestBotSelfServiceSnapshot } from "./test-bot-self-service";
import { ActivityInbox } from "./activity-inbox";
import { ViewerAvatar } from "./viewer-avatar";

export function ActivityNavigation({
	adminView, testBotView, canUseTestBots, canManageTrackers, selectActivityView, trackers, selectedId, loadingTrackers, selectTracker,
	inboxOpen, setInboxOpen, localPendingPreview, pendingWorkByFeature, refreshing, loadTrackers, viewer, showError, botSnapshot, staffPending, onOpenStaffRequests,
}: {
	adminView: boolean;
	testBotView: boolean;
	canUseTestBots: boolean;
	canManageTrackers: boolean;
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
	botSnapshot: TestBotSelfServiceSnapshot | null;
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
			<div className="navigation-primary" data-tracker-view={!adminView && !testBotView}>
				<header className="sidebar-header">
					<AppBrandingIcon className="small" />
					{(canManageTrackers || canUseTestBots) && (
						<TabBar
							type="top-pill"
							selectedItem={adminView ? "admin" : testBotView ? "test-bots" : "trackers"}
							onItemSelect={selectActivityView}
							aria-label="Activity view"
							className="activity-view-tabs"
						>
							<TabBar.Item id="trackers">Trackers</TabBar.Item>
							{canUseTestBots && <TabBar.Item id="test-bots">Test Bots</TabBar.Item>}
							{canManageTrackers && <TabBar.Item id="admin">Admin</TabBar.Item>}
						</TabBar>
					)}
				</header>
				{!adminView && !testBotView && (
					<div className="topbar-tracker-controls">
						<Combobox options={trackerOptions} value={selectedId ?? ""}
							placeholder={loadingTrackers ? "Loading trackers…" : "Select a tracker"}
							aria-label="Search and select a tracker" className="topbar-tracker-select"
							disabled={!trackers.length} onChange={(value: string) => void selectTracker(value)} />
						<ActionTooltipButton aria-label="Refresh tracker list" tooltip="Refresh tracker list"
							size="md" icon={RefreshIcon} variant="secondary" loading={refreshing}
							onClick={() => void loadTrackers(true, undefined, false)} />
					</div>
				)}
				<div className="sidebar-tools">
					<ActivityInbox open={inboxOpen} onOpenChange={setInboxOpen} trackers={trackers} pendingWork={pendingWorkByFeature}
						localPreview={localPendingPreview} viewerId={viewer?.id} botSnapshot={botSnapshot} staffPending={staffPending}
						onOpenTestBots={() => selectActivityView("test-bots")} onOpenStaffRequests={onOpenStaffRequests}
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
