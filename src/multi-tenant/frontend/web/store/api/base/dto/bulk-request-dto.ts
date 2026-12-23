/** Request naming the rows a bulk action applies to: 1 to 100 ids, a repeated one counting once. */
export interface BulkRequestDto<TId> {
  ids: TId[]
}
