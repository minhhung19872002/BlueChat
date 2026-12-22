import { defineConfig } from "vitest/config";
import react from "@vitejs/plugin-react";
import type { Plugin } from "vite";
import { version } from "./package.json";

// Dev server: Api (5180) and Gateway (5181) run as separate processes; /api and /hubs are proxied so the SPA calls
// its own origin (config.json leaves apiUrl/gatewayUrl empty in that case).
const api = process.env.BC_DEV_API ?? "http://127.0.0.1:5180";
const gateway = process.env.BC_DEV_GATEWAY ?? "http://127.0.0.1:5181";
const media = process.env.BC_DEV_MEDIA ?? "http://127.0.0.1:5182";
// BC_DEV_BLUEID_AUTHORITY (e.g. https://id.blue.test:54443, BlueID docs/12) is served as blueIdAuthority of /config.json,
// so the dev server signs in through a BlueID without editing public/config.json.
const devConfig = (): Plugin => ({
  name: "bluechat-dev-config",
  configureServer(server) {
    const authority = process.env.BC_DEV_BLUEID_AUTHORITY;
    if (!authority) return;
    server.middlewares.use("/config.json", (_req, res) => {
      res.setHeader("Content-Type", "application/json");
      res.setHeader("Cache-Control", "no-store");
      res.end(JSON.stringify({ blueIdAuthority: authority, apiUrl: "", gatewayUrl: "" }));
    });
  },
});

export default defineConfig({
  plugins: [react(), devConfig()],
  // The web app's version, sent with feedback (P-CHAT-14).
  define: { __BC_VERSION__: JSON.stringify(version) },
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      "/api": { target: api, changeOrigin: true },
      // Sign-in through the API (BFF, docs/00 D32). Host is kept so the API builds its redirect_uri on this origin
      // (http://localhost:5173/signin-oidc, as registered at BlueID).
      "/auth": { target: api },
      "/signin-oidc": { target: api },
      "/signout-callback-oidc": { target: api },
      // Answering a meeting invitation from its mail (server-rendered page, T-144).
      "/invite": { target: api },
      "/hubs": { target: gateway, changeOrigin: true, ws: true },
      // Call signalling of a media node run on the host (BC_MEDIA_SIGNAL_URL=ws://localhost:5173/media/ws).
      "/media": { target: media, ws: true },
    },
  },
  build: { sourcemap: true, target: "es2022" },
  // BUG-151: a page's first render (antd builds its styles) takes 1–3 s alone and passed the 5 s default when the whole suite
  // ran in parallel on a busy machine; 20 s keeps that from failing while a real hang still fails.
  test: { environment: "jsdom", include: ["src/**/*.test.ts", "src/**/*.test.tsx"], testTimeout: 40_000, setupFiles: ["src/test/setup.ts"] },
});
