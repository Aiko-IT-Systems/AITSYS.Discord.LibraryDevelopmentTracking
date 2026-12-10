import basicSsl from "@vitejs/plugin-basic-ssl";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";
import { docsPreviewPlugin } from "./scripts/docs-preview.mjs";

export default defineConfig({
	plugins: [basicSsl(), react(), docsPreviewPlugin()],
	server: {
		host: "127.0.0.1",
		port: 5173,
		strictPort: true,
		watch: {
			usePolling: true,
			interval: 250,
		},
		proxy: {
			"/api": {
				target: "http://127.0.0.1:6977",
				changeOrigin: false,
			},
		},
	},
});
