import type { Library } from "./model";
import {
	type RadioGroupOption,
	Text,
	Anchor,
	CircleInfoIcon,
	BasePopover,
} from "@discord/mana";
import { openActivityLink } from "../activity/discord-actions";
import { useEffect, useEffectEvent, useRef, useState } from "react";
import { ActionTooltipButton } from "../action-tooltip-button";

export function isOwnLibrary(
	library: Pick<Library, "name" | "libraryRoleName">,
	assignedNames: readonly string[] | undefined,
) {
	const currentName = library.name.toLowerCase();
	const configuredName = library.libraryRoleName?.toLowerCase();
	return (
		assignedNames?.some((name) => {
			const match = name.toLowerCase();
			return match === currentName || match === configuredName;
		}) === true
	);
}

export function useOwnLibrariesFilter(viewerId: string, canFilterOwn: boolean) {
	const storageKey = `library-tracking:show-only-my-libraries:${viewerId}`;
	function readPreference() {
		try {
			return window.localStorage.getItem(storageKey) === "true";
		} catch {
			return false;
		}
	}
	const [preference, setPreference] = useState(() => ({ storageKey, enabled: readPreference() }));
	const enabled = canFilterOwn && (preference.storageKey === storageKey ? preference.enabled : readPreference());

	return [enabled, (next: boolean) => {
		if (!canFilterOwn) return;
		setPreference({ storageKey, enabled: next });
		try {
			window.localStorage.setItem(storageKey, String(next));
		} catch {
			// The current view still works when browser storage is unavailable.
		}
	}] as const;
}

export const librarySortCollator = new Intl.Collator(undefined, {
	sensitivity: "base",
	numeric: true,
});

export type LibrarySortOption =
	| "name-ascending"
	| "name-descending"
	| "language-ascending"
	| "language-descending"
	| "status-ascending"
	| "status-descending";

export const librarySortOptions: RadioGroupOption[] = [
	{ value: "name-ascending", name: "Library (A–Z)" },
	{ value: "name-descending", name: "Library (Z–A)" },
	{ value: "language-ascending", name: "Language (A–Z)" },
	{ value: "language-descending", name: "Language (Z–A)" },
	{ value: "status-ascending", name: "Status (Not Started first)" },
	{ value: "status-descending", name: "Status (Released first)" },
];

type ImplementationReference = Pick<Library, "commitUrl" | "implementationUrl"> & {
	pullRequest?: Pick<NonNullable<Library["pullRequest"]>, "url"> | null;
};

export function getImplementationLinkUrl(library: ImplementationReference): string | null {
	return (
		library.pullRequest?.url ??
		library.commitUrl ??
		library.implementationUrl ??
		null
	);
}

export function getImplementationLinkLabel(library: ImplementationReference): string {
	const pullRequestUrl =
		library.pullRequest?.url ?? library.implementationUrl;
	if (pullRequestUrl) {
		try {
			const pullRequestNumber = new URL(pullRequestUrl).pathname.match(
				/\/pull\/(\d+)(?:\/|$)/i,
			)?.[1];
			if (pullRequestNumber) return `#${pullRequestNumber}`;
		} catch {
			// Use the generic label for references that aren't absolute URLs.
		}
	}

	const commitUrl = library.commitUrl ?? library.implementationUrl;
	if (commitUrl) {
		try {
			const pathSegments = new URL(commitUrl).pathname
				.split("/")
				.filter(Boolean);
			const commitSegmentIndex = pathSegments.findIndex((segment) =>
				["commit", "commits"].includes(segment.toLowerCase()),
			);
			const commitSha =
				commitSegmentIndex >= 0
					? pathSegments[commitSegmentIndex + 1]
					: null;
			if (commitSha && /^[a-f\d]{4,40}$/i.test(commitSha)) {
				return `${commitSha.slice(0, 7)}`;
			}
		} catch {
			// Use the generic label for references that aren't absolute URLs.
		}
	}

	return "Open";
}

export function ImplementationLink({ library, onError }: { library: ImplementationReference; onError?: (error: unknown) => void }) {
	const url = getImplementationLinkUrl(library);
	if (!url) return <>—</>;

	const label = getImplementationLinkLabel(library);
	return (
		<Anchor
			href={url}
			aria-label={`Open implementation reference ${label}`}
			onClick={(event) => {
				if (
					event.button !== 0 ||
					event.metaKey ||
					event.ctrlKey ||
					event.shiftKey ||
					event.altKey
				)
					return;
				event.preventDefault();
				const opening = openActivityLink(url);
				if (onError) void opening.catch(onError);
			}}
		>
			{label}
		</Anchor>
	);
}

export function LibraryNotes({
	name,
	note,
	loadNote,
}: {
	name: string;
	note?: string | null;
	loadNote?: (signal: AbortSignal) => Promise<string | null>;
}) {
	const triggerRef = useRef<HTMLButtonElement>(null);
	const [open, setOpen] = useState(false);
	const [loaded, setLoaded] = useState<string | null>(null);
	const available = !!note || !!loadNote;
	const lazy = !!loadNote;
	const requestNote = useEffectEvent((signal: AbortSignal) => loadNote?.(signal));
	useEffect(() => {
		if (!open || !lazy) return;
		const controller = new AbortController();
		void requestNote(controller.signal)?.then(
			(value) => { if (!controller.signal.aborted) setLoaded(value || "No implementation note."); },
			() => { if (!controller.signal.aborted) setLoaded("Couldn’t load the note. Close and reopen to retry."); },
		);
		return () => controller.abort();
	}, [open, lazy]);
	return (
		<>
			<ActionTooltipButton
				ref={triggerRef}
				className="note-trigger"
				size="sm"
				variant="secondary"
				icon={CircleInfoIcon}
				aria-label={`View notes for ${name}`}
				tooltip={
					available ? `View notes for ${name}` : "No implementation note"
				}
				disabled={!available}
				aria-expanded={open && available}
				onClick={() => {
					setLoaded(null);
					setOpen(!open);
				}}
			/>
			<BasePopover
				targetElementRef={triggerRef}
				shouldShow={open && available}
				onRequestClose={() => setOpen(false)}
				position="top"
				align="center"
				aria-label={`Notes for ${name}`}
				className="note-popover"
			>
				<div className="note-popover-body" aria-live={lazy ? "polite" : undefined}>
					{note ?? loaded ?? "Loading note…"}
				</div>
			</BasePopover>
		</>
	);
}
