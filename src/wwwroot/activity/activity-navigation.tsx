import { Combobox, Menu, MenuGroup, MenuItem, NumberBadge, TabBar } from "@discord/mana";
import { ActionTooltipButton } from "../action-tooltip-button";
import { AppBrandingIcon, InboxIcon, RefreshIcon } from "../icons";
import type { TrackerListItem } from "../tracker/model";
import type { TrackerLoader } from "./request-types";
import type { ViewerIdentity } from "./session";
import { ViewerAvatar } from "./viewer-avatar";

export function ActivityNavigation({
	adminView, testBotView, canUseTestBots, canManageTrackers, selectActivityView, trackers, selectedId, loadingTrackers, selectTracker,
	inboxOpen, setInboxOpen, localPendingPreview, pendingWorkByFeature, refreshing, loadTrackers, viewer, showError,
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
	showError: (cause: unknown, title?: string) => void;
}) {
	const getPendingLibraries = (trackerId: string) =>
		pendingWorkByFeature[trackerId] ?? [];
	const trackerOptions = trackers.map((tracker) => ({
		value: tracker.id,
		label: tracker.isActive ? tracker.name : `${tracker.name} (Disabled)`,
	}));
	const pendingInboxItems = trackers
		.map((tracker) => ({
			tracker: tracker,
			libraries: getPendingLibraries(tracker.id),
		}))
		.filter((item) => item.tracker.isActive && item.libraries.length > 0);
	const pendingInboxCount = pendingInboxItems.length;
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
						onChange={(value: string) => {
							void selectTracker(value);
						}}
					/>
				)}
				<div className="sidebar-tools">
					{!adminView && !testBotView && (
						<>
							<div className="inbox-action">
								<Menu
									trigger={
										<ActionTooltipButton
											aria-label={`Trackers with pending work: ${pendingInboxCount}`}
											tooltip="Pending library work"
											size="md"
											icon={InboxIcon}
											variant="secondary"
										/>
									}
									open={inboxOpen}
									onOpenChange={setInboxOpen}
									placement="bottom-end"
									aria-label="Pending library work by tracker"
								>
									<MenuGroup
										label={
											localPendingPreview
												? "Pending work · local preview"
												: "Pending work"
										}
									>
										{pendingInboxItems.length ? (
											pendingInboxItems.map(
												({
													tracker: tracker,
													libraries,
												}) => (
													<MenuItem
														key={tracker.id}
														label={tracker.name}
														subtext={libraries.join(
															", ",
														)}
														trailing={
															libraries.length
														}
														onAction={() =>
															void selectTracker(
																tracker.id,
															)
														}
													/>
												),
											)
										) : (
											<MenuItem
												label="No pending library work."
												disabled
											/>
										)}
									</MenuGroup>
								</Menu>
								{pendingInboxCount > 0 && (
									<span
										className="inbox-count-badge"
										aria-hidden="true"
									>
										<NumberBadge
											count={pendingInboxCount}
											color="var(--badge-notification-background)"
										/>
									</span>
								)}
							</div>
							<ActionTooltipButton
								aria-label="Refresh tracker list"
								tooltip="Refresh tracker list"
								size="md"
								icon={RefreshIcon}
								variant="secondary"
								loading={refreshing}
								onClick={() =>
									void loadTrackers(
										true,
										undefined,
										false,
									)
								}
							/>
						</>
					)}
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
