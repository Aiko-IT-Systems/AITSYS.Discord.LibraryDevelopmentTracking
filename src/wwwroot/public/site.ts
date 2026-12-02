import {
	ArcElement,
	BarController,
	BarElement,
	CategoryScale,
	Chart,
	DoughnutController,
	Legend,
	LinearScale,
	Tooltip as ChartTooltip
} from "chart.js";

type StatusValue = "NotStarted" | "InProgress" | "InReview" | "ReadyForRelease" | "Released";

interface StatusOption {
	value: StatusValue;
	label: string;
	color: string;
}

interface PublicLibraryStatus {
	name: string;
	language: string;
	repositoryUrl: string | null;
	status: StatusValue;
	version: string | null;
	pullRequest: PublicPullRequestLink | null;
	commitUrl: string | null;
}

interface PublicPullRequestLink {
	url: string;
	number: number;
}

interface PublicFeatureSummary {
	key: string;
	title: string;
	description: string | null;
	category: string | null;
	discordReleaseDate: string | null;
	libraryCount: number;
}

interface PublicFeatureStats {
	key: string;
	statusCounts: { name: StatusValue; count: number }[];
	languageBreakdown: { language: string; statusCounts: Record<string, number> }[];
}

interface PublicFeatureDetails {
	key: string;
	title: string;
	description: string | null;
	category: string | null;
	references: { kind: string; url: string }[];
	media: { id: string; description: string; contentType: string; url: string }[];
	libraries: PublicLibraryStatus[];
}

interface PublicSummaryResponse {
	features: PublicFeatureSummary[];
	featureCount: number;
	libraryCount: number;
	implementationCount: number;
}

const statuses: StatusOption[] = [
	{ value: "NotStarted", label: "Not Started", color: "#80848e" },
	{ value: "InProgress", label: "In Progress", color: "#da8a3a" },
	{ value: "InReview", label: "In Review", color: "#5865f2" },
	{ value: "ReadyForRelease", label: "Ready For Release", color: "#f0b232" },
	{ value: "Released", label: "Released", color: "#23a55a" }
];

Chart.register(ArcElement, BarController, BarElement, CategoryScale, DoughnutController, Legend, LinearScale, ChartTooltip);

const state: {
	features: PublicFeatureSummary[];
	statsByKey: Map<string, PublicFeatureStats>;
	detailsByKey: Map<string, PublicFeatureDetails | null>;
	loadingDetailKey: string | null;
	query: string;
} = { features: [], statsByKey: new Map(), detailsByKey: new Map(), loadingDetailKey: null, query: "" };

const overview = requiredElement<HTMLElement>("#overview");
const detail = requiredElement<HTMLElement>("#feature-detail");
const intro = requiredElement<HTMLElement>(".intro");
const content = requiredElement<HTMLElement>("#catalog-content");
const search = requiredElement<HTMLInputElement>("#search");
const brandAvatar = requiredElement<HTMLImageElement>("#brand-avatar");
const charts = new Set<Chart>();
let chartObserver: IntersectionObserver | null = null;
let detailChart: Chart | null = null;
let detailLanguageChart: Chart | null = null;

function requiredElement<T extends Element>(selector: string): T {
	const element = document.querySelector<T>(selector);
	if (!element)
		throw new Error(`Missing required page element: ${selector}`);
	return element;
}

function node<K extends keyof HTMLElementTagNameMap>(tag: K, className = "", text?: string | null): HTMLElementTagNameMap[K] {
	const element = document.createElement(tag);
	if (className)
		element.className = className;
	if (text !== undefined && text !== null)
		element.textContent = text;
	return element;
}

function formatStatus(status: string): string {
	return status.replace(/([a-z])([A-Z])/g, "$1 $2");
}

function safeRepositoryUrl(value: string | null): string | null {
	if (!value)
		return null;
	try {
		const url = new URL(value);
		return url.protocol === "https:"
			&& url.hostname === "github.com"
			&& !url.username
			&& !url.password
			&& (!url.port || url.port === "443")
			&& !url.search
			&& !url.hash
			&& url.pathname.split("/").filter(Boolean).length === 2
			? url.href
			: null;
	} catch {
		return null;
	}
}

function safePullRequestUrl(value: string): string | null {
	try {
		const url = new URL(value);
		return url.protocol === "https:"
			&& url.hostname === "github.com"
			&& !url.username
			&& !url.password
			&& (!url.port || url.port === "443")
			&& !url.search
			&& !url.hash
			&& /^\/[^/]+\/[^/]+\/pull\/\d+\/?$/i.test(url.pathname)
			? url.href
			: null;
	} catch {
		return null;
	}
}

function safeCommitUrl(value: string | null): string | null {
	if (!value)
		return null;
	try {
		const url = new URL(value);
		return url.protocol === "https:"
			&& url.hostname === "github.com"
			&& !url.username
			&& !url.password
			&& (!url.port || url.port === "443")
			&& !url.search
			&& !url.hash
			&& /^\/[^/]+\/[^/]+\/commit\/[0-9a-f]{7,40}\/?$/i.test(url.pathname)
			? url.href
			: null;
	} catch {
		return null;
	}
}

function safeDiscordAnnouncementUrl(value: string): string | null {
	try {
		const url = new URL(value);
		return url.protocol === "https:"
			&& ["discord.com", "discordapp.com", "canary.discord.com", "ptb.discord.com"].includes(url.hostname)
			&& !url.username
			&& !url.password
			&& (!url.port || url.port === "443")
			&& !url.search
			&& !url.hash
			&& /^\/channels\/\d{17,20}\/\d{17,20}(?:\/\d{17,20})?\/?$/i.test(url.pathname)
			? url.href
			: null;
	} catch {
		return null;
	}
}

function safeFeatureMediaUrl(value: string): string | null {
	try {
		const url = new URL(value, window.location.origin);
		return url.origin === window.location.origin
			&& /^\/api\/v1\/trackers\/[^/]+\/media\/[0-9a-f-]{36}$/i.test(url.pathname)
			? url.href
			: null;
	} catch {
		return null;
	}
}

function buildLanguageChartPanel(): HTMLElement {
	const panel = node("article", "mini-chart-panel language-chart-panel");
	const heading = node("header", "mini-chart-heading");
	heading.append(node("h4", "", "Language support"), node("p", "", "Implementation status grouped by language"));
	panel.append(heading);
	const frame = node("div", "mini-chart-canvas");
	const canvas = node("canvas");
	canvas.dataset.chart = "bar";
	canvas.setAttribute("role", "img");
	canvas.setAttribute("aria-label", "Language implementation status chart");
	frame.append(canvas);
	panel.append(frame);
	return panel;
}

function createFeatureCharts(card: HTMLElement, feature: PublicFeatureStats): void {
	const languageCanvas = card.querySelector<HTMLCanvasElement>('canvas[data-chart="bar"]');
	if (!languageCanvas)
		return;

	charts.add(createLanguageChart(languageCanvas, feature));
}

function createLanguageChart(canvas: HTMLCanvasElement, feature: PublicFeatureStats): Chart {
	const languages = feature.languageBreakdown.map(item => item.language);
	return new Chart(canvas, {
		type: "bar",
		data: {
			labels: languages,
			datasets: statuses.map(status => ({
				label: status.label,
				data: languages.map(language => feature.languageBreakdown.find(item => item.language === language)?.statusCounts[status.value] ?? 0),
				backgroundColor: status.color,
				borderWidth: 0
			}))
		},
		options: {
			responsive: true,
			maintainAspectRatio: false,
			scales: {
				x: {
					stacked: true,
					ticks: { color: "#b5bac1", maxRotation: 50, minRotation: 50, font: { size: 9 } },
					grid: { color: "rgba(255,255,255,.06)" }
				},
				y: {
					stacked: true,
					beginAtZero: true,
					ticks: { precision: 0, color: "#b5bac1", font: { size: 9 } },
					grid: { color: "rgba(255,255,255,.06)" }
				}
			},
			plugins: {
				legend: {
					position: "bottom",
					labels: { color: "#b5bac1", padding: 10, boxWidth: 9, font: { size: 9 } }
				}
			}
		}
	});
}

function buildFeatureCard(feature: PublicFeatureSummary): HTMLAnchorElement {
	const link = node("a", "feature-card");
	link.href = `/features/${encodeURIComponent(feature.key)}`;
	const head = node("div", "feature-head");
	const copy = node("div", "feature-copy");
	copy.append(node("h3", "", feature.title));
	if (feature.description)
		copy.append(node("p", "feature-description", feature.description));
	head.append(copy);
	link.append(head);
	const metrics = node("div", "feature-insights");
	metrics.append(buildLanguageChartPanel());
	link.append(metrics, node("span", "feature-action", "View library details →"));
	return link;
}

function renderFeatureCards(): void {
	chartObserver?.disconnect();
	for (const chart of charts)
		chart.destroy();
	charts.clear();
	content.replaceChildren();
	const query = state.query.trim().toLocaleLowerCase();
	const features = state.features.filter(feature => {
		const searchable = `${feature.title} ${feature.description ?? ""} ${feature.category ?? ""}`;
		return !query || searchable.toLocaleLowerCase().includes(query);
	});
	for (const feature of features) {
		const card = buildFeatureCard(feature);
		content.append(card);
	}
	if (features.length === 0)
		content.append(node("p", "empty", "No published features match that search."));
	if (typeof IntersectionObserver === "undefined") {
		for (const card of Array.from(content.querySelectorAll<HTMLAnchorElement>(".feature-card"))) {
			const segments = new URL(card.href).pathname.split("/").filter(Boolean);
			const feature = state.statsByKey.get(decodeURIComponent(segments[segments.length - 1] ?? ""));
			if (feature)
				createFeatureCharts(card, feature);
		}
		return;
	}
	chartObserver = new IntersectionObserver(entries => {
		for (const entry of entries) {
			if (!entry.isIntersecting)
				continue;
			const card = entry.target as HTMLAnchorElement;
			const segments = new URL(card.href).pathname.split("/").filter(Boolean);
			const featureKey = decodeURIComponent(segments[segments.length - 1] ?? "");
			const feature = state.statsByKey.get(featureKey);
			if (feature)
				createFeatureCharts(card, feature);
			chartObserver?.unobserve(card);
		}
	}, { rootMargin: "160px" });
	for (const card of Array.from(content.querySelectorAll<HTMLAnchorElement>(".feature-card")))
		chartObserver.observe(card);
}

function buildStatusBadge(statusValue: StatusValue): HTMLElement {
	const status = node("span", "status", formatStatus(statusValue));
	status.dataset.status = statusValue;
	return status;
}

function renderFeatureDetail(feature: PublicFeatureDetails | undefined, loading = false, failed = false): void {
	detailChart?.destroy();
	detailChart = null;
	detailLanguageChart?.destroy();
	detailLanguageChart = null;
	detail.replaceChildren();
	const back = node("a", "back-link", "← All features");
	back.href = "/features";
	detail.append(back);
	if (loading) {
		detail.append(node("p", "loading", "Loading implementation details…"));
		return;
	}
	if (!feature) {
		detail.append(node("h2", "detail-title", "Feature not found"));
		detail.append(node("p", "detail-description", failed ? "The feature details could not be loaded. Please try again later." : "This feature is not part of the public catalogue."));
		return;
	}

	const heading = node("div", "detail-heading");
	const botAvatar = brandAvatar.cloneNode(true) as HTMLImageElement;
	botAvatar.className = "detail-avatar";
	botAvatar.alt = "";
	botAvatar.removeAttribute("id");
	const headingCopy = node("div", "detail-heading-copy");
	headingCopy.append(node("h2", "detail-title", feature.title));
	if (feature.description)
		headingCopy.append(node("p", "detail-description", feature.description));
	const chartsRow = node("div", "detail-charts");
	const languagePanel = buildLanguageChartPanel();
	languagePanel.classList.add("detail-language-panel");
	const languageCanvas = languagePanel.querySelector<HTMLCanvasElement>('canvas[data-chart="bar"]');
	const featureStats = state.statsByKey.get(feature.key);
	if (languageCanvas && featureStats)
		detailLanguageChart = createLanguageChart(languageCanvas, featureStats);
	const chartPanel = node("aside", "detail-status-panel");
	const chartHeading = node("header", "mini-chart-heading");
	chartHeading.append(node("h3", "", "Implementation status"), node("p", "", "Progress across tracked libraries"));
	chartPanel.append(chartHeading);
	const chartFrame = node("div", "detail-status-chart");
	const canvas = node("canvas");
	canvas.setAttribute("role", "img");
	canvas.setAttribute("aria-label", "Implementation status breakdown");
	chartFrame.append(canvas);
	chartPanel.append(chartFrame);
	heading.append(botAvatar, headingCopy);
	detail.append(heading);
	const referenceLinks = node("nav", "feature-reference-links");
	for (const reference of feature.references ?? []) {
		const url = reference.kind === "Announcement"
			? safeDiscordAnnouncementUrl(reference.url)
			: reference.kind === "GremlinDocumentationCommit"
				? safeCommitUrl(reference.url)
				: reference.kind === "DocumentationPullRequest"
					? safePullRequestUrl(reference.url)
					: null;
		if (!url) continue;
		const path = new URL(url).pathname.split("/").filter(Boolean);
		const label = reference.kind === "Announcement"
			? "Discord announcement"
			: reference.kind === "DocumentationPullRequest"
				? `Documentation PR #${path.at(-1)}`
				: `Gremlin docs @${path.at(-1)!.slice(0, 7)}`;
		const link = node("a", "reference-button", label);
		link.href = url;
		link.target = "_blank";
		link.rel = "noopener noreferrer";
		referenceLinks.append(link);
	}
	if (referenceLinks.childElementCount > 0)
		detail.append(referenceLinks);
	const mediaGallery = node("div", "feature-media-gallery");
	for (const media of feature.media ?? []) {
		const url = safeFeatureMediaUrl(media.url);
		if (!url) continue;
		const figure = node("figure", "feature-media-card");
		if (media.contentType.startsWith("video/")) {
			const video = node("video");
			video.src = url;
			video.controls = true;
			video.preload = "metadata";
			video.setAttribute("aria-label", media.description);
			figure.append(video);
		} else if (media.contentType.startsWith("image/")) {
			const image = node("img");
			image.src = url;
			image.alt = media.description;
			image.loading = "lazy";
			figure.append(image);
		} else {
			continue;
		}
		figure.append(node("figcaption", "", media.description));
		mediaGallery.append(figure);
	}
	if (mediaGallery.childElementCount > 0)
		detail.append(mediaGallery);
	chartsRow.append(languagePanel, chartPanel);
	detail.append(chartsRow);

	const scroll = node("div", "table-scroll detail-table-scroll");
	const table = node("table", "library-table");
	const thead = node("thead");
	const header = node("tr");
	for (const label of ["Library", "Language", "Status", "Version", "PR / Commit"])
		header.append(node("th", "", label));
	thead.append(header);
	const tbody = node("tbody");
	for (const library of feature.libraries) {
		const row = node("tr");
		const nameCell = node("td", "library-name");
		const repositoryUrl = safeRepositoryUrl(library.repositoryUrl);
		if (repositoryUrl) {
			const repositoryLink = node("a", "repository-link", library.name);
			repositoryLink.href = repositoryUrl;
			repositoryLink.target = "_blank";
			repositoryLink.rel = "noopener noreferrer";
			nameCell.append(repositoryLink);
		} else {
			nameCell.textContent = library.name;
		}
		row.append(nameCell);
		row.append(node("td", "language", library.language));
		const statusCell = node("td");
		statusCell.append(buildStatusBadge(library.status));
		row.append(statusCell, node("td", "version", library.version || "—"));
		const referenceCell = node("td");
		const referenceLinks = node("div", "implementation-references");
		const pullRequest = library.pullRequest;
		if (pullRequest) {
			const url = safePullRequestUrl(pullRequest.url);
			if (url && Number.isInteger(pullRequest.number) && pullRequest.number > 0) {
				const pullRequestLink = node("a", "reference-button", `PR #${pullRequest.number}`);
				pullRequestLink.href = url;
				pullRequestLink.target = "_blank";
				pullRequestLink.rel = "noopener noreferrer";
				referenceLinks.append(pullRequestLink);
			}
		}
		const commitUrl = safeCommitUrl(library.commitUrl);
		if (commitUrl) {
			const commitHash = new URL(commitUrl).pathname.split("/").filter(Boolean).at(-1)!;
			const commitLink = node("a", "reference-button", `Commit ${commitHash.slice(0, 7)}`);
			commitLink.href = commitUrl;
			commitLink.target = "_blank";
			commitLink.rel = "noopener noreferrer";
			referenceLinks.append(commitLink);
		}
		if (referenceLinks.childElementCount > 0)
			referenceCell.append(referenceLinks);
		else
			referenceCell.textContent = "—";
		row.append(referenceCell);
		tbody.append(row);
	}
	table.append(thead, tbody);
	scroll.append(table);
	detail.append(scroll);

	const statusCounts = statuses.map(status => ({
		status,
		count: feature.libraries.filter(library => library.status === status.value).length
	})).filter(item => item.count > 0);
	detailChart = new Chart(canvas, {
		type: "doughnut",
		data: {
			labels: statusCounts.map(item => item.status.label),
			datasets: [{
				data: statusCounts.map(item => item.count),
				backgroundColor: statusCounts.map(item => item.status.color),
				borderWidth: 0
			}]
		},
		options: {
			responsive: true,
			maintainAspectRatio: false,
			plugins: {
				legend: {
					position: "bottom",
					labels: { color: "#b5bac1", padding: 14, boxWidth: 10, font: { size: 10 } }
				}
			}
		}
	});
}

function loadFeatureDetails(key: string): void {
	if (state.detailsByKey.has(key) || state.loadingDetailKey === key)
		return;
	state.loadingDetailKey = key;
	renderPage();
	fetch(`/public/api/features/${encodeURIComponent(key)}`, { headers: { Accept: "application/json" }, cache: "no-store" })
		.then((response: Response) => {
			if (!response.ok)
				throw new Error("Feature details could not be loaded.");
			return response.json() as Promise<PublicFeatureDetails>;
		})
		.then((feature: PublicFeatureDetails) => state.detailsByKey.set(key, feature))
		.catch(() => { state.detailsByKey.set(key, null); })
		.finally(() => {
			state.loadingDetailKey = null;
			renderPage();
		});
}

function renderPage(): void {
	const pathSegments = window.location.pathname.split("/").filter(Boolean);
	const requestedKey = pathSegments.length === 2 && pathSegments[0] === "features"
		? decodeURIComponent(pathSegments[1])
		: null;
	const feature = requestedKey ? state.detailsByKey.get(requestedKey) ?? undefined : undefined;
	const isDetail = requestedKey !== null;
	intro.hidden = isDetail;
	overview.hidden = isDetail;
	detail.hidden = !isDetail;
	if (isDetail) {
		const knownFeature = state.features.find(item => item.key === requestedKey);
		if (knownFeature && !state.detailsByKey.has(requestedKey))
			loadFeatureDetails(requestedKey);
		renderFeatureDetail(feature ?? undefined, state.loadingDetailKey === requestedKey || (!!knownFeature && !state.detailsByKey.has(requestedKey)), state.detailsByKey.has(requestedKey) && !feature);
		document.title = knownFeature ? `${knownFeature.title} · Discord Library Development Tracking` : "Feature not found · Discord Library Development Tracking";
	} else {
		document.title = "Discord Library Development Tracking";
		renderFeatureCards();
	}
}

search.addEventListener("input", () => {
	state.query = search.value;
	renderFeatureCards();
});

	Promise.all([
		fetch("/public/api/summary", { headers: { Accept: "application/json" }, cache: "no-store" }),
		fetch("/public/api/stats", { headers: { Accept: "application/json" }, cache: "no-store" })
	])
		.then(async ([summaryResponse, statsResponse]) => {
			if (!summaryResponse.ok || !statsResponse.ok)
				throw new Error("The public catalogue could not be loaded.");
			return [await summaryResponse.json() as PublicSummaryResponse, await statsResponse.json() as PublicFeatureStats[]] as const;
		})
		.then(([summary, stats]) => {
			state.features = summary.features;
			state.statsByKey = new Map(stats.map(item => [item.key, item]));
			requiredElement<HTMLElement>("#feature-count").textContent = String(summary.featureCount);
			requiredElement<HTMLElement>("#tracked-library-count").textContent = String(summary.libraryCount);
			requiredElement<HTMLElement>("#implementation-count").textContent = String(summary.implementationCount);
			renderPage();
		})
	.catch(() => {
		content.replaceChildren(node("p", "error", "The catalogue is temporarily unavailable. Please try again in a moment."));
	});

fetch("/public/api/branding", { headers: { Accept: "application/json" }, cache: "no-store" })
	.then(async response => response.ok ? await response.json() as { avatarUrl: string | null } : null)
	.then(branding => {
		if (!branding?.avatarUrl)
			return;

		const avatarUrl = new URL(branding.avatarUrl);
		if (avatarUrl.protocol === "https:" && avatarUrl.hostname === "cdn.discordapp.com")
			brandAvatar.src = avatarUrl.href;
	})
	.catch(() => undefined);
