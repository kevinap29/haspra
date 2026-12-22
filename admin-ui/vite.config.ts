import tailwindcss from '@tailwindcss/vite';
import { svelte } from '@sveltejs/vite-plugin-svelte';
import { defineConfig, type Plugin } from 'vite';

function stripCrossoriginFromHtml(): Plugin {
	return {
		name: 'haspra-strip-crossorigin',
		enforce: 'post',
		transformIndexHtml(html) {
			return html.replace(/ crossorigin(?=[\s>])/g, '');
		}
	};
}

export default defineConfig(({ command }) => ({
	base: command === 'build' ? '/admin/assets/' : '/',
	plugins: [tailwindcss(), svelte(), stripCrossoriginFromHtml()],
	server: {
		host: '127.0.0.1',
		port: 5173,
		strictPort: true,
		proxy: {
			'/admin/api': {
				target: 'http://127.0.0.1:5101',
				changeOrigin: true,
				configure: (proxy) => {
					proxy.on('proxyReq', (proxyReq) => {
						proxyReq.setHeader('origin', 'http://127.0.0.1:5101');
						proxyReq.setHeader('sec-fetch-site', 'same-origin');
					});
				}
			}
		}
	},
	build: {
		outDir: '../src/Haspra.Host/wwwroot',
		emptyOutDir: true,
		cssCodeSplit: false,
		modulePreload: {
			polyfill: false
		},
		rollupOptions: {
			output: {
				inlineDynamicImports: true,
				entryFileNames: 'js/app.js',
				chunkFileNames: 'js/[name].js',
				assetFileNames: (assetInfo) => {
					const name = assetInfo.names?.[0] ?? assetInfo.name ?? '';
					if (name.endsWith('.css')) {
						return 'css/app.css';
					}
					return 'assets/[name][extname]';
				}
			}
		}
	}
}));
