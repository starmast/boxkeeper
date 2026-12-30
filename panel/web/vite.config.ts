import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../src/Boxkeeper.Panel/wwwroot',
    emptyOutDir: true,
    // The panel's security rules only allow files from the panel itself, so nothing may be inlined.
    assetsInlineLimit: 0,
  },
  server: { proxy: { '/api': 'http://127.0.0.1:40125' } },
})
