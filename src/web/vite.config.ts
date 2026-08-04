import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    // Proxy to the API so the browser sees a single origin and the token never crosses hosts.
    proxy: {
      '/api': { target: 'http://localhost:5080', changeOrigin: true },
      '/auth': { target: 'http://localhost:5080', changeOrigin: true },
      '/health': { target: 'http://localhost:5080', changeOrigin: true },
    },
  },
})
