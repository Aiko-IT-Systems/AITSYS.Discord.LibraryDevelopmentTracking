import { useEffect, useState } from "react";
import type { TestingSelfServiceSnapshot } from "./testing-self-service";
import { Button, Modal, ModalBody, ModalHeader, NumberBadge, TabBar, Text, InboxIcon } from "@discord/mana";
import { ActionTooltipButton } from "../action-tooltip-button";
import type { TrackerListItem } from "../tracker/model";

export function ActivityInbox({ open, onOpenChange, trackers, pendingWork, localPreview, onOpenTracker,
	viewerId, botSnapshot, staffPending, onOpenTesting, onOpenStaffRequests }: {
	open: boolean;
	onOpenChange: (open: boolean) => void;
	trackers: TrackerListItem[];
	pendingWork: Record<string, string[]>;
	localPreview: boolean;
	viewerId?: string;
	botSnapshot: TestingSelfServiceSnapshot | null;
	staffPending: number;
	onOpenTesting: () => void;
	onOpenStaffRequests: () => void;
	onOpenTracker: (id: string) => void;
}) {
	const items = trackers.flatMap((tracker) => {
		const libraries = pendingWork[tracker.id] ?? [];
		return tracker.isActive && libraries.length ? [{ tracker, libraries }] : [];
	});
	const readKey = viewerId ? `activity-inbox-read:${viewerId}` : null;
	const [seen, setSeen] = useState<{ key: string | null; ids: string[] }>({ key: null, ids: [] });
	useEffect(() => {
		try {
			const stored: unknown = readKey && JSON.parse(localStorage.getItem(readKey) ?? "[]");
			setSeen({ key: readKey, ids: Array.isArray(stored) ? stored.filter((id) => typeof id === "string").slice(0, 100) : [] });
		} catch {
			setSeen({ key: readKey, ids: [] });
		}
	}, [readKey]);
	const readIds = seen.key === readKey ? seen.ids : [];
	const updates = (botSnapshot?.requests ?? []).filter((item) => item.decision !== null)
		.sort((left, right) => (right.reviewedAt ?? right.createdAt).localeCompare(left.reviewedAt ?? left.createdAt));
	const unread = updates.filter((item) => !readIds.includes(item.id)).length;
	const count = items.length + staffPending + unread;
	const [selectedTab, setSelectedTab] = useState<"inbox-attention" | "inbox-updates">("inbox-attention");

	function markRead(ids: string[]) {
		const next = [...new Set([...ids, ...readIds])].slice(0, 100);
		setSeen({ key: readKey, ids: next });
		try { if (readKey) localStorage.setItem(readKey, JSON.stringify(next)); } catch { /* Storage is optional. */ }
	}

	return (
		<>
			<div className="inbox-action">
				<ActionTooltipButton
					type="button" aria-label={count ? `Inbox, ${count} new or pending` : "Inbox"} aria-haspopup="dialog"
					aria-expanded={open} tooltip="Inbox" size="md" icon={InboxIcon} variant="secondary"
					onClick={() => {
						setSelectedTab(items.length || staffPending || !unread ? "inbox-attention" : "inbox-updates");
						onOpenChange(true);
					}} />
				{count > 0 && <span className="inbox-count-badge" aria-hidden="true">
					<NumberBadge count={count} color="var(--badge-notification-background)" />
				</span>}
			</div>
			<Modal open={open} onClose={() => onOpenChange(false)} className="activity-inbox-dialog" aria-label="Inbox">
				<ModalHeader title={<span className="activity-inbox-title"><InboxIcon size={18} />Inbox</span>}
					subtitle={localPreview ? "Local preview" : undefined}
					trailing={selectedTab === "inbox-updates" && unread > 0 && <Button text="Mark all read" size="sm" variant="secondary"
						onClick={() => markRead(updates.map((item) => item.id))} />} />
				<TabBar type="top" selectedItem={selectedTab} aria-label="Inbox views" className="activity-inbox-tabs"
					onItemSelect={(id) => { if (id === "inbox-attention" || id === "inbox-updates") setSelectedTab(id); }}>
					<TabBar.Item id="inbox-attention">Needs attention</TabBar.Item>
					<TabBar.Item id="inbox-updates">Recent updates{unread > 0 ? ` (${unread})` : ""}</TabBar.Item>
				</TabBar>
				<ModalBody>
					<TabBar.Panel id="inbox-attention" aria-label="Needs attention" hidden={selectedTab !== "inbox-attention"}>
						{items.length || staffPending > 0 ? <ul className="activity-inbox-items">
							{staffPending > 0 && <li className="activity-inbox-item">
								<Text tag="p" variant="text-md/semibold">{staffPending} pending bot {staffPending === 1 ? "request" : "requests"}</Text>
								<Button text="Review requests" size="sm" variant="secondary"
									onClick={() => { onOpenChange(false); onOpenStaffRequests(); }} />
							</li>}
							{items.map(({ tracker, libraries }) => (
								<li key={tracker.id} className="activity-inbox-item">
									<div>
										<Text tag="p" variant="text-md/semibold">{tracker.name}</Text>
										<Text tag="p" variant="text-sm/normal" color="text-secondary">{libraries.join(", ")}</Text>
									</div>
									<Button text="Open tracker" aria-label={`Open tracker: ${tracker.name}`} size="sm" variant="secondary"
										onClick={() => { onOpenChange(false); onOpenTracker(tracker.id); }} />
								</li>
							))}
						</ul> : <Text tag="p" variant="text-sm/normal" color="text-secondary">Nothing needs attention.</Text>}
					</TabBar.Panel>
					<TabBar.Panel id="inbox-updates" aria-label="Recent updates" hidden={selectedTab !== "inbox-updates"}>
						{updates.length ? <ul className="activity-inbox-items">
							{updates.map((item) => <li key={item.id} className="activity-inbox-item">
								<div>
									<Text tag="p" variant="text-md/semibold">Bot {item.kind === "removal" ? "removal" : "registration"} {item.decision}{readIds.includes(item.id) ? "" : " · New"}</Text>
									<Text tag="p" variant="text-sm/normal" color="text-secondary">
										{item.botName ?? `Application ${item.botId}`} · {botSnapshot?.guilds.find((guild) => guild.id === item.guildId)?.name}
									</Text>
								</div>
								<Button text="Open Testing" size="sm" variant="secondary"
									onClick={() => { markRead([item.id]); onOpenChange(false); onOpenTesting(); }} />
							</li>)}
						</ul> : <Text tag="p" variant="text-sm/normal" color="text-secondary">No updates yet.</Text>}
					</TabBar.Panel>
				</ModalBody>
			</Modal>
		</>
	);
}
