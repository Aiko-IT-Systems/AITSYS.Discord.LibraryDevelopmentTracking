import { randomUUID } from "node:crypto";
import { mkdir, readFile, readdir, rename, rm, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { renderPreviewPage } from "./docs-preview-render.mjs";

const idPattern = /^[0-9a-f]{32}$/;
const assetPattern = /^[a-z0-9][a-z0-9_.-]{0,117}\.(?:webp|png|jpe?g|gif)$/;
const slugPattern = /^[a-z0-9]+(?:-[a-z0-9]+)*$/;
const assetMime = { webp: "image/webp", png: "image/png", jpg: "image/jpeg", jpeg: "image/jpeg", gif: "image/gif" };
const origin = "https://docs.discord.com";
const knownAliases = new Map([["partners/reference/app-channels", "app-channel-reference"]]);

function relativePath(value) {
	if (typeof value !== "string" || !value || /^[a-z][a-z\d+.-]*:|^\/\//i.test(value)) return null;
	try {
		const url = new URL(value, origin + "/");
		return url.origin === origin ? url.pathname : null;
	} catch { return null; }
}

function readPage(source, slug, collection) {
	const document = renderPreviewPage(source, slug, new Set(), collection);
	const sidebar = source.match(/^\uFEFF?---\r?\n([\s\S]*?)\r?\n---(?:\r?\n|$)/)?.[1].match(/^sidebarTitle:\s*(.+)$/m)?.[1];
	return { slug, ...document, navigationTitle: sidebar?.trim().replace(/^["']|["']$/g, "") || document.title };
}

export function createDocsCollections(root) {
	const pendingWrites = new Set();

	async function withWrite(id, write) {
		if (pendingWrites.has(id)) throw Object.assign(new Error("Collection is being changed."), { code: "COLLECTION_BUSY" });
		pendingWrites.add(id);
		try { return await write(); }
		finally { pendingWrites.delete(id); }
	}

	async function readRevision(id) {
		try {
			const revision = await readFile(join(root, id, "current"), "utf8");
			if (!idPattern.test(revision)) throw new Error("Invalid collection revision.");
			return revision;
		} catch (error) {
			if (error.code === "ENOENT") return null;
			throw error;
		}
	}

	async function readCurrent(id, ...path) {
		// Existing uploads live at the root. Replacements publish via an atomic pointer.
		const read = revision => readFile(join(root, id, ...(revision ? ["revision-" + revision] : []), ...path));
		const revision = await readRevision(id);
		try { return await read(revision); }
		catch (error) {
			if (error.code !== "ENOENT") throw error;
			const latest = await readRevision(id);
			if (latest !== revision) {
				try { return await read(latest); }
				catch (retryError) { if (retryError.code !== "ENOENT") throw retryError; }
			}
			return null;
		}
	}
	async function readMetadata(id) {
		if (!idPattern.test(id)) return null;
		const content = await readCurrent(id, "metadata.json");
		return content ? JSON.parse(content) : null;
	}
	return {
		async list() {
			await mkdir(root, { recursive: true, mode: 0o700 });
			const dirs = (await readdir(root, { withFileTypes: true })).filter(entry => entry.isDirectory() && idPattern.test(entry.name));
			return (await Promise.all(dirs.map(({ name }) => readMetadata(name)))).filter(Boolean)
				.sort((a, b) => a.name.localeCompare(b.name) || b.createdAt.localeCompare(a.createdAt));
		},
		metadata: readMetadata,
		async read(id) {
			if (!idPattern.test(id)) return null;
			const content = await readCurrent(id, "bundle.json");
			return content ? JSON.parse(content) : null;
		},
		async asset(id, name) {
			if (!idPattern.test(id) || !assetPattern.test(name)) return null;
			const bytes = await readCurrent(id, "assets", name);
			return bytes ? { bytes, type: assetMime[name.split(".").at(-1)] } : null;
		},
		async remove(id) {
			if (!idPattern.test(id)) return false;
			return withWrite(id, async () => {
				if (!await readMetadata(id)) return false;
				const removed = join(root, "deleted-" + id + "-" + randomUUID());
				await rename(join(root, id), removed);
				await rm(removed, { recursive: true, force: true }).catch(console.error);
				return true;
			});
		},
		async save(input, replaceId) {
			if (replaceId !== undefined && !idPattern.test(replaceId)) throw new TypeError("Invalid collection ID.");
			const newId = randomUUID();
			const id = replaceId ?? newId.replaceAll("-", "");
			return withWrite(id, async () => {
				const previous = replaceId === undefined ? null : await readMetadata(id);
				if (replaceId !== undefined && !previous) return null;
				const revision = replaceId === undefined ? id : newId.replaceAll("-", "");
				return await saveRevision(input, id, previous?.id ?? newId, revision, previous);
			});
		}
	};

	async function saveRevision(input, id, collectionId, revision, previous) {
		const { name, pages, images } = input;
		if (typeof name !== "string" || !name.trim() || name.length > 100 || !Array.isArray(pages) || !pages.length
			|| !Array.isArray(images) || pages.some(page => !slugPattern.test(page.slug) || typeof page.source !== "string")
			|| images.some(image => !assetPattern.test(image.name) || typeof image.bytes !== "string"))
			throw new TypeError("Invalid collection.");
		const assets = new Set(images.map(image => image.name));
		const slugs = new Set(pages.map(page => page.slug));
		const aliases = new Map();
		for (const { slug, source } of pages) {
			const alias = source.match(/^\uFEFF?---\r?\n([\s\S]*?)\r?\n---(?:\r?\n|$)/)?.[1].match(/^slug:\s*["']?\/?([\w/-]+)["']?\s*$/m)?.[1];
			if (alias) {
				if (aliases.has(alias)) throw new TypeError("Duplicate page path.");
				aliases.set(alias, slug);
			}
		}
		const context = {
			resolvePage(path, rawUrl) {
				if (aliases.has(path)) return aliases.get(path);
				const relative = relativePath(rawUrl);
				const known = knownAliases.get(path);
				if (known && slugs.has(known)) return known;
				if (!relative) return null;
				const tail = path.split("/").at(-1);
				return (path.startsWith("partners/") || !rawUrl.startsWith("/") || !path.includes("/")) && slugs.has(tail) ? tail : null;
			},
			resolveImage(rawUrl) {
				const path = relativePath(rawUrl);
				if (!path) return null;
				const name = path.split("/").at(-1).toLowerCase();
				return assets.has(name) ? "/api/v1/activity/docs/collections/" + id + "/assets/" + name : null;
			}
		};
		const bundle = { head: revision, collection: name.trim(), pages: pages.map(({ slug, source }) => readPage(source, slug, context)) };
		const metadata = { id: collectionId, name: bundle.collection, pages: bundle.pages.length, images: assets.size, createdAt: previous?.createdAt ?? new Date().toISOString() };
		await mkdir(root, { recursive: true, mode: 0o700 });
		const collectionRoot = join(root, id);
		const destination = previous ? join(collectionRoot, "revision-" + revision) : collectionRoot;
		const staging = join(root, "import-" + revision);
		const pointer = join(collectionRoot, "current-" + revision);
		const oldRevision = previous ? await readRevision(id) : null;
		await mkdir(staging, { mode: 0o700 });
		try {
			await mkdir(join(staging, "assets"), { mode: 0o700 });
			for (const { name, bytes } of images)
				await writeFile(join(staging, "assets", name), Buffer.from(bytes, "base64"), { mode: 0o600, flag: "wx" });
			await writeFile(join(staging, "bundle.json"), JSON.stringify(bundle), { mode: 0o600 });
			await writeFile(join(staging, "metadata.json"), JSON.stringify(metadata), { mode: 0o600 });
			await rename(staging, destination);
			if (previous) {
				try {
					await writeFile(pointer, revision, { mode: 0o600, flag: "wx" });
					await rename(pointer, join(collectionRoot, "current"));
				} catch (error) {
					await rm(destination, { recursive: true, force: true }).catch(console.error);
					throw error;
				} finally {
					await rm(pointer, { force: true }).catch(console.error);
				}
				const entries = await readdir(collectionRoot).catch(() => []);
				for (const entry of entries)
					if (/^revision-[0-9a-f]{32}$/.test(entry) && entry !== "revision-" + revision && entry !== "revision-" + oldRevision)
						await rm(join(collectionRoot, entry), { recursive: true, force: true }).catch(console.error);
			}
		} finally {
			await rm(staging, { recursive: true, force: true });
		}
		return metadata;
	}
}
