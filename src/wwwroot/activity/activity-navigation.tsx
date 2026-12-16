import {
	AppsIcon,
	BookIcon,
	ClipboardListIcon,
	Combobox,
	FileIcon,
	TabBar,
	Tooltip,
	type IconComponent,
} from "@discord/mana";
import { AppBrandingIcon, StaffBadgeIcon } from "../icons";
import type { TrackerListItem } from "../tracker/model";
import type { ViewerIdentity } from "./session";
import type { TestingSelfServiceSnapshot } from "./testing-self-service";
import { ActivityInbox } from "./activity-inbox";
import { ViewerAvatar } from "./viewer-avatar";
import type { DocsPreviewView } from "./docs-preview";

function ActivityViewTab({
	id,
	label,
	icon: Icon,
	iconOnly = false,
	button = false,
}: {
	id: string;
	label: string;
	icon: IconComponent;
	iconOnly?: boolean;
	button?: boolean;
}) {
	const tab = (
		<TabBar.Item
			id={id}
			aria-label={label}
			className={
				iconOnly
					? "activity-view-tab activity-view-icon"
					: "activity-view-tab"
			}
			role={button ? "button" : "tab"}
		>
			<Icon size={20} />
			{!iconOnly && <span className="mana-text-md-medium">{label}</span>}
		</TabBar.Item>
	);
	return iconOnly ? (
		<Tooltip asContainer ariaHidden text={label} position="bottom">
			{tab}
		</Tooltip>
	) : (
		tab
	);
}

export function ActivityNavigation({
	trackerView,
	librariesView,
	canViewTracker,
	adminView,
	testingView,
	docsView,
	canPreviewDocs,
	canUseTesting,
	canViewAdmin,
	selectActivityView,
	trackers,
	selectedId,
	loadingTrackers,
	selectTracker,
	inboxOpen,
	setInboxOpen,
	localPendingPreview,
	pendingWorkByFeature,
	viewer,
	showError,
	botSnapshot,
	onReadUpdates,
	staffPending,
	onOpenStaffRequests,
}: {
	trackerView: boolean;
	librariesView: boolean;
	canViewTracker: boolean;
	adminView: boolean;
	testingView: boolean;
	docsView: DocsPreviewView | null;
	canPreviewDocs: boolean;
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
	viewer?: ViewerIdentity;
	botSnapshot: TestingSelfServiceSnapshot | null;
	onReadUpdates: (ids: string[]) => Promise<void>;
	staffPending: number;
	onOpenStaffRequests: () => void;
	showError: (cause: unknown, title?: string) => void;
}) {
	const showTrackerPicker = canViewTracker && (trackerView || !!docsView);
	const trackerOptions = trackers.map((tracker) => ({
		value: tracker.id,
		label: tracker.isActive ? tracker.name : `${tracker.name} (Disabled)`,
	}));
	return (
		<aside
			className="sidebar sticky-navigation"
			aria-label="Activity navigation"
		>
			<div
				className="navigation-primary"
				data-tracker-view={showTrackerPicker}
			>
				<header className="sidebar-header">
					<AppBrandingIcon className="small" />
					{(canViewTracker || canPreviewDocs) && (
						<TabBar
							type="top-pill"
							selectedItem={
								docsView ? "docs" : trackerView ? "trackers" : librariesView ? "libraries" : null
							}
							onItemSelect={selectActivityView}
							aria-label="Activity view"
							className="activity-view-tabs"
						>
							{canViewTracker && (
								<ActivityViewTab
									id="trackers"
									label="Tracker"
									icon={ClipboardListIcon}
								/>
							)}
							{viewer && canViewTracker && (
								<ActivityViewTab id="libraries" label="Libraries" icon={BookIcon} />
							)}
							{canPreviewDocs && (
								<ActivityViewTab
									id="docs"
									label="Docs"
									icon={FileIcon}
								/>
							)}
						</TabBar>
					)}
				</header>
				{showTrackerPicker && (
					<div
						className="topbar-tracker-controls"
						onKeyDownCapture={(event) => {
							const input = event.target;
							if (
								input instanceof HTMLInputElement &&
								input.type === "text" &&
								(event.ctrlKey || event.metaKey) &&
								!event.altKey &&
								!event.shiftKey &&
								!event.nativeEvent.isComposing &&
								event.key.toLowerCase() === "a"
							) {
								event.preventDefault();
								event.stopPropagation();
								input.select();
							}
						}}

					>
						<Combobox
							options={trackerOptions}
							value={selectedId ?? ""}
							placeholder={
								loadingTrackers
									? "Loading trackers…"
									: "Select a tracker"
							}
							aria-label="Search and select a tracker"
							className="topbar-tracker-select"
							disabled={!trackers.length}
							onChange={(value) => {
								if (typeof value === "string")
									void selectTracker(value);
							}}
						/>
					</div>
				)}
				<div className="sidebar-tools">
					{(canUseTesting || canViewAdmin) && (
						<TabBar
							type="top-pill"
							selectedItem={
								adminView
									? "admin"
									: testingView
										? "test-bots"
										: null
							}
							onItemSelect={selectActivityView}
							aria-label="Management view"
							className="activity-view-tabs activity-management-tabs"
						>
							{canUseTesting && (
								<ActivityViewTab
									id="test-bots"
									label="Manage Apps"
									icon={AppsIcon}
								/>
							)}
							{canViewAdmin && (
								<ActivityViewTab
									id="admin"
									label="Admin"
									icon={StaffBadgeIcon}
								/>
							)}
						</TabBar>
					)}
					{viewer && (
						<ActivityInbox
							open={inboxOpen}
							onOpenChange={setInboxOpen}
							trackers={canViewTracker ? trackers : []}
							pendingWork={pendingWorkByFeature}
							localPreview={localPendingPreview}
							viewerId={viewer?.id}
							botSnapshot={botSnapshot}
							onReadUpdates={onReadUpdates}
							onReadError={showError}
							staffPending={staffPending}
							onOpenTesting={() => selectActivityView("test-bots")}
							onOpenStaffRequests={onOpenStaffRequests}
							onOpenTracker={(id) => {
								selectActivityView("trackers");
								void selectTracker(id);
							}}
						/>
					)}
					{viewer && (
						<ViewerAvatar viewer={viewer} onError={showError} />
					)}
				</div>
			</div>
		</aside>
	);
}
