import { copyFileSync, existsSync, mkdirSync } from 'node:fs';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { defineConfig, type Plugin } from 'vite';

const rootDir = fileURLToPath(new URL('.', import.meta.url));

/**
 * Tizen 6.5 (Chromium 85) loads .wgt widgets over file://, which blocks
 * ES module scripts and crossorigin attributes. Emit a classic IIFE bundle
 * with deferred script tag and copy config.xml + icon.png alongside dist/.
 */
function tizen65WidgetPlugin(): Plugin {
  return {
    name: 'tizen65-widget',
    apply: 'build',
    transformIndexHtml: {
      order: 'post',
      handler(html: string): string {
        return html
          .replace(/<script type="module" crossorigin/g, '<script defer')
          .replace(/ crossorigin/g, '');
      },
    },
    closeBundle() {
      const distDir = resolve(rootDir, 'dist');
      mkdirSync(distDir, { recursive: true });
      for (const file of ['config.xml', 'icon.png']) {
        const src = resolve(rootDir, file);
        if (existsSync(src)) {
          copyFileSync(src, resolve(distDir, file));
        }
      }
    },
  };
}

export default defineConfig({
  base: './',
  plugins: [tizen65WidgetPlugin()],
  build: {
    outDir: resolve(rootDir, 'dist'),
    emptyOutDir: true,
    target: 'es2019',
    cssTarget: 'chrome85',
    modulePreload: false,
    cssCodeSplit: false,
    assetsInlineLimit: 0,
    rollupOptions: {
      input: resolve(rootDir, 'src/index.html'),
      output: {
        format: 'iife',
        entryFileNames: 'assets/app.js',
        assetFileNames: 'assets/app[extname]',
      },
    },
  },
  root: resolve(rootDir, 'src'),
});
