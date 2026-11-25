import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import { resolve } from "node:path";

export default defineConfig({
  plugins: [react()],
  // ASP.NET serves this output. A default production build empties the destination first.
  build: {
    outDir: resolve(__dirname, "../wwwroot"),
    emptyOutDir: true
  }
});
