import assert from "node:assert/strict";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createDocsCollections } from "./docs-collections.mjs";

const root = await mkdtemp(join(tmpdir(), "tracker-docs-test-"));
try {
	const ts = ["import type { Foo } from 'example';", "const value: Foo<string> = '<value>';"];
	const source = [
		"---", "title: Introduction", "sidebarTitle: Intro", "---", "",
		"Read the [guide](/partners/test/getting-started#setup), then [the SDK](/developers/sdk).",
		"", '<img src="/images/partners/diagram.webp" alt="Example diagram" style={{width: "80%"}} />',
		"", "![Optional](//outside.example/other.webp)", "",
		"<iframe src=\"https://outside.example\" />",
		"", "```typescript", ...ts, "```", "", "```ts", ...ts, "```"
	].join("\n");
	const input = {
		name: "Sample A",
		pages: [{ slug: "overview", source }, { slug: "getting-started", source: "## Setup\n\nA unique text." }],
		images: [{ name: "diagram.webp", bytes: Buffer.from("sample bytes").toString("base64") }]
	};
	const a = await createDocsCollections(root).save(input);
	const b = await createDocsCollections(root).save({ ...input, name: "Sample B", pages: [{ slug: "overview", source: "A different page." }], images: [] });
	const restored = createDocsCollections(root);
	const normalize = (id) => id.replaceAll("-", "");
	const bundleA = await restored.read(normalize(a.id));
	const bundleB = await restored.read(normalize(b.id));
	const html = bundleA.pages[0].html;
	assert.match(html, /<p[^>]*>Read the <a href="\?docsPage=getting-started#setup">guide<\/a>, then <a href="https:\/\/docs\.discord\.com\/developers\/sdk"[^>]+>the SDK<\/a>\.<\/p>/);
	assert.match(html, /<img[^>]+alt="Example diagram"/);
	assert.doesNotMatch(html, /outside\.example|<iframe/);
	assert.equal((html.match(/<figcaption><span>TypeScript<\/span>/g) ?? []).length, 2);
	assert.equal((html.match(/class="hljs-keyword">import<\/span>/g) ?? []).length, 2);
	assert.match(html, /Foo<\/span>&lt;/);
	assert.match(html, /&lt;value&gt;/);
	assert.doesNotMatch(html, /<value>/);
	assert.doesNotMatch(bundleB.pages[0].html, /Read the/);
	assert.equal(bundleA.pages[0].navigationTitle, "Intro");
	assert.equal((await restored.asset(normalize(a.id), "diagram.webp")).type, "image/webp");
	assert.equal(await restored.asset(normalize(b.id), "diagram.webp"), null);
	assert.equal((await restored.list()).length, 2);
	console.log("Collection persistence, page identity, inline links and private image lookup passed.");
	const id = normalize(a.id);
	const replacement = { ...input, name: "Sample A updated", pages: [{ slug: "overview", source: "# Updated collection" }], images: [] };
	await assert.rejects(restored.save({ ...replacement, pages: [] }, id), TypeError);
	assert.deepEqual(await restored.metadata(id), a);
	const write = restored.save(replacement, id);
	await assert.rejects(restored.remove(id), { code: "COLLECTION_BUSY" });
	const updated = await write;
	assert.equal(updated.id, a.id);
	assert.equal(updated.createdAt, a.createdAt);
	assert.equal(updated.pages, 1);
	assert.equal(updated.images, 0);
	const reopened = createDocsCollections(root);
	const secondBundle = await reopened.read(id);
	assert.notEqual(secondBundle.head, bundleA.head);
	assert.equal(secondBundle.collection, replacement.name);
	assert.match(secondBundle.pages[0].html, /Updated collection/);
	assert.equal(await reopened.asset(id, "diagram.webp"), null);
	assert.equal(await reopened.remove(id), true);
	assert.equal(await reopened.read(id), null);
	assert.equal(await reopened.asset(id, "diagram.webp"), null);
	assert.equal(await reopened.remove(id), false);
	assert.equal(await reopened.save(replacement, id), null);
	assert.deepEqual(await reopened.list(), [b]);
	console.log("Collection replacement, invalid update preservation, writes in flight, and deletion passed.");
} finally {
	await rm(root, { force: true, recursive: true });
}
