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
	async function readMetadata(id) {
		if (!idPattern.test(id)) return null;
		try { return JSON.parse(await readFile(join(root, id, "metadata.json"), "utf8")); }
		catch (error) { if (error.code === "ENOENT") return null; throw error; }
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
			if (!await readMetadata(id)) return null;
			return JSON.parse(await readFile(join(root, id, "bundle.json"), "utf8"));
		},
		async asset(id, name) {
			if (!idPattern.test(id) || !assetPattern.test(name)) return null;
			try {
				return { bytes: await readFile(join(root, id, "assets", name)), type: assetMime[name.split(".").at(-1)] };
			}
			catch (error) { if (error.code === "ENOENT") return null; throw error; }
		},
		async save(input) {
			const collectionId = randomUUID();
			const id = collectionId.replaceAll("-", "");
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
			const bundle = { head: id, collection: name.trim(), pages: pages.map(({ slug, source }) => readPage(source, slug, context)) };
			const metadata = { id: collectionId, name: bundle.collection, pages: bundle.pages.length, images: assets.size, createdAt: new Date().toISOString() };
			await mkdir(root, { recursive: true, mode: 0o700 });
			const staging = join(root, "import-" + id);
			await mkdir(staging, { mode: 0o700 });
			try {
				await mkdir(join(staging, "assets"), { mode: 0o700 });
				for (const { name, bytes } of images)
					await writeFile(join(staging, "assets", name), Buffer.from(bytes, "base64"), { mode: 0o600, flag: "wx" });
				await writeFile(join(staging, "bundle.json"), JSON.stringify(bundle), { mode: 0o600 });
				await writeFile(join(staging, "metadata.json"), JSON.stringify(metadata), { mode: 0o600 });
				await rename(staging, join(root, id));
			} finally {
				await rm(staging, { recursive: true, force: true });
			}
			return metadata;
		}
	};
}
