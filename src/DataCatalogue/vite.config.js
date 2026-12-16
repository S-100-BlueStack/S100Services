import { defineConfig } from "vite";
import mkcert from "vite-plugin-mkcert";

export default defineConfig({
  plugins: [mkcert()],
  server: {
    host: true,
    https: true,
    port: 5174,
    strictPort: true,
  },
});
