import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// Built straight into the App's wwwroot (git-ignored); the App serves it.
export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../app/DownloadManager.App/wwwroot',
    emptyOutDir: true,
    assetsDir: 'assets', // the App only serves /assets raw; index.html goes through token injection
  },
})
