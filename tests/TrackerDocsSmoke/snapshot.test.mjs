import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { mkdir, mkdtemp, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { dirname, join, relative, resolve } from "node:path";
import { test } from "node:test";

import { createDocsReader, docsArchivePrefix, publishedDocsRef } from "../../src/scripts/docs-repository.mjs";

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
		git("update-ref", docsArchivePrefix + "/" + replacement, replacement);
		git("update-ref", publishedDocsRef, initial);
		assert.deepEqual(await reader.readChange(feature, open.head), original);
	} finally {
		await rm(repo, { recursive: true, force: true });
	}
});
