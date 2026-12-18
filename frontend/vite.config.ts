import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// Dev server proxies the .NET API; production build is served by the API itself from frontend/dist.
export default defineConfig({
  plugins: [react()],
  server: { proxy: { '/api': 'http://127.0.0.1:5080' } },
})
