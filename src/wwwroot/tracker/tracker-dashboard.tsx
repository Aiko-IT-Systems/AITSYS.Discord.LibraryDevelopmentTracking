import {
	BookIcon,
	ButtonGroup,
	Card,
	Chip,
	Heading,
	TabBar,
	Text,
	AnnouncementsLockIcon,
	ArrowAngleRightUpIcon,
	ChevronSmallDownIcon,
	GlobeEarthIcon,
	GroupPlusIcon,
	LockIcon,
} from "@discord/mana";
import type { RefObject } from "react";
import type { Chart } from "chart.js";
import {
	ActivityPageHeading,
	ActivitySectionHeading,
} from "../activity/activity-heading";
import { gremlinCommitSha } from "./gremlin-commit";
import { ActionTooltipButton } from "../action-tooltip-button";
import {
	openActivityLink,
	openActivityMediaViewer,
	openTrackedMediaInViewer,
} from "../activity/discord-actions";
import type { ViewerIdentity } from "../activity/session";
import type { PresenceEditor } from "./edit-presence";
import { GitHubIcon, LalaCatShrugIcon, LalaCatSmugIcon } from "../icons";
import { DashboardSkeleton } from "./dashboard-skeleton";
import { TrackerDescription } from "./tracker-description";
import { LibrariesTable } from "./libraries-table";
import type { Library, TrackerDetails } from "./model";
import { statuses, statusColors, StatusChart } from "./status-chart";
import type { LibraryEditorController } from "./use-library-editor";

export function TrackerDashboard({
	loadingDetails,
	hasTrackers,
	currentTracker,
	viewer,
	shareBusy,
	shareCurrentActivity,
	shareChartBusy,
	openShareChartDialog,
	languageChart,
	canEditLibrary,
	libraryEditor,
	demoEditors,
	openLibraryAudit,
	onOpenLibrary,
	showError,
	onOpenDocs,
}: {
	loadingDetails: boolean;
	hasTrackers: boolean;
	onOpenDocs?: () => void;
	currentTracker: TrackerDetails | null;
	viewer?: ViewerIdentity;
	shareBusy: boolean;
	shareCurrentActivity: () => Promise<void>;
	shareChartBusy: string | null;
	openShareChartDialog: (kind: "status" | "language") => void;
	languageChart: RefObject<Chart | null>;
	canEditLibrary: (library: Library) => boolean;
	libraryEditor: LibraryEditorController;
	demoEditors: Record<string, PresenceEditor>;
	openLibraryAudit: (library: Library) => Promise<void>;
	onOpenLibrary: (key: string) => void;
	showError: (cause: unknown, title?: string) => void;
}) {
	const readOnly = !viewer;
	const trackerDisabled = currentTracker?.isActive === false;
	const trackerReferences = currentTracker?.references ?? [];
	const gremlinDocumentationCommitUrl = trackerReferences.find(
		(reference) => reference.kind === "GremlinDocumentationCommit",
	)?.url;
	const documentationPullRequestUrl = trackerReferences.find(
		(reference) => reference.kind === "DocumentationPullRequest",
	)?.url;
	const announcementUrl = trackerReferences.find(
		(reference) => reference.kind === "Announcement",
	)?.url;
	const canViewDiscordAnnouncement =
		!!viewer &&
		["Admin", "Bot Developer", "Library Developer", "Employee"].includes(
			viewer.type,
		);
	const counts = new Map(
		(currentTracker?.statusCounts ?? []).map((item) => [
			item.name,
			item.count,
		]),
	);
	const total = (currentTracker?.statusCounts ?? []).reduce(
		(sum, item) => sum + item.count,
		0,
	);
	return (
		<TabBar.Panel
			id="trackers"
			aria-label="Tracker"
			className="tracker-page"
		>
			<ActivityPageHeading
				title="Tracker"
				description="Follow Discord features and see which libraries support them."
			/>
			{loadingDetails && <DashboardSkeleton />}
			{!currentTracker && !loadingDetails && (
				<section className="welcome-panel">
					<Heading level={2}>
						{hasTrackers
							? "Select a tracker"
							: "No trackers available"}
					</Heading>
					<Text variant="text-md/normal" color="text-subtle" tag="p">
						{hasTrackers
							? "Choose a tracker from the menu."
							: "No trackers have been added yet."}
					</Text>
				</section>
			)}
			{currentTracker && (
				<>
					<Card
						type="custom"
						padding={16}
						className="tracker-detail-card"
						style={{
							backgroundColor:
								"var(--background-base-lower, #2b2d31)",
							borderColor:
								"var(--border-subtle, rgba(255, 255, 255, .08))",
							borderRadius: 10,
						}}
					>
						<header className="page-header">
							<div className="page-title">
								<div className="sync-state">
									<i aria-hidden="true" />
									{currentTracker.lastEditedAt ? (
										<time
											dateTime={
												currentTracker.lastEditedAt
											}
										>
											Updated{" "}
											{new Intl.DateTimeFormat(
												undefined,
												{
													dateStyle: "medium",
													timeStyle: "short",
												},
											).format(
												new Date(
													currentTracker.lastEditedAt,
												),
											)}
										</time>
									) : (
										readOnly ? "Published feature" : "Loaded from database"
									)}
								</div>
								<Heading level={2}>
									{currentTracker.title}
								</Heading>
								{trackerDisabled && (
									<Chip text="Disabled" variant="grayDark" />
								)}
							</div>
							<div className="page-actions">
								<ButtonGroup size="md">
									<ActionTooltipButton
										aria-label="Open Gremlin documentation commit"
										tooltip="Open Gremlin documentation commit"
										variant="secondary"
										icon={
											!gremlinDocumentationCommitUrl
												? LalaCatShrugIcon
												: LalaCatSmugIcon
										}
										disabled={
											readOnly || !gremlinDocumentationCommitUrl
										}
										onClick={() =>
											gremlinDocumentationCommitUrl &&
											void openActivityLink(
												gremlinDocumentationCommitUrl,
											)
										}
									/>
									{onOpenDocs && (
										<ActionTooltipButton
											aria-label="Open Docs"
											tooltip="Open Docs"
											variant="secondary"
											icon={BookIcon}
											disabled={
												!gremlinCommitSha(
													gremlinDocumentationCommitUrl,
												)
											}
											onClick={onOpenDocs}
										/>
									)}
									<ActionTooltipButton
										aria-label="Open documentation pull request"
										tooltip="Open documentation pull request"
										variant="secondary"
										icon={GitHubIcon}
										disabled={readOnly || !documentationPullRequestUrl}
										onClick={() =>
											documentationPullRequestUrl &&
											void openActivityLink(
												documentationPullRequestUrl,
											)
										}
									/>
									<ActionTooltipButton
										aria-label="Open Discord announcement"
										tooltip="Open Discord announcement"
										variant="secondary"
										icon={AnnouncementsLockIcon}
										disabled={
											!canViewDiscordAnnouncement ||
											!announcementUrl
										}
										onClick={() =>
											announcementUrl &&
											void openActivityLink(
												announcementUrl,
											)
										}
									/>
									<ActionTooltipButton
										aria-label="Open public tracker page"
										tooltip="Open public tracker page"
										variant="secondary"
										icon={
											currentTracker.publicPageUrl
												? GlobeEarthIcon
												: LockIcon
										}
										disabled={!currentTracker.publicPageUrl}
										onClick={() =>
											currentTracker.publicPageUrl &&
											void openActivityLink(
												currentTracker.publicPageUrl,
											)
										}
									/>
									<ActionTooltipButton
										aria-label="Invite to Discord Activity"
										tooltip="Invite to Discord Activity"
										variant="secondary"
										icon={GroupPlusIcon}
										loading={shareBusy}
										disabled={
											readOnly || trackerDisabled ||
											!currentTracker.customId
										}
										onClick={() =>
											void shareCurrentActivity()
										}
									/>
								</ButtonGroup>
							</div>
						</header>
						<details
							key={currentTracker.key}
							className="tracker-media-details"
						>
							<summary className="tracker-media-summary">
								<span className="tracker-media-summary-copy">
									<Text variant="text-md/semibold" tag="span">
										{currentTracker.media.length > 0
											? "Description & attachments"
											: "Description"}
									</Text>
								</span>
								<ChevronSmallDownIcon
									className="tracker-media-chevron"
									size={20}
									aria-hidden="true"
								/>
							</summary>
							<TrackerDescription
								value={
									currentTracker.description ||
									"No description is available."
								}
								onLinkError={readOnly ? undefined : (error) =>
									showError(error, "Could not open link")
								}
							/>
							{currentTracker.media.length > 0 && (
								<section
									className="tracker-media-attachments"
									aria-label="Attachments"
								>
									<div className="tracker-media-summary-copy tracker-media-attachment-heading">
										<Text
											variant="text-md/semibold"
											tag="h2"
										>
											Attachments
										</Text>
										<Text
											variant="text-sm/normal"
											color="text-subtle"
											tag="span"
										>
											{currentTracker.media.length}{" "}
											{currentTracker.media.length === 1
												? "item"
												: "items"}
										</Text>
									</div>
									<div className="tracker-feature-media-groups">
										{currentTracker.media.some(
											(media) =>
												!media.contentType.startsWith(
													"video/",
												),
										) && (
											<section
												className="tracker-feature-media-group"
												aria-label="Images"
											>
												<Text
													variant="text-md/semibold"
													tag="h3"
												>
													Images
												</Text>
												<div className="tracker-feature-media">
													{currentTracker.media
														.filter(
															(media) =>
																!media.contentType.startsWith(
																	"video/",
																),
														)
														.map((media) => (
															<figure
																className="tracker-feature-media-item"
																key={media.id}
															>
																<button
																	className="tracker-feature-media-preview"
																	type="button"
																	aria-label={`View image: ${media.description}`}
																	title={
																		media.description
																	}
																	onClick={() => {
																		const item =
																			{
																				url: new URL(
																					media.url,
																					window
																						.location
																						.origin,
																				)
																					.href,
																				type: "image" as const,
																				alt: media.description,
																			};
																		void (
																			trackerDisabled
																				? openActivityMediaViewer(
																						[
																							item,
																						],
																						0,
																					)
																				: openTrackedMediaInViewer(
																						currentTracker.id,
																						media.id,
																						item,
																					)
																		).catch(
																			(
																				cause,
																			) =>
																				showError(
																					cause,
																					"Couldn't open media",
																				),
																		);
																	}}
																>
																	<img
																		src={
																			media.url
																		}
																		alt=""
																		loading="lazy"
																	/>
																</button>
																<figcaption>
																	<Text
																		variant="text-sm/normal"
																		color="text-subtle"
																	>
																		{
																			media.description
																		}
																	</Text>
																</figcaption>
															</figure>
														))}
												</div>
											</section>
										)}
										{currentTracker.media.some((media) =>
											media.contentType.startsWith(
												"video/",
											),
										) && (
											<section
												className="tracker-feature-media-group"
												aria-label="Videos"
											>
												<Text
													variant="text-md/semibold"
													tag="h3"
												>
													Videos
												</Text>
												<div className="tracker-feature-media-videos">
													{currentTracker.media
														.filter((media) =>
															media.contentType.startsWith(
																"video/",
															),
														)
														.map((media) => (
															<figure
																className="tracker-feature-media-video-item"
																key={media.id}
															>
																<video
																	className="tracker-feature-media-video"
																	src={
																		media.url
																	}
																	controls
																	playsInline
																	preload="metadata"
																	aria-label={
																		media.description
																	}
																/>
																<figcaption>
																	<Text
																		variant="text-sm/normal"
																		color="text-subtle"
																	>
																		{
																			media.description
																		}
																	</Text>
																</figcaption>
															</figure>
														))}
												</div>
											</section>
										)}
									</div>
								</section>
							)}
						</details>
					</Card>
					{!trackerDisabled && (
						<>
							<section
								className="metrics-grid"
								aria-label="Implementation status"
							>
								{statuses.map((status) => (
									<article
										className="metric-card"
										key={status}
									>
										<span>{status}</span>
										<Text
											variant="text-sm/bold"
											color="text-default"
											tag="strong"
										>
											{counts.get(status) ?? 0}
										</Text>
										<Text
											variant="text-sm/semibold"
											color="text-subtle"
											tag="em"
										>
											{total
												? `${Math.round(((counts.get(status) ?? 0) / total) * 100)}%`
												: "0%"}
										</Text>
										<i
											style={{
												background:
													statusColors[status],
											}}
										/>
									</article>
								))}
							</section>
							<section className="chart-grid">
								<article className="surface chart-panel">
									<ActivitySectionHeading
										className="surface-heading"
										title="Language support"
										description="Implementation status grouped by language"
										actions={
											<ActionTooltipButton
												aria-label="Share"
												tooltip="Share chart"
												variant="secondary"
												size="md"
												icon={ArrowAngleRightUpIcon}
												disabled={readOnly}
												loading={
													shareChartBusy ===
													"language"
												}
												onClick={() =>
													openShareChartDialog(
														"language",
													)
												}
											/>
										}
									/>
									<div className="chart-canvas">
										<StatusChart
											kind="bar"
											tracker={currentTracker}
											onReady={(chart) => {
												languageChart.current = chart;
											}}
										/>
									</div>
								</article>
							</section>
							<LibrariesTable
								tracker={currentTracker}
								onOpenLibrary={onOpenLibrary}
								canEditLibrary={canEditLibrary}
								onEditLibrary={(library) =>
									void libraryEditor.openLibraryEditor(
										library,
									)
								}
								busyEditors={demoEditors}
								openingLibraryId={
									libraryEditor.openingLibraryId
								}
								onOpenLibraryAudit={(library) =>
									void openLibraryAudit(library)
								}
								canFilterOwn={!!viewer?.libraries?.length}
								ownLibraryNames={viewer?.libraries ?? []}
								viewerId={viewer?.id ?? ""}
							/>
						</>
					)}
				</>
			)}
		</TabBar.Panel>
	);
}
