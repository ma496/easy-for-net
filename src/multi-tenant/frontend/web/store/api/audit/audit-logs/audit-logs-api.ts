import { appApi } from '@/store/api/_app-api'
import { AuditLogListRequest, AuditLogListResponse } from './audit-logs-dtos'

/**
 * RTK Query API for reading the audit log. It has no tag: almost every mutation of the app adds an entry, so
 * the screen refetches whenever it opens (`refetchOnMountOrArgChange`) instead of each mutation invalidating it.
 */
export const auditLogsApi = appApi.injectEndpoints({
  overrideExisting: false,
  endpoints: (builder) => ({
    auditLogList: builder.query<AuditLogListResponse, AuditLogListRequest>({
      query: ({ page, pageSize, sortField, sortDirection, search, all, from, to, action, entityType, entityId, actorId }) => ({
        url: '/audit-logs',
        params: { page, pageSize, sortField, sortDirection, search, all, from, to, action, entityType, entityId, actorId },
        method: 'GET',
      }),
    }),
  }),
})

export const { useAuditLogListQuery, useLazyAuditLogListQuery } = auditLogsApi
