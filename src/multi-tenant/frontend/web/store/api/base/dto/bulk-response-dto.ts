/** A row a bulk action left unchanged; `code` is an `ErrorCodes` value, never a message. */
export interface BulkSkippedDto<TId> {
  id: TId
  code: string
}

/** Answer of a bulk action: how many rows are now in the requested state, and which were left alone and why. */
export interface BulkResponseDto<TId> {
  succeeded: number
  skipped: BulkSkippedDto<TId>[]
}
