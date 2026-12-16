import { spawn } from "node:child_process";
import { fileURLToPath } from "node:url";

const projectDirectory = fileURLToPath(new URL("../", import.meta.url));
const composeArgs = [
	"compose",
	"--project-name",
	"tracker-design-preview",
	"--file",
	"../docker-compose.preview.yml",
	...(process.env.TRACKER_PREVIEW_DOCS === "1" ? ["--file", "../docker-compose.preview-docs.yml"] : []),
];

function run(command, args, options = {}) {
	return new Promise((resolve, reject) => {
		const child = spawn(command, args, {
			cwd: projectDirectory,
			stdio: "inherit",
			...options,
		});

		child.once("error", reject);
		child.once("close", (code) => resolve(code ?? 1));
	});
}

const startCode = await run("docker", [...composeArgs, "up", "--build", "--wait"]);
if (startCode !== 0) {
	process.exit(startCode);
}

const viteScript = fileURLToPath(new URL("../node_modules/vite/bin/vite.js", import.meta.url));
const vite = spawn(
	process.execPath,
	[viteScript, "--host", "127.0.0.1", "--port", "5173", "--strictPort", "--open", "/"],
	{ cwd: projectDirectory, stdio: "inherit" },
);

let shuttingDown = false;
async function stop(exitCode) {
	if (shuttingDown) {
		return;
	}
	shuttingDown = true;
	if (vite.exitCode === null && vite.signalCode === null) {
		vite.kill("SIGINT");
	}
	const stopCode = await run("docker", [...composeArgs, "down"]);
	process.exit(exitCode || stopCode);
}

vite.once("error", () => void stop(1));
vite.once("close", (code) => void stop(code ?? 1));
process.once("SIGINT", () => void stop(130));
process.once("SIGTERM", () => void stop(143));
