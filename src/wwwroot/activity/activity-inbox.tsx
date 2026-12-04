import { Button, Modal, ModalBody, ModalHeader, NumberBadge, Text } from "@discord/mana";
import { ActionTooltipButton } from "../action-tooltip-button";
import { InboxIcon } from "../icons";
import type { TrackerListItem } from "../tracker/model";

export function ActivityInbox({ open, onOpenChange, trackers, pendingWork, localPreview, onOpenTracker }: {
	open: boolean;
	onOpenChange: (open: boolean) => void;
	trackers: TrackerListItem[];
	pendingWork: Record<string, string[]>;
	localPreview: boolean;
	onOpenTracker: (id: string) => void;
}) {
	const items = trackers.flatMap((tracker) => {
		const libraries = pendingWork[tracker.id] ?? [];
		return tracker.isActive && libraries.length ? [{ tracker, libraries }] : [];
	});
	const count = items.length;

	return (
		<>
			<div className="inbox-action">
				<ActionTooltipButton
					type="button" aria-label={count ? `Inbox, ${count} needing attention` : "Inbox"} aria-haspopup="dialog"
					aria-expanded={open} tooltip="Inbox" size="md" icon={InboxIcon} variant="secondary"
					onClick={() => onOpenChange(true)} />
				{count > 0 && <span className="inbox-count-badge" aria-hidden="true">
					<NumberBadge count={count} color="var(--badge-notification-background)" />
				</span>}
			</div>
			<Modal open={open} onClose={() => onOpenChange(false)} className="activity-inbox-dialog" aria-label="Inbox">
				<ModalHeader title="Inbox" subtitle={localPreview ? "Local preview" : undefined} />
				<ModalBody>
					<section className="form-stack" aria-labelledby="inbox-needs-attention">
						<Text id="inbox-needs-attention" variant="text-md/semibold" tag="h3">Needs attention</Text>
						{items.length ? <ul className="activity-inbox-items">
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
						</ul> : <Text tag="p" variant="text-sm/normal" color="text-secondary">No pending library work.</Text>}
					</section>
				</ModalBody>
			</Modal>
		</>
	);
}
