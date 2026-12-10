import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { mkdir, mkdtemp, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { dirname, join, relative, resolve } from "node:path";
import { test } from "node:test";

import { createDocsReader, docsArchivePrefix, publishedDocsRef } from "../../src/scripts/docs-repository.mjs";
import { renderPreviewPage } from "../../src/scripts/docs-preview-render.mjs";

test("Docs callouts use type-specific icons and preserve highlightable Markdown", () => {
	const kinds = ["Info", "Tip", "Warning", "Note", "Check", "Danger"];
	const source = kinds.map((kind) => `<${kind}>\n\nRead **this**.\n\n</${kind}>`).join("\n\n");
	const { html, blocks } = renderPreviewPage(source, "reference", new Set());
	const icons = [...html.matchAll(/<aside class="docs-preview-callout" data-kind="(\w+)" role="note" aria-label="(\w+)" data-docs-block="\d+"><svg aria-hidden="true"[^>]+><path fill-rule="evenodd" d="([^"]+)"/g)];
	assert.deepEqual(icons.map(([, kind, label]) => [kind, label]), kinds.map((kind) => [kind.toLowerCase(), kind]));
	assert.equal(new Set(icons.map(([, , , icon]) => icon)).size, kinds.length);
	assert.equal(blocks.filter((entry) => entry.kind === "callout").length, kinds.length);
	assert.equal(html.match(/<p data-docs-block="\d+">Read <strong>this<\/strong>\.<\/p>/g)?.length, kinds.length);
});

test("Docs code stays on its source lines even inside a multiline syntax token", () => {
	const source = [
		'<Accordion title="Example &amp; details" description="Useful context">',
		"",
		"```jsonc",
		"/* first",
		"   second */",
		'{ "label": "<tag>&" }',
		"```",
		"",
		"</Accordion>",
		"",
		"```unrecognized",
		"<tag>&",
		"```",
	].join("\n");
	const { html, blocks } = renderPreviewPage(source, "reference", new Set());
	assert.match(html, /<summary data-docs-block="1"><span>Example &amp; details<small>Useful context<\/small>/);
	assert.match(html, /<figcaption><span>JSONC<\/span><button[^>]+aria-label="Copy code">Copy<\/button>/);
	assert.match(html, /data-docs-line="4"><span class="hljs-comment">\/\* first<\/span><\/span>\n<span data-docs-line="5"><span class="hljs-comment"> {3}second \*\//);
	assert.match(html, /data-docs-line="6">.*hljs-attr.*&lt;tag&gt;&amp;/);
	assert.match(html, /data-docs-line="12">&lt;tag&gt;&amp;<\/span>/);
	assert.deepEqual(blocks.map(({ kind, start }) => [kind, start]), [["accordion-title", 1], ["code", 3], ["code", 11]]);
});

test("Docs highlights stay on their open revision after a bundle update", async () => {
	const scratch = resolve(tmpdir());
	const repo = await mkdtemp(join(scratch, "tracker-docs-snapshot-"));
	assert.match(relative(scratch, repo), /^tracker-docs-snapshot-[^/\\]+$/);
	try {
		const git = (...args) => execFileSync("git", [
			"-c", "user.name=Docs Smoke", "-c", "user.email=docs@example.invalid",
			"-c", "commit.gpgSign=false", ...args,
		], { cwd: repo, encoding: "utf8", windowsHide: true }).trim();
		git("init", "--quiet");
		const page = "developers/components/reference.mdx";
		const paths = [page, ...["overview", "using-message-components", "using-modal-components"].map((name) => "developers/components/" + name + ".mdx"),
			...["application-commands", "overview", "receiving-and-responding"].map((name) => "developers/interactions/" + name + ".mdx")];
		for (const path of paths) {
			await mkdir(dirname(join(repo, path)), { recursive: true });
			await writeFile(join(repo, path), "# Docs\n\nOriginal text.\n");
		}
		git("add", ".");
		git("commit", "--quiet", "-m", "Initial docs");
		const initial = git("rev-parse", "HEAD");
		await writeFile(join(repo, page), "# Docs\n\nFeature text.\n");
		git("commit", "--quiet", "-am", "Describe the feature");
		const feature = git("rev-parse", "HEAD");
		git("update-ref", publishedDocsRef, feature);
		const reader = createDocsReader(repo, { ref: publishedDocsRef, publishedOnly: true });
		const open = await reader.readBundle();
		const original = await reader.readChange(feature, open.head);
		assert.equal(original.head, feature);
		assert.ok(original.files[0].highlights.length);

		await writeFile(join(repo, page), "# Docs\n\nNew paragraph before the feature.\n\nFeature text.\n");
		git("commit", "--quiet", "-am", "Move the feature down");
		const replacement = git("rev-parse", "HEAD");
		await assert.rejects(reader.readChange(feature, replacement), { code: 128 });
		await assert.rejects(reader.readChange(feature, "0".repeat(40)), { code: 128 });
		git("update-ref", publishedDocsRef, replacement);
		assert.deepEqual(await reader.readChange(feature, open.head), original);
		const latest = await reader.readBundle();
		const reopened = await reader.readChange(feature, latest.head);
		assert.equal(reopened.head, replacement);
		assert.notDeepEqual(reopened.files[0].highlights, original.files[0].highlights);

		const disabled = await reader.readerPolicy([feature], [replacement]);
		assert.equal(disabled.head, feature);
		assert.doesNotMatch((await reader.readBundle(disabled.head)).pages[1].html, /New paragraph/);
		assert.equal(await reader.readReaderChange(replacement, undefined, disabled), null);
		assert.equal(await reader.readReaderChange(feature, replacement, disabled), null);
		assert.deepEqual(await reader.readReaderChange(feature.slice(0, 8), feature, disabled), original);
		assert.equal((await reader.readerPolicy([], [replacement])).head, null);
		assert.equal((await reader.readerPolicy([replacement], [])).head, replacement);
		assert.equal((await reader.readerPolicy([replacement], ["0".repeat(40)])).head, replacement);
		const sameCommit = await reader.readerPolicy([replacement], [replacement.slice(0, 8)]);
		assert.equal(sameCommit.head, null);
		assert.deepEqual(sameCommit.blocked, [replacement]);

		const ordered = await reader.readerPolicy([replacement, initial], [feature]);
		assert.equal(ordered.head, initial);
		assert.deepEqual(ordered.blocked, [replacement]);

		git("switch", "--quiet", "--detach", initial);
		git("commit", "--quiet", "--allow-empty", "-m", "Unrelated first parent");
		git("merge", "--quiet", "--no-ff", "-m", "Bring in the disabled feature", replacement);
		const merge = git("rev-parse", "HEAD");
		git("update-ref", publishedDocsRef, merge);
		const merged = await reader.readerPolicy([initial, merge], [replacement]);
		assert.equal(merged.head, initial);
		assert.deepEqual(merged.blocked, [merge]);
		assert.equal(await reader.readReaderChange(merge, undefined, merged), null);
		git("update-ref", docsArchivePrefix + "/" + replacement, replacement);
		git("update-ref", publishedDocsRef, initial);
		assert.deepEqual(await reader.readChange(feature, open.head), original);
		const rewritten = await reader.readerPolicy([initial], [replacement]);
		assert.equal(rewritten.head, null);
		assert.deepEqual(rewritten.stale, [replacement]);

		await writeFile(join(repo, page), "# Docs\n\n| Field | Description |\n| --- | --- |\n| stable | A \\| B |\n| changed | Before |\n");
		git("commit", "--quiet", "-am", "Add field table");
		await writeFile(join(repo, page), "# Docs\n\n| Field   | Description  |\n| ------- | ------------ |\n| stable  | A \\| B      |\n| changed | After        |\n| added   | New field    |\n");
		git("commit", "--quiet", "-am", "Update and align the field table");
		const tableEdit = git("rev-parse", "HEAD");
		git("update-ref", publishedDocsRef, tableEdit);
		const tableBundle = await reader.readBundle();
		const tablePage = tableBundle.pages.find((entry) => entry.slug + ".mdx" === page);
		const tableChange = await reader.readChange(tableEdit, tableEdit);
		assert.match(tablePage.html, /<td data-docs-cell="1">After<\/td>/);
		assert.deepEqual(tableChange.files[0].highlights.map(({ id, cells }) =>
			[tablePage.blocks.find((block) => block.id === id).start, cells]), [[6, [1]], [7, undefined]]);
	} finally {
		await rm(repo, { recursive: true, force: true });
	}
});
