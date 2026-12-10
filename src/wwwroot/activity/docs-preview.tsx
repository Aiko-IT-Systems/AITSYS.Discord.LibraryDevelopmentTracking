import { useEffect, useLayoutEffect, useRef, useState } from "react";
import type { MouseEvent } from "react";
import {
	AngleBracketsIcon,
	BookIcon,
	Button,
	Card,
	ChevronSmallDownIcon,
	TabBar,
	Tooltip,
	type IconComponent,
} from "@discord/mana";
import { ActionTooltipButton } from "../action-tooltip-button";
import { ActivityPageHeading } from "./activity-heading";
import { openActivityLink } from "./discord-actions";

export type DocsPreviewView = "docs" | "docs-changes";
const modePanelIds = { docs: "docs-rendered-panel", "docs-changes": "docs-diff-panel" } as const;
type Page = {
	slug: string;
	title: string;
	html: string;
	anchors: { id: string; label: string | null }[];
	skippedComponents: string[];
};
type Commit = { sha: string; title: string };
type Bundle = { head: string; pages: Page[] };
type DiffLine = {
	kind: "context" | "add" | "remove" | "meta";
	text: string;
	oldLine?: number;
	newLine?: number;
};
type Highlight = { id: number; hunkIndex: number; lines: number[] };
type DiffFile = {
	path: string;
	highlights?: Highlight[];
	hunks: { label: string; lines: DiffLine[] }[];
};
type Change = Commit & { head: string; files: DiffFile[] };
type ChangeResult = { trackerSha: string; head: string; version: number } & (
	| { change: Change; error?: never }
	| { error: string; change?: never }
);

const endpoint = "/__local-docs-preview";
const reference = "developers/components/reference";

const JumpToTopIcon: IconComponent = ({
	size = 20,
	color = "currentColor",
	className,
}) => (
	<svg
		className={className}
		width={size}
		height={size}
		viewBox="0 0 24 24"
		fill="none"
		stroke={color}
		strokeWidth={2}
		strokeLinecap="round"
		strokeLinejoin="round"
		aria-hidden="true"
	>
		<path d="M5 4h14M12 20V8m-5 5 5-5 5 5" />
	</svg>
);

async function loadPreview<T>(route: string, signal: AbortSignal, authenticated: boolean): Promise<T> {
	const response = await fetch((authenticated ? "/api/v1/activity/docs" : endpoint) + route, {
		headers: authenticated ? undefined : { "x-tracker-docs-preview": "1" },
		signal,
	});
	const result = await response.json();
	if (!response.ok)
		throw new Error(result.message ?? result.error ?? "Couldn’t load the preview.");
	return result;
}

function scrollToDocsAnchor(target: Element) {
	const main = target.closest<HTMLElement>("main");
	const shell = target.closest<HTMLElement>(".activity-shell");
	const scroller = main && /^(auto|scroll)$/.test(getComputedStyle(main).overflowY)
		? main
		: shell ?? main;
	if (!scroller) {
		target.scrollIntoView({ block: "start", inline: "nearest" });
		return;
	}
	const viewport = scroller.getBoundingClientRect();
	const stickyHeader = scroller === shell ? shell.querySelector(".sidebar") : null;
	const headerInset = stickyHeader ? Math.max(0, stickyHeader.getBoundingClientRect().bottom - viewport.top) : 0;
	scroller.scrollTo({
		top: scroller.scrollTop + target.getBoundingClientRect().top - viewport.top - headerInset - 18,
		behavior: "instant",
	});
}

export function DocsPreview({
	view,
	setView,
	trackerTitle,
	trackerSha,
	onLinkError,
	authenticated = false,
}: {
	authenticated?: boolean;
	view: DocsPreviewView;
	setView: (view: DocsPreviewView) => void;
	trackerTitle?: string;
	trackerSha: string | null;
	onLinkError: (cause: unknown) => void;
}) {
	const [bundle, setBundle] = useState<Bundle | null>(null);
	const [error, setError] = useState("");
	const [changeResult, setChangeResult] = useState<ChangeResult | null>(null);
	const [version, setVersion] = useState(0);
	const [pageSlug, setPageSlug] = useState(reference);
	const [focusTarget, setFocusTarget] = useState<
		{ anchor: string } | { block: number; line?: number } | null
	>(null);
	const [activeChange, setActiveChange] = useState<{
		sha: string;
		slug: string;
		id: number;
	} | null>(null);
	const head = bundle?.head;
	const retry = () => {
		setBundle(null);
		setVersion((previous) => previous + 1);
	};
	const article = useRef<HTMLElement>(null);
	const heading = useRef<HTMLDivElement>(null);
	const scrollPositions = useRef<Partial<Record<DocsPreviewView, [number, number]>>>({});
	const restoreScroll = useRef(false);
	const lastFocusTarget = useRef<typeof focusTarget>(null);

	function switchMode(next: DocsPreviewView) {
		if (next === view) return;
		scrollPositions.current[view] = [
			heading.current?.closest("main")?.scrollTop ?? 0,
			heading.current?.closest(".activity-shell")?.scrollTop ?? 0,
		];
		restoreScroll.current = true;
		setView(next);
	}

	useLayoutEffect(() => {
		if (!restoreScroll.current) return;
		restoreScroll.current = false;
		const [mainTop, shellTop] = scrollPositions.current[view] ?? [0, 0];
		heading.current?.closest("main")?.scrollTo(0, mainTop);
		heading.current?.closest(".activity-shell")?.scrollTo(0, shellTop);
	}, [view]);

	function jumpToTop() {
		const top = heading.current;
		if (!top) return;
		top.closest("main")?.scrollTo({ top: 0 });
		top.closest(".activity-shell")?.scrollTo({ top: 0 });
		top.focus({ preventScroll: true });
	}

	useEffect(() => {
		const request = new AbortController();
		setError("");
		void loadPreview<Bundle>("/", request.signal, authenticated)
			.then((next) => { if (!request.signal.aborted) setBundle(next); })
			.catch((cause) => {
				if (!request.signal.aborted) setError(cause.message);
			});
		return () => request.abort();
	}, [authenticated, version]);

	useEffect(() => {
		setActiveChange(null);
		setFocusTarget(null);
	}, [trackerSha, head]);

	useEffect(() => {
		if (!trackerSha || !head) return;
		const request = new AbortController();
		void loadPreview<Change>(
			"/change?" + new URLSearchParams({ sha: trackerSha, head }),
			request.signal,
			authenticated,
		)
			.then((change) => {
				if (request.signal.aborted) return;
				if (change.head !== head) throw new Error("The diff did not match the open Docs revision. Try again.");
				setChangeResult({ trackerSha, head, version, change });
			})
			.catch((cause) => {
				if (!request.signal.aborted)
					setChangeResult({
						trackerSha,
						head,
						version,
						error: cause.message,
					});
			});
		return () => request.abort();
	}, [authenticated, trackerSha, head, version]);

	const currentResult =
		changeResult?.trackerSha === trackerSha &&
		changeResult.head === head &&
		changeResult.version === version
			? changeResult
			: null;
	const change = currentResult?.change;
	const changeError = currentResult?.error;

	const page = bundle?.pages.find((item) => item.slug === pageSlug);
	const highlights = change?.files.find(
		(file) => file.path === pageSlug + ".mdx",
	)?.highlights;
	const stops =
		change?.files.flatMap((file) => {
			const firstByHunk = new Map<number, Highlight>();
			for (const highlight of file.highlights ?? [])
				if (!firstByHunk.has(highlight.hunkIndex))
					firstByHunk.set(highlight.hunkIndex, highlight);
			return [...firstByHunk.values()].map((highlight) => ({
				...highlight,
				slug: file.path.replace(/\.mdx$/, ""),
			}));
		}) ?? [];
	const activeIndex =
		activeChange && activeChange.sha === change?.sha
			? stops.findIndex(
					(stop) =>
						stop.slug === activeChange.slug &&
						stop.id === activeChange.id,
				)
			: -1;

	useEffect(() => {
		const content = article.current;
		if (!content || !highlights) return;
		const marked: Element[] = [];
		for (const { id, lines } of highlights) {
			const block = content.querySelector(
				'[data-docs-block="' + id + '"]',
			);
			if (!block) continue;
			const changedLines = lines
				.map((line) =>
					block.querySelector('[data-docs-line="' + line + '"]'),
				)
				.filter((item) => item !== null);
			marked.push(...(changedLines.length ? changedLines : [block]));
		}
		marked.forEach((element) =>
			element.classList.add("docs-preview-changed"),
		);
		return () =>
			marked.forEach((element) =>
				element.classList.remove("docs-preview-changed"),
			);
	}, [view, page, highlights]);

	useEffect(() => {
		const content = article.current;
		if (view !== "docs" || !focusTarget || !content) return;
		let target: Element | null;
		if ("anchor" in focusTarget)
			target = content.querySelector(
				"#" + CSS.escape(focusTarget.anchor),
			);
		else {
			const block = content.querySelector(
				'[data-docs-block="' + focusTarget.block + '"]',
			);
			target = focusTarget.line
				? (block?.querySelector(
						'[data-docs-line="' + focusTarget.line + '"]',
					) ?? block)
				: block;
		}
		for (
			let element = target?.parentElement;
			element && element !== content;
			element = element.parentElement
		)
			if (element instanceof HTMLDetailsElement) element.open = true;
		if (target && lastFocusTarget.current !== focusTarget) {
			if ("anchor" in focusTarget) scrollToDocsAnchor(target);
			else target.scrollIntoView({ block: "center", inline: "nearest" });
			lastFocusTarget.current = focusTarget;
		}
		if (!target || "anchor" in focusTarget) return;
		target.classList.add("docs-preview-current-change");
		return () => target.classList.remove("docs-preview-current-change");
	}, [view, page, focusTarget]);

	function openPage(slug: string, id?: string) {
		setPageSlug(slug);
		setView("docs");
		setActiveChange(null);
		setFocusTarget(id ? { anchor: id } : null);
		if (!id) {
			article.current?.closest("main")?.scrollTo(0, 0);
			article.current?.closest(".activity-shell")?.scrollTo(0, 0);
		}
	}

	function focusChange(slug: string, highlight: Highlight) {
		if (!change) return;
		setPageSlug(slug);
		setView("docs");
		setActiveChange({ sha: change.sha, slug, id: highlight.id });
		setFocusTarget({ block: highlight.id, line: highlight.lines[0] });
	}

	function stepChange(direction: -1 | 1) {
		const index =
			activeIndex < 0
				? direction > 0
					? 0
					: stops.length - 1
				: (activeIndex + direction + stops.length) % stops.length;
		const stop = stops[index];
		if (stop) focusChange(stop.slug, stop);
	}

	function handleLink(event: MouseEvent<HTMLElement>) {
		if (
			event.button !== 0 ||
			event.metaKey ||
			event.ctrlKey ||
			event.altKey ||
			event.shiftKey
		)
			return;
		const link =
			event.target instanceof Element ? event.target.closest("a") : null;
		const href = link?.getAttribute("href");
		if (!href) return;
		if (/^https?:\/\//i.test(href)) {
			event.preventDefault();
			void openActivityLink(href).catch(onLinkError);
			return;
		}
		if (!href.startsWith("#") && !href.startsWith("?docsPage=")) return;
		event.preventDefault();
		const [route, encodedId] = href.split("#", 2);
		let id = encodedId;
		if (id) {
			try {
				id = decodeURIComponent(id);
			} catch {
				/* keep the original anchor */
			}
		}
		openPage(new URLSearchParams(route).get("docsPage") ?? pageSlug, id);
	}

	return (
		<TabBar.Panel id="docs" aria-label="Docs">
			<section className="activity-page docs-preview">
				<div
					className="docs-preview-heading"
					ref={heading}
					tabIndex={-1}
				>
					<ActivityPageHeading
						title="Docs"
						description={
							view === "docs"
								? "Browse Discord API documentation and see what changed for the selected tracker."
								: "Review documentation changes for the selected tracker."
						}
					/>
				</div>
				{error && (
					<div className="docs-preview-error">
						<p role="alert">{error}</p>
						<Button text="Retry" size="sm" variant="secondary" onClick={retry} />
					</div>
				)}
				{!bundle && !error && (
					<p role="status">Loading documentation…</p>
				)}
				{bundle && (
					<>
						<TabBar.Panel id={modePanelIds[view]} aria-label={view === "docs" ? "Rendered" : "Diff"}>
							<div className="docs-preview-layout" data-view={view}>
								{view === "docs" && <nav className="docs-preview-nav" aria-label="Docs pages">
									{["components", "interactions"].map((group) => (
										<div key={group}>
											<h2>{group === "components" ? "Components" : "Interactions"}</h2>
											{bundle.pages.filter((item) => item.slug.split("/")[1] === group).map((item) => (
												<button
													type="button"
													key={item.slug}
													aria-current={pageSlug === item.slug ? "page" : undefined}
													onClick={() => openPage(item.slug)}
												>
													{item.title}
												</button>
											))}
										</div>
									))}
								</nav>}
								<div className="docs-preview-content">
									{view === "docs" ? page && (
										<Card type="custom" padding={16} className="docs-preview-page">
											<h1>{page.title}</h1>
											<article ref={article} onClick={handleLink} dangerouslySetInnerHTML={{ __html: page.html }} />
										</Card>
									) : (
										<>
											{!trackerSha && (
											<p role="status">
												{trackerTitle
													? "This tracker has no linked Gremlin commit."
													: "Select a tracker in the Activity to see its changes."}
											</p>
											)}
											{changeError && (
											<div className="docs-preview-error">
											<p role="status">{changeError}</p>
											<Button text="Retry" size="sm" variant="secondary" onClick={retry} />
											</div>
											)}
											{trackerSha && !currentResult && (
											<p role="status">
												Reading the commit diff…
											</p>
											)}
											{change && (
											<div className="docs-preview-diffs">
												<h2>
													{change.title}{" "}
													<code>
														{change.sha.slice(0, 8)}
													</code>
												</h2>
												{!change.files.length && (
													<p>
														This commit does not change any
														previewed pages.
													</p>
												)}
												{change.files.map((file) => (
													<Card
														type="custom"
														padding={12}
														key={file.path}
														className="docs-preview-diff-card"
													>
														<div className="docs-preview-file">
															<h3>{file.path}</h3>
															{file.highlights?.[0] && (
																<Button
																	text="Open in Docs"
																	size="sm"
																	variant="secondary"
																	onClick={() =>
																		focusChange(
																			file.path.replace(
																				/\.mdx$/,
																				"",
																			),
																			file
																				.highlights![0],
																		)
																	}
																/>
															)}
														</div>
														<div
															className="docs-preview-diff"
															aria-label={
																"Diff for " + file.path
															}
														>
															{file.hunks.map(
																(hunk, hunkIndex) => (
																	<div
																		key={hunkIndex}
																	>
																		<div className="docs-preview-hunk">
																			{hunk.label}
																		</div>
																		{hunk.lines.map(
																			(
																				line,
																				index,
																			) => (
																				<div
																					key={
																						index
																					}
																					data-kind={
																						line.kind
																					}
																					className="docs-preview-diff-line"
																				>
																					<span aria-hidden="true">
																						{
																							line.oldLine
																						}
																					</span>
																					<span aria-hidden="true">
																						{
																							line.newLine
																						}
																					</span>
																					<code>
																						{
																							line.text
																						}
																					</code>
																				</div>
																			),
																		)}
																	</div>
																),
															)}
														</div>
													</Card>
												))}
											</div>
											)}
										</>
									)}
								</div>
							</div>
						</TabBar.Panel>
					</>
				)}
				{bundle && (
					<div
						className="docs-preview-change-controls"
						role="group"
						aria-label="Preview navigation"
					>
						{view === "docs" && stops.length > 0 && (
							<>
								<span className="docs-preview-prev-change">
									<ActionTooltipButton
										aria-label="Previous change"
										tooltip="Previous change"
										variant="secondary"
										size="sm"
										icon={ChevronSmallDownIcon}
										onClick={() => stepChange(-1)}
									/>
								</span>
								<span
									className="docs-preview-change-count"
									role="status"
								>
									{activeIndex < 0
										? stops.length + " changes"
										: activeIndex +
											1 +
											" / " +
											stops.length}
								</span>
								<ActionTooltipButton
									aria-label="Next change"
									tooltip="Next change"
									variant="secondary"
									size="sm"
									icon={ChevronSmallDownIcon}
									onClick={() => stepChange(1)}
								/>
							</>
						)}
						<TabBar
							type="top-pill"
							className="docs-preview-mode"
							aria-label="Docs view"
							selectedItem={modePanelIds[view]}
							onItemSelect={(item) => {
								if (item === modePanelIds.docs) switchMode("docs");
								if (item === modePanelIds["docs-changes"]) switchMode("docs-changes");
							}}
						>
							<Tooltip asContainer ariaHidden text="Rendered docs" position="top">
								<TabBar.Item id={modePanelIds.docs} aria-label="Rendered"><BookIcon size={16} /></TabBar.Item>
							</Tooltip>
							<Tooltip asContainer ariaHidden text="Diff" position="top">
								<TabBar.Item id={modePanelIds["docs-changes"]} aria-label="Diff"><AngleBracketsIcon size={16} /></TabBar.Item>
							</Tooltip>
						</TabBar>
						<ActionTooltipButton
							aria-label="Jump to top"
							tooltip="Jump to top"
							size="sm"
							variant="secondary"
							icon={JumpToTopIcon}
							onClick={jumpToTop}
						/>
					</div>
				)}
			</section>
		</TabBar.Panel>
	);
}
