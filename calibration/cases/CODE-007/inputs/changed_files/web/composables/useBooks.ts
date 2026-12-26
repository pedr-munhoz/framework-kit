export interface Book {
  id: string
  title: string
  price: number
  year: number
}

export function useBooks() {
  const { apiBase } = useRuntimeConfig().public
  return useFetch<Book[]>('/books', { baseURL: apiBase })
}
