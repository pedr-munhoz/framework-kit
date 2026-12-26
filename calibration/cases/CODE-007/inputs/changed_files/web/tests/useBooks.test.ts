import { describe, expect, it, vi } from 'vitest'
import { useBooks } from '../composables/useBooks'

describe('useBooks', () => {
  it('reads the books from the configured API', () => {
    const useFetch = vi.fn()
    vi.stubGlobal('useFetch', useFetch)
    vi.stubGlobal('useRuntimeConfig', () => ({ public: { apiBase: 'https://api.test' } }))

    useBooks()

    expect(useFetch).toHaveBeenCalledWith('/books', { baseURL: 'https://api.test' })
  })
})
