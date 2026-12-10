import { useEffect, useEffectEvent, useState } from "react";
import type { TestingSelfServiceSnapshot } from "./testing-self-service";
import {
	AnalyticsIcon,
	ChevronSmallRightIcon,
	CircleCheckIcon,
	CircleXIcon,
	ClipboardListIcon,
	DoubleCheckmarkIcon,
	InboxIcon,
	Modal,
	ModalBody,
	ModalHeader,
	NumberBadge,
	TabBar,
	Text,
} from "@discord/mana";
import { ActionTooltipButton } from "../action-tooltip-button";
import type { TrackerListItem } from "../tracker/model";

const inboxDate = new Intl.DateTimeFormat(undefined, {
	month: "short",
	day: "numeric",
	hour: "numeric",
	minute: "2-digit",
});

function InboxEntry({
	icon: Icon,
	title,
	detail,
	timestamp,
	unread,
	action,
	onClick,
}: {
	icon: typeof InboxIcon;
	title: string;
	detail: string;
	timestamp?: string;
	unread?: boolean;
	action: string;
	onClick: () => void;
}) {
	const date = timestamp ? new Date(timestamp) : null;
	return (
		<li>
			<button
				type="button"
				className="activity-inbox-entry"
				data-unread={unread || undefined}
				onClick={onClick}
			>
				<span className="activity-inbox-entry-icon">
					<Icon size={18} aria-hidden="true" />
				</span>
				<span className="activity-inbox-entry-copy">
					<Text tag="span" variant="text-sm/semibold">
						{title}
						{unread && (
							<>
								<span
									className="activity-inbox-unread"
									aria-hidden="true"
								/>
								<span className="mana-visually-hidden">
									{" "}
									(Unread)
								</span>
							</>
						)}
					</Text>
					<Text
						tag="span"
						variant="text-sm/normal"
						color="text-subtle"
					>
						{detail}
					</Text>
					{date && Number.isFinite(date.getTime()) && (
						<time dateTime={timestamp}>
							{inboxDate.format(date)}
						</time>
					)}
					<span className="mana-visually-hidden">. {action}</span>
				</span>
				<ChevronSmallRightIcon
					size={20}
					className="activity-inbox-entry-arrow"
					aria-hidden="true"
				/>
			</button>
		</li>
	);
}

function InboxEmpty({ title, detail }: { title: string; detail: string }) {
	return (
		<div className="activity-inbox-empty">
			<InboxIcon size={26} aria-hidden="true" />
			<Text tag="p" variant="text-md/semibold">
				{title}
			</Text>
			<Text tag="p" variant="text-sm/normal" color="text-subtle">
				{detail}
			</Text>
		</div>
	);
}

export function ActivityInbox({
	open,
	onOpenChange,
	trackers,
	pendingWork,
	localPreview,
	onOpenTracker,
	viewerId,
	botSnapshot,
	onReadUpdates,
	onReadError,
	staffPending,
	onOpenTesting,
	onOpenStaffRequests,
}: {
	open: boolean;
	onOpenChange: (open: boolean) => void;
	trackers: TrackerListItem[];
	pendingWork: Record<string, string[]>;
	localPreview: boolean;
	viewerId?: string;
	botSnapshot: TestingSelfServiceSnapshot | null;
	onReadUpdates: (ids: string[]) => Promise<void>;
	onReadError: (cause: unknown, title?: string) => void;
	staffPending: number;
	onOpenTesting: () => void;
	onOpenStaffRequests: () => void;
	onOpenTracker: (id: string) => void;
}) {
	const items = trackers.flatMap((tracker) => {
		const libraries = pendingWork[tracker.id] ?? [];
		return tracker.isActive && libraries.length
			? [{ tracker, libraries }]
			: [];
	});
	const readKey = viewerId ? `activity-inbox-read:${viewerId}` : null;
	const [seen, setSeen] = useState<{ key: string | null; ids: string[] }>({
		key: null,
		ids: [],
	});
	const importLegacyReads = useEffectEvent(async (key: string, value: string, ids: string[]) => {
		try {
			await onReadUpdates(ids);
			if (localStorage.getItem(key) === value) localStorage.removeItem(key);
		} catch {
			// Keep the old record and retry on the next launch.
		}
	});
	useEffect(() => {
		let ids: string[] = [];
		try {
			const value = readKey && localStorage.getItem(readKey);
			const stored: unknown = value ? JSON.parse(value) : [];
			if (Array.isArray(stored))
				ids = stored.filter((id): id is string =>
					typeof id === "string" && /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(id) &&
					id !== "00000000-0000-0000-0000-000000000000").slice(0, 100);
			if (readKey && value && ids.length)
				void importLegacyReads(readKey, value, ids);
		} catch {
			/* Storage is optional. */
		}
		setSeen({ key: readKey, ids });
	}, [readKey]);
	const readIds = seen.key === readKey ? seen.ids : [];
	const updates = (botSnapshot?.requests ?? [])
		.filter((item) => item.decision !== null && !item.updateReadAt && !readIds.includes(item.id))
		.sort((left, right) =>
			(right.reviewedAt ?? right.createdAt).localeCompare(
				left.reviewedAt ?? left.createdAt,
			),
		);
	const unread = updates.length;
	const [savingReads, setSavingReads] = useState(false);
	const count = items.length + staffPending + unread;
	const [selectedTab, setSelectedTab] = useState<
		"inbox-attention" | "inbox-updates"
	>("inbox-attention");

	async function markRead(ids: string[], afterRead?: () => void) {
		if (savingReads) return;
		setSavingReads(true);
		try {
			await onReadUpdates(ids);
			afterRead?.();
		} catch (error) {
			onReadError(error, "Couldn’t mark updates as read");
		} finally {
			setSavingReads(false);
		}
	}

	return (
		<>
			<div className="inbox-action">
				<ActionTooltipButton
					type="button"
					aria-label={
						count ? `Inbox, ${count} new or pending` : "Inbox"
					}
					aria-haspopup="dialog"
					aria-expanded={open}
					tooltip="Inbox"
					size="md"
					icon={InboxIcon}
					variant="icon-only"
					onClick={() => {
						setSelectedTab(
							items.length || staffPending || !unread
								? "inbox-attention"
								: "inbox-updates",
						);
						onOpenChange(true);
					}}
				/>
				{count > 0 && (
					<span className="inbox-count-badge" aria-hidden="true">
						<NumberBadge
							count={count}
							color="var(--badge-notification-background)"
						/>
					</span>
				)}
			</div>
			<Modal
				open={open}
				onClose={() => onOpenChange(false)}
				className="activity-inbox-dialog"
			>
				<ModalHeader
					title="Inbox"
					subtitle={localPreview ? "Local preview" : undefined}
				/>
				<div className="activity-inbox-toolbar">
					<TabBar
						type="top-pill"
						selectedItem={selectedTab}
						aria-label="Inbox views"
						className="activity-inbox-tabs"
						onItemSelect={(id) => {
							if (
								id === "inbox-attention" ||
								id === "inbox-updates"
							)
								setSelectedTab(id);
						}}
					>
						<TabBar.Item id="inbox-attention">
							Needs attention
						</TabBar.Item>
						<TabBar.Item id="inbox-updates">
							Updates{unread > 0 ? ` (${unread})` : ""}
						</TabBar.Item>
					</TabBar>
					{selectedTab === "inbox-updates" && unread > 0 && (
						<ActionTooltipButton
							aria-label="Mark all read"
							tooltip="Mark all read"
							icon={DoubleCheckmarkIcon}
							size="sm"
							variant="icon-only"
							disabled={savingReads}
							onClick={() =>
								void markRead(updates.map((item) => item.id))
							}
						/>
					)}
				</div>
				<ModalBody className="activity-inbox-feed">
					<TabBar.Panel
						id="inbox-attention"
						aria-label="Needs attention"
						hidden={selectedTab !== "inbox-attention"}
					>
						{items.length || staffPending > 0 ? (
							<ul className="activity-inbox-items">
								{staffPending > 0 && (
									<InboxEntry
										icon={ClipboardListIcon}
										title={`${staffPending} pending bot ${staffPending === 1 ? "request" : "requests"}`}
										detail="Waiting for review"
										action="Review requests"
										onClick={() => {
											onOpenChange(false);
											onOpenStaffRequests();
										}}
									/>
								)}
								{items.map(({ tracker, libraries }) => (
									<InboxEntry
										key={tracker.id}
										icon={AnalyticsIcon}
										title={tracker.name}
										detail={libraries.join(", ")}
										action="Open tracker"
										onClick={() => {
											onOpenChange(false);
											onOpenTracker(tracker.id);
										}}
									/>
								))}
							</ul>
						) : (
							<InboxEmpty
								title="You’re all caught up"
								detail="Nothing needs your attention right now."
							/>
						)}
					</TabBar.Panel>
					<TabBar.Panel
						id="inbox-updates"
						aria-label="Updates"
						hidden={selectedTab !== "inbox-updates"}
					>
						{updates.length ? (
							<ul className="activity-inbox-items">
								{updates.map((item) => {
									const server = botSnapshot?.guilds.find(
										(guild) => guild.id === item.guildId,
									)?.name;
									const decision = `${item.kind === "removal" ? "Removal" : "Registration"} ${item.decision}`;
									return (
										<InboxEntry
											key={item.id}
											icon={
												item.decision === "approved"
													? CircleCheckIcon
													: CircleXIcon
											}
											title={
												item.botName ??
												`Application ${item.botId}`
											}
											detail={
												server
													? `${decision} · ${server}`
													: decision
											}
											timestamp={
												item.reviewedAt ??
												item.createdAt
											}
											unread
											action="Open Manage Apps"
											onClick={() => void markRead([item.id], () => {
												onOpenChange(false);
												onOpenTesting();
											})}
										/>
									);
								})}
							</ul>
						) : (
							<InboxEmpty
								title="No unread updates"
								detail="Decisions on your bot requests will show up here."
							/>
						)}
					</TabBar.Panel>
				</ModalBody>
			</Modal>
		</>
	);
}
