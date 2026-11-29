import { defineConfig } from "vitest/config";
import react from "@vitejs/plugin-react";

// Dev server: Api (5180) and Gateway (5181) run as separate processes; /api and /hubs are proxied so the SPA calls
// its own origin (config.json leaves apiUrl/gatewayUrl empty in that case).
const api = process.env.BC_DEV_API ?? "http://127.0.0.1:5180";
const gateway = process.env.BC_DEV_GATEWAY ?? "http://127.0.0.1:5181";

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      "/api": { target: api, changeOrigin: true },
      "/hubs": { target: gateway, changeOrigin: true, ws: true },
    },
  },
  build: { sourcemap: true, target: "es2022" },
  test: { environment: "jsdom", include: ["src/**/*.test.ts", "src/**/*.test.tsx"] },
});
