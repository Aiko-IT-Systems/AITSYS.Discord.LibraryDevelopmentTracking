import type { Library, ImplementationAudit } from "./model";
import {
	Modal,
	ModalHeader,
	ModalBody,
	Text,
	ArrowSmallRightIcon,
	ChevronSmallRightIcon,
	ClipboardListIcon,
} from "@discord/mana";
import { openActivityUserPopout } from "../activity/discord-actions";

type AuditLogModalProps = {
	library: Library | null;
	entries: ImplementationAudit[];
	loading: boolean;
	onClose: () => void;
	onError: (cause: unknown, title?: string) => void;
};

export function AuditLogModal({
	library,
	entries,
	loading,
	onClose,
	onError,
}: AuditLogModalProps) {
	return (
		<Modal
			open={library !== null}
			onClose={onClose}
			size="lg"
			className="audit-log-dialog"
		>
			<ModalHeader
				title={
					<span className="audit-modal-title">
						<ClipboardListIcon size={20} />
						Audit Log
					</span>
				}
				subtitle={library?.name ?? ""}
			/>
			<ModalBody>
				<div className="audit-list" aria-live="polite">
					{loading ? (
						<Text
							variant="text-sm/normal"
							color="text-subtle"
							tag="p"
							className="muted"
						>
							Loading history…
						</Text>
					) : entries.length ? (
						entries.map((entry, index) => {
							const actorName =
								entry.actorName ||
								(entry.source === "github"
									? "GitHub automation"
									: "System");
							const hasValues = Boolean(
								entry.previousValue || entry.newValue,
							);
							const rowContent = (
								<div className="audit-entry-copy">
									<div className="audit-entry-line">
										<Text
											variant="text-md/medium"
											color="text-default"
											tag="strong"
										>
											{actorName}
										</Text>
										<Text
											variant="text-md/normal"
											color="text-subtle"
											tag="span"
										>
											{entry.summary}
										</Text>
									</div>
									<Text
										variant="text-sm/normal"
										color="text-subtle"
										tag="span"
									>
										<time dateTime={entry.occurredAt}>
											{new Intl.DateTimeFormat(
												undefined,
												{
													dateStyle: "medium",
													timeStyle: "short",
												},
											).format(
												new Date(entry.occurredAt),
											)}
										</time>
									</Text>
								</div>
							);
							return (
								<article
									className="audit-entry"
									key={`${entry.occurredAt}-${index}`}
								>
									{entry.actorDiscordUserId ? (
										<button
											className="audit-actor"
											type="button"
											aria-label={`Open ${actorName} Discord profile`}
											title={`Open ${actorName} Discord profile`}
											onClick={(event) => {
												const bounds =
													event.currentTarget.getBoundingClientRect();
												void openActivityUserPopout(
													entry.actorDiscordUserId!,
													Math.round(
														bounds.left +
															bounds.width / 2,
													),
													Math.round(bounds.bottom),
												).catch((cause) =>
													onError(
														cause,
														"Couldn't open this Discord profile",
													),
												);
											}}
										>
											{entry.actorAvatarUrl ? (
												<img
													src={entry.actorAvatarUrl}
													alt=""
													className="audit-actor-avatar"
												/>
											) : (
												<span
													className="audit-actor-avatar-fallback"
													aria-hidden="true"
												>
													{actorName
														.slice(0, 1)
														.toUpperCase()}
												</span>
											)}
										</button>
									) : (
										<span
											className="audit-source-icon"
											aria-hidden="true"
										>
											<ClipboardListIcon size={16} />
										</span>
									)}
									{hasValues ? (
										<details className="audit-entry-details">
											<summary className="audit-entry-summary">
												{rowContent}
												<ChevronSmallRightIcon
													className="audit-entry-chevron"
													size={18}
													aria-hidden="true"
												/>
											</summary>
											<div className="audit-values">
												<span>
													{entry.previousValue || "—"}
												</span>
												<ArrowSmallRightIcon
													size={14}
													aria-hidden="true"
												/>
												<span>
													{entry.newValue || "—"}
												</span>
											</div>
										</details>
									) : (
										<div className="audit-entry-summary">
											{rowContent}
										</div>
									)}
								</article>
							);
						})
					) : (
						<Text
							variant="text-sm/normal"
							color="text-subtle"
							tag="p"
							className="muted"
						>
							No changes have been recorded for this
							implementation yet.
						</Text>
					)}
				</div>
			</ModalBody>
		</Modal>
	);
}
