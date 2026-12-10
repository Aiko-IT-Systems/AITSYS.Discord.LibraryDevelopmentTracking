import { existsSync } from "node:fs";
import { resolve } from "node:path";
import { pathToFileURL } from "node:url";
import { createDocsReader, gitShaPattern, publishedDocsRef } from "./docs-repository.mjs";

const shaPattern = /^[0-9a-f]{7,40}$/i;
const localAddresses = new Set(["127.0.0.1", "::1", "::ffff:127.0.0.1"]);
const localHost = /^(?:localhost|127\.0\.0\.1|\[::1\])(?::5173)?$/i;

export function docsPreviewPlugin() {
	const repo = resolve(process.env.TRACKER_DOCS_PREVIEW_REPO || "../../discord-api-docs");
	const ref = process.env.TRACKER_DOCS_PREVIEW_REF || publishedDocsRef;
	const enabled = existsSync(resolve(repo, ".git")) || existsSync(resolve(repo, "objects"));
	const { readBundle, readChange } = createDocsReader(repo, {
		ref, publishedOnly: !existsSync(resolve(repo, ".git")), rendererUrl: pathToFileURL(resolve("scripts/docs-preview-render.mjs")).href,
	});

	return {
		name: "tracker-local-docs-preview",
		apply: "serve",
		config: () => ({ define: { __LOCAL_DOCS_PREVIEW__: JSON.stringify(enabled) } }),
		configureServer(server) {
			if (!enabled) return;
			server.middlewares.use("/__local-docs-preview", async (req, res) => {
				function reply(status, body) {
					res.writeHead(status, { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store", "X-Content-Type-Options": "nosniff" });
					res.end(JSON.stringify(body));
				}
				const host = req.headers.host ?? req.headers[":authority"] ?? "";
				if (req.method !== "GET" || !localAddresses.has(req.socket.remoteAddress)
					|| !localHost.test(host) || req.headers["x-tracker-docs-preview"] !== "1"
					|| (req.headers.origin && req.headers.origin !== "https://" + host)
					|| (req.headers["sec-fetch-site"] && req.headers["sec-fetch-site"] !== "same-origin")) {
					reply(404, { error: "Local docs preview unavailable." });
					return;
				}
				const url = new URL(req.url ?? "/", "http://localhost");
				try {
					if (url.pathname === "/") {
						reply(200, await readBundle());
					} else if (url.pathname === "/change") {
						const sha = url.searchParams.get("sha");
						const head = url.searchParams.get("head") ?? undefined;
						if (!sha || !shaPattern.test(sha)) reply(400, { error: "The linked Gremlin commit SHA is invalid." });
						else if (head !== undefined && !gitShaPattern.test(head)) reply(400, { error: "Invalid Docs revision." });
						else {
							try { reply(200, await readChange(sha, head)); }
							catch (error) {
								if (error.code === 128) reply(404, { error: "This commit is not available in the local docs checkout." });
								else throw error;
							}
						}
					} else reply(404, { error: "Unknown preview resource." });
				} catch (error) {
					server.config.logger.error("[docs-preview] " + error.message);
					reply(500, { error: "Could not render the local docs checkout. See the Vite log for details." });
				}
			});
		},
	};
}
