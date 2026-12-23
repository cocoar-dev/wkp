import { writeFileSync } from 'node:fs';
import vue from '@vitejs/plugin-vue';
import type { Plugin } from 'vite';
import { defineConfig } from 'vitest/config';

const platform = 'http://localhost:5190';

/** Answers the API while developing without a platform. Never part of the build. */
const mockServer: Plugin = {
  name: 'wkp-mock-server',
  apply: 'serve',
  async configureServer(server) {
    const { handle } = await server.ssrLoadModule('/mock/server.ts');
    server.middlewares.use(handle);
  },
};

const themeFiles = ['src/theme.json', 'src/coar-theme--wkp.css'].map((file) => `${import.meta.dirname}/${file}`);

/** Keeps what is changed in the Theme Editor of `pnpm theme`. */
const themeWriter: Plugin = {
  name: 'wkp-theme-writer',
  apply: 'serve',
  // The page shows the change already, so it does not load again.
  config: () => ({ server: { watch: { ignored: themeFiles } } }),
  configureServer(server) {
    server.ws.on('wkp:theme', ({ theme, css }: { theme: object; css: string }) => {
      writeFileSync(themeFiles[0]!, `${JSON.stringify(theme, null, 2)}\n`);
      writeFileSync(themeFiles[1]!, css);
      for (const file of themeFiles) server.moduleGraph.onFileChange(file);
    });
  },
};

// `pnpm dev` uses the mock server, `pnpm dev:api` forwards to a running platform, and `pnpm theme` adds the
// Theme Editor to the mock server.
export default defineConfig(({ mode }) => ({
  plugins: [vue(), mode !== 'api' && mockServer, mode === 'theme' && themeWriter],
  optimizeDeps: { include: ['@cocoar/vue-ui/theme-editor'] },
  server: {
    proxy: mode === 'api' ? { '/api': platform, '/auth': platform, '/health': platform } : undefined,
  },
  // The components choose their colours with light-dark(). What Vite writes for older browsers instead
  // loses them, because the scheme is set through a variable.
  build: { cssTarget: ['chrome123', 'edge123', 'firefox120', 'safari17.5'] },
  test: { include: ['src/**/*.test.ts'] },
}));
