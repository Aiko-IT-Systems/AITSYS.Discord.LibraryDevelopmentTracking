import { execFile } from "node:child_process";
import { timingSafeEqual } from "node:crypto";
import { mkdtemp, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { promisify } from "node:util";
import { createDocsReader, gitShaPattern, publishedDocsRef } from "./docs-repository.mjs";

const exec = promisify(execFile);
const repo = resolve(process.env.TRACKER_DOCS_REPO || fileURLToPath(new URL("../../../discord-api-docs", import.meta.url)));
const importer = fileURLToPath(new URL("./import-tracker-docs.mjs", import.meta.url));
const reader = createDocsReader(repo, { ref: publishedDocsRef, publishedOnly: true });
const host = process.env.TRACKER_DOCS_HOST || "127.0.0.1";
const secret = process.env.TRACKER_DOCS_SECRET;
const expectedAuthorization = Buffer.from("Bearer " + secret);
const limit = 16 * 1024 * 1024;
if (!secret || secret.length < 24) throw new Error("Set TRACKER_DOCS_SECRET to at least 24 characters.");
let importing = false;

createServer(async (req, res) => {
	const send = (status, data) => {
		res.writeHead(status, { "Content-Type": "application/json", "Cache-Control": "no-store", "X-Content-Type-Options": "nosniff" });
		res.end(JSON.stringify(data));
	};
	const authorization = Buffer.from(req.headers.authorization ?? "");
	if (authorization.length !== expectedAuthorization.length || !timingSafeEqual(authorization, expectedAuthorization)) {
		return send(403, { message: "Docs access denied." });
	}
	const url = new URL(req.url, "http://localhost");
	try {
		if (req.method === "GET" && url.pathname === "/docs") return send(200, await reader.readBundle());
		if (req.method === "GET" && url.pathname === "/change") {
			const sha = url.searchParams.get("sha");
			if (!sha || !/^[0-9a-f]{7,40}$/i.test(sha)) return send(400, { message: "Enter a valid commit SHA." });
			const head = url.searchParams.get("head") ?? undefined;
			if (head !== undefined && !gitShaPattern.test(head)) return send(400, { message: "Invalid Docs revision." });
			return send(200, await reader.readChange(sha, head));
		}
		if (req.method === "GET" && url.pathname === "/history") {
			const shas = [...new Set(url.searchParams.getAll("sha"))];
			if (shas.length > 100 || shas.some((sha) => !/^[0-9a-f]{7,40}$/i.test(sha))) return send(400, { message: "Invalid tracker SHA list." });
			return send(200, await reader.readHistory(shas));
		}
		if (req.method !== "POST" || url.pathname !== "/upload") return send(404, { message: "Docs endpoint not found." });
		const length = Number(req.headers["content-length"]);
		if (!Number.isSafeInteger(length) || length < 1 || length > limit) return send(413, { message: "Choose a bundle up to 16 MiB." });
		if (importing) return send(409, { message: "Another bundle is being validated. Try again shortly." });
		importing = true;
		let directory;
		try {
			const chunks = [];
			let received = 0;
			for await (const chunk of req) {
				received += chunk.length;
				if (received > limit) return send(413, { message: "Bundle is larger than 16 MiB." });
				chunks.push(chunk);
			}
			if (received !== length) return send(400, { message: "The upload did not finish." });
			directory = await mkdtemp(join(tmpdir(), "tracker-docs-import-"));
			const file = join(directory, "upload.bundle");
			await writeFile(file, Buffer.concat(chunks));
			try {
				await exec(process.execPath, [importer, "--repo", repo, file], { timeout: 120_000, maxBuffer: 128 * 1024 });
			} catch (error) {
				console.error("Bundle rejected:", error.stderr?.trim() || error.message);
				return send(422, { message: "Bundle rejected. Check that it contains one branch, its base is on the server, and all Docs pages render." });
			}
			return send(200, { tip: (await reader.readHistory([])).tip });
		} finally {
			importing = false;
			if (directory) await rm(directory, { recursive: true, force: true }).catch(console.error);
		}
	} catch (error) {
		if (error.code === 128) return send(404, { message: "This revision is not available in the published docs history." });
		console.error(error.message);
		return send(503, { message: "The Docs repository is unavailable." });
	}
}).listen(Number(process.env.TRACKER_DOCS_PORT || 6978), host);
