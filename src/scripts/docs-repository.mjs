import { execFile } from "node:child_process";
import { promisify } from "node:util";

const exec = promisify(execFile);
const allowedPages = [
	"developers/components/overview",
	"developers/components/reference",
	"developers/components/using-message-components",
	"developers/components/using-modal-components",
	"developers/interactions/application-commands",
	"developers/interactions/overview",
	"developers/interactions/receiving-and-responding",
];
const pages = new Set(allowedPages);
const paths = allowedPages.map((page) => page + ".mdx");
const shaPattern = /^[0-9a-f]{7,40}$/i;

// Translate unchanged source lines to their positions at HEAD. If a later edit
// replaced one, leave it in Changes instead of marking unrelated rendered text.
function findRenderedChanges(blocks, addedLines, laterDiff, readTableCells) {
	const edits = Array.from(laterDiff.matchAll(/^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@/gm), ([, oldStart, oldCount, , newCount]) =>
		({ start: Number(oldStart), removed: Number(oldCount ?? 1), added: Number(newCount ?? 1) }));
	const highlights = new Map();
	const oldRowsByGroup = new Map();
	for (const { sourceLine, hunkIndex, text, removedRows } of addedLines) {
		let shift = 0;
		let removed = false;
		for (const edit of edits) {
			if (sourceLine < edit.start || (!edit.removed && sourceLine === edit.start)) break;
			if (sourceLine < edit.start + edit.removed) { removed = true; break; }
			shift += edit.added - edit.removed;
		}
		if (removed) continue;
		const line = sourceLine + shift;
		const block = blocks.filter((item) => line >= item.start && line <= item.end)
			.sort((left, right) => (left.end - left.start) - (right.end - right.start))[0];
		if (!block) continue;
		const highlight = highlights.get(block.id) ?? { id: block.id, hunkIndex, lines: [] };
		if (block.kind === "tableRow" && removedRows.length) {
			const row = readTableCells(text);
			if (row?.[0]) {
				if (!oldRowsByGroup.has(removedRows))
					oldRowsByGroup.set(removedRows, removedRows.map(readTableCells).filter(Boolean));
				const oldRows = oldRowsByGroup.get(removedRows);
				const matches = oldRows.filter((old) => old[0] === row[0]);
				const same = (old) => old.length === row.length && row.every((cell, index) => cell === old[index]);
				// Column alignment rewrites otherwise identical Markdown rows.
				const identical = matches.find(same);
				if (identical) {
					oldRows.splice(oldRows.indexOf(identical), 1);
					continue;
				}
				if (matches.length === 1 && matches[0].length === row.length) {
					highlight.cells = row.flatMap((cell, index) => cell !== matches[0][index] ? [index] : []);
					oldRows.splice(oldRows.indexOf(matches[0]), 1);
				}
			}
		}
		if (block.kind === "code" && line > block.start && line < block.end) highlight.lines.push(line);
		highlights.set(block.id, highlight);
	}
	return [...highlights.values()].sort((left, right) => left.id - right.id);
}

function changedSourceLines(hunks) {
	const added = [];
	for (const [hunkIndex, { lines }] of hunks.entries()) {
		let removedRows = [];
		for (const line of lines) {
			if (line.kind === "context") removedRows = [];
			else if (line.kind === "remove") removedRows.push(line.text.slice(1));
			else if (line.kind === "add")
				added.push({ sourceLine: line.newLine, hunkIndex, text: line.text.slice(1), removedRows });
		}
	}
	return added;
}

export const publishedDocsRef = "refs/heads/cap/feature-stack";
export const docsImportPrefix = "refs/tracker-docs/imports";
export const docsArchivePrefix = "refs/tracker-docs/archive";
export const gitShaPattern = /^(?:[0-9a-f]{40}|[0-9a-f]{64})$/i;

export function createDocsReader(repo, { ref = "HEAD", publishedOnly = false, rendererUrl = new URL("./docs-preview-render.mjs", import.meta.url).href } = {}) {
	const git = async (...args) => (await exec("git", [
		"--no-replace-objects", "--no-pager", "-c", "core.quotepath=false",
		"-c", "safe.directory=" + repo, ...args,
	], { cwd: repo, maxBuffer: 4 * 1024 * 1024, timeout: 10_000, windowsHide: true })).stdout;
	let renderer;
	const getRenderer = () => renderer ??= import(rendererUrl);

	let cachedHead;
	let cachedBundle;
	async function readBundle(snapshotHead) {
		const head = snapshotHead ?? (await git("rev-parse", "--verify", ref + "^{commit}")).trim();
		if (head === cachedHead && cachedBundle) return cachedBundle;
		const [branch, ...sources] = await Promise.all([
			git("rev-parse", "--abbrev-ref", ref),
			...paths.map((path) => git("show", head + ":" + path)),
		]);
		const { renderPreviewPage } = await getRenderer();
		const result = {
			head, branch: branch.trim(),
			pages: sources.map((source, i) => ({ slug: allowedPages[i], ...renderPreviewPage(source, allowedPages[i], pages) })),
		};
		cachedHead = head;
		cachedBundle = result;
		return result;
	}

	async function requirePublished(sha) {
		if (!publishedOnly) return;
		const refs = await git("for-each-ref", "--contains=" + sha, "--format=%(refname)", ref, docsArchivePrefix);
		if (!refs.trim()) throw Object.assign(new Error("Commit is not in published docs history."), { code: 128 });
	}

	async function readChange(commitRef, snapshotHead) {
		if (!(shaPattern.test(commitRef) || gitShaPattern.test(commitRef))) throw new Error("Invalid docs commit SHA.");
		const sha = (await git("rev-parse", "--verify", commitRef + "^{commit}")).trim();
		await requirePublished(sha);
		if (snapshotHead !== undefined) {
			if (!gitShaPattern.test(snapshotHead)) throw new Error("Invalid Docs revision.");
			snapshotHead = snapshotHead.toLowerCase();
			if ((await git("cat-file", "-t", snapshotHead)).trim() !== "commit")
				throw Object.assign(new Error("Docs revision is not a commit."), { code: 128 });
			await requirePublished(snapshotHead);
		}
		const title = (await git("show", "-s", "--format=%s", sha)).trim();
		const patch = await git("show", "--format=", "--no-ext-diff", "--no-textconv", "--no-renames", "--no-color", "--first-parent", "--diff-merges=first-parent", "-U3", sha, "--", ...paths);
		const files = [];
		let file;
		let hunk;
		let oldLine;
		let newLine;
		for (const line of patch.replace(/\r\n/g, "\n").replace(/\n$/, "").split("\n")) {
			if (line.startsWith("diff --git ")) {
				file = { path: line.split(" b/").at(-1), hunks: [] };
				files.push(file);
				hunk = undefined;
				continue;
			}
			const range = line.match(/^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@/);
			if (file && range) {
				oldLine = Number(range[1]);
				newLine = Number(range[2]);
				hunk = { label: line, lines: [] };
				file.hunks.push(hunk);
				continue;
			}
			if (!hunk) continue;
			if (line.startsWith("+")) hunk.lines.push({ kind: "add", text: line, newLine: newLine++ });
			else if (line.startsWith("-")) hunk.lines.push({ kind: "remove", text: line, oldLine: oldLine++ });
			else if (line.startsWith(" ")) hunk.lines.push({ kind: "context", text: line, oldLine: oldLine++, newLine: newLine++ });
			else if (line.startsWith("\\")) hunk.lines.push({ kind: "meta", text: line });
		}

		const bundle = await readBundle(snapshotHead);
		const { readTableCells } = await getRenderer();
		for (const file of files) {
			const current = bundle.pages.find((page) => page.slug + ".mdx" === file.path);
			if (!current) continue;
			const addedLines = changedSourceLines(file.hunks);
			if (!addedLines.length) continue;
			const laterDiff = sha === bundle.head ? "" : await git("diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--no-color", "-U0", sha, bundle.head, "--", file.path);
			file.highlights = findRenderedChanges(current.blocks, addedLines, laterDiff, readTableCells);
		}
		return { sha, title, head: bundle.head, files };
	}

	async function publishedTip() {
		return (await git("for-each-ref", "--format=%(objectname)", ref)).trim() || null;
	}

	async function resolveCommit(sha) {
		if (!shaPattern.test(sha)) return null;
		try {
			return (await git("rev-parse", "--verify", sha + "^{commit}")).trim();
		} catch (error) {
			if (error.code !== 128) throw error;
			return null;
		}
	}

	let cachedPolicyKey;
	let cachedPolicy;
	async function readerPolicy(enabled, disabled) {
		const tip = await publishedTip();
		const key = JSON.stringify([tip, enabled, disabled]);
		if (key === cachedPolicyKey && cachedPolicy) return cachedPolicy;
		const policy = calculateReaderPolicy(tip, enabled, disabled);
		cachedPolicyKey = key;
		cachedPolicy = policy;
		try { return await policy; }
		catch (error) {
			if (cachedPolicy === policy) cachedPolicy = undefined;
			throw error;
		}
	}

	async function calculateReaderPolicy(tip, enabled, disabled) {
		const policy = { head: null, blocked: [], stale: [], visible: new Set() };
		if (!tip) return policy;

		const refs = new Map();
		for (const sha of new Set([...enabled, ...disabled])) refs.set(sha, await resolveCommit(sha));
		const disabledCommits = new Set(disabled.map((sha) => refs.get(sha)).filter(Boolean));
		const history = (await git("rev-list", "--topo-order", "--parents", tip)).trim().split(/\r?\n/);
		const blocked = new Map();
		// Git lists children before parents. Walk backwards so merges inherit a
		// disabled ancestor even when it came in through a non-first parent.
		for (const line of history.reverse()) {
			const [sha, ...parents] = line.split(" ");
			blocked.set(sha, disabledCommits.has(sha) || parents.some((parent) => blocked.get(parent)));
		}
		// A previously imported disabled commit may have been rewritten. Hold
		// the reader view until its tracker is relinked, rather than guess.
		for (const sha of disabled) {
			const commit = refs.get(sha);
			if (commit && !blocked.has(commit)) {
				const archived = await git("for-each-ref", "--contains=" + commit, "--count=1", "--format=%(refname)", docsArchivePrefix);
				if (archived.trim()) policy.stale.push(sha);
			}
		}
		const candidates = new Set();
		for (const sha of enabled) {
			const commit = refs.get(sha);
			if (blocked.get(commit) === true) policy.blocked.push(sha);
			else if (blocked.has(commit)) candidates.add(commit);
		}
		if (policy.stale.length) return policy;
		policy.head = history.reverse().map((line) => line.split(" ", 1)[0]).find((sha) => candidates.has(sha)) ?? null;
		if (policy.head)
			for (const sha of (await git("rev-list", policy.head)).trim().split(/\r?\n/))
				if (candidates.has(sha)) policy.visible.add(sha);
		return policy;
	}

	async function readReaderChange(commitRef, snapshotHead, policy) {
		const sha = await resolveCommit(commitRef);
		if (!policy.head || !policy.visible.has(sha)) return null;
		const head = snapshotHead ?? policy.head;
		if (!gitShaPattern.test(head)) return null;
		try {
			await git("merge-base", "--is-ancestor", head, policy.head);
			await git("merge-base", "--is-ancestor", sha, head);
		} catch (error) {
			if (error.code === 1 || error.code === 128) return null;
			throw error;
		}
		return readChange(sha, head);
	}

	async function readHistory(shas) {
		const tip = await publishedTip();
		const imports = (await git("for-each-ref", "--sort=-refname", "--count=30", "--format=%(refname:strip=3)%00%(objectname)%00%(authorname)%00%(subject)%00%(authordate:iso-strict)", docsImportPrefix)).trim();
		const format = "%H%x00%an%x00%s%x00%aI";
		const log = tip ? (await git("log", "-n", "50", "--format=" + format, tip, "--", ...paths)).trim() : "";
		const parse = (value) => value ? value.split(/\r?\n/).map((line) => {
			const [sha, author, title, date] = line.split("\0");
			return { sha, author, title, date };
		}) : [];
		const links = {};
		for (const sha of shas) {
			if (!shaPattern.test(sha) || !tip) { links[sha] = "missing"; continue; }
			try {
				const resolved = (await git("rev-parse", "--verify", sha + "^{commit}")).trim();
				const refs = (await git("for-each-ref", "--contains=" + resolved, "--format=%(refname)", ref, docsArchivePrefix)).trim().split(/\r?\n/);
				links[sha] = refs.includes(ref) ? "current" : refs.some((name) => name.startsWith(docsArchivePrefix + "/")) ? "archived" : "missing";
			} catch (error) {
				if (error.code !== 128) throw error;
				links[sha] = "missing";
			}
		}
		return {
			tip, commits: parse(log), links,
			imports: imports ? imports.split(/\r?\n/).map((line) => {
				const [id, sha, author, title, date] = line.split("\0");
				return { id, sha, author, title, date };
			}) : [],
		};
	}

	return { readBundle, readChange, readHistory, readerPolicy, readReaderChange };
}
