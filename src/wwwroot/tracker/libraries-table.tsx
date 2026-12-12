import { ActivitySectionHeading } from "../activity/activity-heading";
import type { TrackerDetails, Library } from "./model";
import type { PresenceEditor } from "./edit-presence";
import { useState, useRef, useMemo } from "react";
import {
	type LibrarySortOption,
	isOwnLibrary,
	librarySortCollator,
	librarySortOptions,
	LibraryLink,
	ImplementationLink,
	LibraryNotes,
} from "./library-display";
import { statuses } from "./status-chart";
import {
	Text,
	Switch,
	SearchBar,
	Button,
	BasePopover,
	RadioGroup,
	Table,
	TableHeader,
	TableRow,
	TableColumn,
	TableBody,
	TableCell,
	Chip,
	ArrowsUpDownIcon,
	ClipboardListIcon,
	PencilIcon,
} from "@discord/mana";
import { getLanguageIcon } from "../icons";
import { ActionTooltipButton } from "../action-tooltip-button";
import { ViewerAvatar } from "../activity/viewer-avatar";

type LibrariesTableProps = {
	tracker: TrackerDetails;
	canEditLibrary: (library: Library) => boolean;
	onEditLibrary: (library: Library) => void;
	busyEditors: Record<string, PresenceEditor>;
	openingLibraryId: string | null;
	onOpenLibraryAudit: (library: Library) => void;
	canFilterOwn: boolean;
	ownLibraryNames: string[];
	viewerId: string;
};

export function LibrariesTable({
	tracker,
	canEditLibrary,
	onEditLibrary,
	busyEditors,
	openingLibraryId,
	onOpenLibraryAudit,
	canFilterOwn,
	ownLibraryNames,
	viewerId,
}: LibrariesTableProps) {
	const [librarySearch, setLibrarySearch] = useState("");
	const [librarySort, setLibrarySort] =
		useState<LibrarySortOption>("name-ascending");
	const ownLibrariesFilterStorageKey = `library-tracking:show-only-my-libraries:${viewerId}`;
	const [ownLibrariesFilter, setOwnLibrariesFilter] = useState(() => {
		if (!canFilterOwn) return false;
		try {
			return (
				window.localStorage.getItem(ownLibrariesFilterStorageKey) ===
				"true"
			);
		} catch {
			return false;
		}
	});
	const updateOwnLibrariesFilter = (enabled: boolean) => {
		if (!canFilterOwn) return;
		setOwnLibrariesFilter(enabled);
		try {
			window.localStorage.setItem(
				ownLibrariesFilterStorageKey,
				String(enabled),
			);
		} catch {
			// Keep the in-memory toggle usable when browser storage is unavailable.
		}
	};
	const [librarySortMenuOpen, setLibrarySortMenuOpen] = useState(false);
	const librarySortButtonRef = useRef<HTMLButtonElement>(null);
	const libraryQuery = librarySearch.trim().toLocaleLowerCase();
	const sortedLibraries = useMemo(
		() =>
			[...tracker.libraries]
				.filter(
					(library) =>
						(!(canFilterOwn && ownLibrariesFilter) ||
							isOwnLibrary(library, ownLibraryNames)) &&
						(!libraryQuery ||
							library.name
								.toLocaleLowerCase()
								.includes(libraryQuery) ||
							library.language
								.toLocaleLowerCase()
								.includes(libraryQuery)),
				)
				.sort((a, b) => {
					let comparison: number;
					switch (librarySort) {
						case "name-ascending":
						case "name-descending":
							comparison = librarySortCollator.compare(
								a.name,
								b.name,
							);
							break;
						case "language-ascending":
						case "language-descending":
							comparison = librarySortCollator.compare(
								a.language,
								b.language,
							);
							break;
						case "status-ascending":
						case "status-descending": {
							const aStatus = statuses.indexOf(a.status);
							const bStatus = statuses.indexOf(b.status);
							comparison =
								(aStatus === -1 ? statuses.length : aStatus) -
								(bStatus === -1 ? statuses.length : bStatus);
							break;
						}
						default:
							comparison = 0;
							break;
					}
					return librarySort.endsWith("ascending")
						? comparison
						: -comparison;
				}),
		[
			tracker.libraries,
			libraryQuery,
			librarySort,
			ownLibrariesFilter,
			canFilterOwn,
			ownLibraryNames,
		],
	);
	return (
		<section className="surface libraries-panel">
			<ActivitySectionHeading
				className="surface-heading"
				title="Libraries"
				description="Implementation state for this feature"
				actions={
					<div className="library-table-controls">
						<Switch
							label="Show only my libraries"
							checked={ownLibrariesFilter}
							onChange={updateOwnLibrariesFilter}
							disabled={!canFilterOwn}
						/>
						<SearchBar
							className="library-search"
							query={librarySearch}
							onChange={setLibrarySearch}
							onClear={() => setLibrarySearch("")}
							placeholder="Search libraries"
							aria-label="Search libraries"
							size="md"
						/>
						<Button
							ref={librarySortButtonRef}
							className="library-sort-trigger"
							variant="secondary"
							text="Sort"
							icon={ArrowsUpDownIcon}
							aria-label="Sort libraries"
							aria-haspopup="dialog"
							aria-expanded={librarySortMenuOpen}
							onClick={() =>
								setLibrarySortMenuOpen((open) => !open)
							}
							size="md"
						/>
						<BasePopover
							targetElementRef={librarySortButtonRef}
							shouldShow={librarySortMenuOpen}
							onRequestClose={() => setLibrarySortMenuOpen(false)}
							position="bottom"
							align="end"
							hideCaret
							aria-label="Sort libraries"
							className="library-sort-popover"
						>
							<RadioGroup
								label="Sort by"
								options={librarySortOptions}
								value={librarySort}
								onChange={(value) =>
									setLibrarySort(value as LibrarySortOption)
								}
							/>
						</BasePopover>
					</div>
				}
			/>
			<div className="table-wrap">
				<Table stickyHeader>
					<TableHeader>
						<TableRow>
							<TableColumn className="library-name-column">
								Library
							</TableColumn>
							<TableColumn>Status</TableColumn>
							<TableColumn>Version</TableColumn>
							<TableColumn className="implementation-column">
								Implementation
							</TableColumn>
							<TableColumn className="actions-column">
								Actions
							</TableColumn>
						</TableRow>
					</TableHeader>
					<TableBody>
						{sortedLibraries.length === 0 ? (
							<TableRow>
								<TableCell colSpan={5}>
									No libraries match these filters.
								</TableCell>
							</TableRow>
						) : (
							sortedLibraries.map((library) => {
								const LanguageIcon = getLanguageIcon(
									library.language,
								);
								const canEdit = canEditLibrary(library);
								const editor =
									canEdit &&
									isOwnLibrary(library, ownLibraryNames)
										? busyEditors[library.id]
										: undefined;
								const editBusy =
									!!editor || openingLibraryId === library.id;
								return (
									<TableRow key={library.name}>
										<TableCell className="library-name-column">
											<div className="library-cell">
												<LanguageIcon
													size={20}
													className="library-language-icon"
												/>
												<LibraryLink
													library={library}
												/>
											</div>
										</TableCell>
										<TableCell>
											<Chip
												text={library.status}
												variant={
													library.status ===
													"Released"
														? "greenLight"
														: library.status ===
															  "In Progress"
															? "orangeLight"
															: library.status ===
																  "In Review"
																? "blurpleLight"
																: library.status ===
																	  "Ready For Release"
																	? "yellowLight"
																	: "grayMedium"
												}
											/>
										</TableCell>
										<TableCell>
											<div className="version-cell">
												{library.version || "—"}
											</div>
										</TableCell>
										<TableCell className="implementation-column">
											<ImplementationLink
												library={library}
											/>
										</TableCell>
										<TableCell className="actions-column">
											<div className="library-action-group">
												<ActionTooltipButton
													aria-label={
														editor
															? "Edit library unavailable while someone else is editing"
															: "Edit library"
													}
													tooltip={
														editor
															? `${editor.displayName ?? editor.username} is editing this row`
															: "Edit library"
													}
													variant="primary"
													size="sm"
													icon={PencilIcon}
													disabled={
														!canEdit || editBusy
													}
													loading={editBusy}
													onClick={() => {
														if (
															canEdit &&
															!editBusy
														)
															onEditLibrary(
																library,
															);
													}}
												/>
												<ActionTooltipButton
													aria-label="View implementation history"
													tooltip="View implementation history"
													variant="secondary"
													size="sm"
													icon={ClipboardListIcon}
													disabled={!canEdit}
													onClick={() => {
														if (canEdit)
															void onOpenLibraryAudit(
																library,
															);
													}}
												/>
												<LibraryNotes
													name={library.name}
													note={library.notes}
												/>
												{canFilterOwn && (
													<span
														className="library-editor-avatar-slot"
														aria-hidden={
															editor
																? undefined
																: true
														}
													>
														{editor && (
															<ViewerAvatar
																viewer={editor}
																editing
																className="library-editor-avatar"
																onError={(
																	cause,
																) =>
																	console.warn(
																		"Couldn't open the editing member's profile",
																		cause,
																	)
																}
															/>
														)}
													</span>
												)}
											</div>
										</TableCell>
									</TableRow>
								);
							})
						)}
					</TableBody>
				</Table>
			</div>
		</section>
	);
}
