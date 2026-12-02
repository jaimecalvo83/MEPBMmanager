import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      '/api': {
        target: 'http://localhost:5171',
        changeOrigin: true,
      },
    },
  },
  optimizeDeps: {
    include: ['@MEPBMmanager/shared'],
  },
  build: {
    rollupOptions: {
      output: {
        // Un solo chunk de ~600KB frena la primera carga: vendor React,
        // datos/query y Leaflet (el más pesado) van aparte.
        manualChunks: {
          'vendor-react': ['react', 'react-dom', 'react-router-dom'],
          'vendor-data': ['react-query', 'axios', 'zustand', 'zod'],
          'vendor-map': ['leaflet'],
        },
      },
    },
  },
});
