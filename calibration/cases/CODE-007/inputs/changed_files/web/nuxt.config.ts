export default defineNuxtConfig({
  compatibilityDate: '2026-11-01',
  ssr: true,
  runtimeConfig: {
    public: {
      apiBase: 'https://catalogue-api-staging.example.com',
    },
  },
  typescript: { strict: true },
})
