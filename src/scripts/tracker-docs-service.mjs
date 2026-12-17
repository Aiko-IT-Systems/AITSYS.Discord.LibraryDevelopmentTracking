import { execFile } from "node:child_process";
import { timingSafeEqual } from "node:crypto";
import { mkdtemp, rm, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { promisify } from "node:util";
import { createDocsCollections } from "./docs-collections.mjs";
import { createDocsReader, gitShaPattern, publishedDocsRef } from "./docs-repository.mjs";

const exec = promisify(execFile);
const repo = resolve(process.env.TRACKER_DOCS_REPO || fileURLToPath(new URL("../../../discord-api-docs", import.meta.url)));
const importer = fileURLToPath(new URL("./import-tracker-docs.mjs", import.meta.url));
const reader = createDocsReader(repo, { ref: publishedDocsRef, publishedOnly: true });
const collections = createDocsCollections(resolve(process.env.TRACKER_DOCS_COLLECTIONS_PATH || "/var/lib/tracker-docs/collections"));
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
		if (req.method === "GET" && url.pathname === "/collections") return send(200, await collections.list());
		const collection = /^\/collections\/([0-9a-f]{32})(?:\/(metadata|assets\/([a-z0-9_.-]+)))?$/.exec(url.pathname);
		const collectionRoot = collection && !collection[2];
		if (req.method === "DELETE" && collectionRoot)
			return await collections.remove(collection[1])
				? send(200, { deleted: true })
				: send(404, { message: "Docs collection not found." });
		const replacing = req.method === "PUT" && collectionRoot;
		if (replacing || req.method === "POST" && url.pathname === "/collections") {
			const data = [];
			let size = 0;
			for await (const chunk of req) {
				size += chunk.length;
				if (size > 32 * 1024 * 1024) return send(413, { message: "Collection is too large." });
				data.push(chunk);
			}
			try {
				const input = JSON.parse(Buffer.concat(data));
				const saved = await collections.save(input, replacing ? collection[1] : undefined);
				return saved ? send(replacing ? 200 : 201, saved) : send(404, { message: "Docs collection not found." });
			} catch (error) {
				if (error instanceof SyntaxError || error instanceof TypeError || !error.code)
					return send(422, { message: "The collection could not be rendered. Check the Markdown and individual files." });
				throw error;
			}
		}
		if (req.method === "GET" && collection) {
			const [, id, kind, name] = collection;
			if (name) {
				const image = await collections.asset(id, name);
				if (!image) return send(404, { message: "Image not found." });
				res.writeHead(200, { "Content-Type": image.type, "Cache-Control": "no-store", "X-Content-Type-Options": "nosniff" });
				return res.end(image.bytes);
			}
			const data = await (kind === "metadata" ? collections.metadata(id) : collections.read(id));
			return data ? send(200, data) : send(404, { message: "Docs collection not found." });
		}
		if (req.method === "POST" && ["/reader/docs", "/reader/change", "/reader/history"].includes(url.pathname)) {
			const data = [];
			let size = 0;
			for await (const chunk of req) {
				size += chunk.length;
				if (size > 256 * 1024) return send(413, { message: "Tracker list is too large." });
				data.push(chunk);
			}
			let input;
			try { input = JSON.parse(Buffer.concat(data)); }
			catch { return send(400, { message: "Invalid tracker policy." }); }
			const validShas = (value) => Array.isArray(value) && value.every((sha) => typeof sha === "string" && /^[0-9a-f]{7,40}$/i.test(sha));
			if (!validShas(input?.enabled) || !validShas(input.disabled)) return send(400, { message: "Invalid tracker policy." });
			const policy = await reader.readerPolicy(input.enabled, input.disabled);
			if (url.pathname === "/reader/history") {
				const shas = [...new Set(url.searchParams.getAll("sha"))];
				if (shas.length > 100 || !validShas(shas)) return send(400, { message: "Invalid tracker SHA list." });
				const history = await reader.readHistory(shas);
				return send(200, { ...history, reader: { head: policy.head, blocked: policy.blocked, stale: policy.stale } });
			}
			if (url.pathname === "/reader/change") {
				const sha = url.searchParams.get("sha");
				const head = url.searchParams.get("head") ?? undefined;
				if (!validShas([sha]) || (head !== undefined && !gitShaPattern.test(head)))
					return send(400, { message: "Invalid Docs revision." });
				const change = await reader.readReaderChange(sha, head, policy);
				return change ? send(200, change) : send(404, { message: "This change is not available in the current Docs revision." });
			}
			return policy.head ? send(200, await reader.readBundle(policy.head))
				: send(404, { message: "No enabled tracker has a Docs revision available to read." });
		}
		if (req.method === "GET" && url.pathname === "/history") return send(200, await reader.readHistory([]));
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
		if (error.code === "COLLECTION_BUSY") return send(409, { message: "This collection is being changed. Try again shortly." });
		if (error.code === 128) return send(404, { message: "This revision is not available in the published docs history." });
		console.error(error.message);
		return send(503, { message: "The Docs repository is unavailable." });
	}
}).listen(Number(process.env.TRACKER_DOCS_PORT || 6978), host);
