import { execFile, spawnSync } from "node:child_process";
import { realpath } from "node:fs/promises";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { promisify } from "node:util";
import { createDocsReader, docsArchivePrefix, docsImportPrefix, gitShaPattern, publishedDocsRef } from "./docs-repository.mjs";

const exec = promisify(execFile);

async function main() {
	const args = process.argv.slice(2);
	const repository = args[0] === "--repo" ? args.splice(0, 2)[1] : fileURLToPath(new URL("../../../discord-api-docs", import.meta.url));
	const [source, sourceRef] = args;
	if (!repository || !source || (source === "--ref" ? !sourceRef?.startsWith("refs/") : sourceRef)) {
		throw new Error("Usage: node scripts/import-tracker-docs.mjs [--repo <bare-repo>] <bundle-file> | [--repo <bare-repo>] --ref <staged-git-ref>");
	}
	const repo = await realpath(repository);
	const git = async (...args) => (await exec("git", [
		"--no-replace-objects", "-c", "safe.directory=" + repo, "-c", "gc.auto=0",
		"-c", "fetch.fsckObjects=true", ...args,
	], { cwd: repo, timeout: 120_000, maxBuffer: 4 * 1024 * 1024 })).stdout.trim();
	if (await git("rev-parse", "--is-bare-repository") !== "true") throw new Error("The target must be a dedicated bare repo.");
	const current = await git("for-each-ref", "--format=%(objectname)", publishedDocsRef);
	let tip;
	if (source === "--ref") {
		await git("check-ref-format", sourceRef);
		tip = await git("rev-parse", "--verify", sourceRef + "^{commit}");
	} else {
		const bundle = resolve(source);
		const heads = (await git("bundle", "list-heads", bundle)).split("\n");
		const [candidate, branch] = heads[0].trim().split(/\s+/);
		if (heads.length !== 1 || !gitShaPattern.test(candidate) || !branch?.startsWith("refs/heads/")) {
			throw new Error("Expected a bundle advertising exactly one branch.");
		}
		await git("bundle", "verify", bundle);
		await git("bundle", "unbundle", bundle);
		tip = candidate;
	}
	if (await git("cat-file", "-t", tip) !== "commit") throw new Error("Docs tip must be a commit.");
	if (tip === current) {
		console.log("Already published:", tip);
		return;
	}

	// Render the candidate before letting any reader see the new tip.
	const { pages } = await createDocsReader(repo, { ref: tip }).readBundle();
	let archive = "";
	if (current) {
		try {
			await git("merge-base", "--is-ancestor", current, tip);
		} catch (error) {
			if (error.code !== 1) throw error;
			archive = "update " + docsArchivePrefix + "/" + current + " " + current + "\n";
			console.log("Branch was rewritten. Existing tracker patches stay pinned to their old SHAs.");
		}
	}
		const stamp = new Date().toISOString().replaceAll(/[^0-9]/g, "");
	const update = "update " + publishedDocsRef + " " + tip + " " + (current || "0".repeat(tip.length)) + "\n";
	const history = "create " + docsImportPrefix + "/" + stamp + "-" + tip + " " + tip + "\n";
	const transaction = spawnSync("git", ["-c", "safe.directory=" + repo, "update-ref", "--stdin"], {
		cwd: repo, input: archive + update + history, encoding: "utf8", timeout: 10_000,
	});
	if (transaction.status !== 0) throw transaction.error ?? new Error(transaction.stderr.trim());
	console.log("Published:", tip, "(" + pages.length + " pages validated)");
}

main().catch((error) => {
	console.error(error.stderr?.trim() || error.message);
	process.exitCode = 1;
});
