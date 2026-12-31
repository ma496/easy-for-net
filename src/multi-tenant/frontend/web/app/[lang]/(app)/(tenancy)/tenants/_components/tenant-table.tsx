'use client'
import { useState } from 'react'
import {
  useTenantListQuery,
  useLazyTenantListQuery,
  useTenantDeleteMutation,
  useTenantSuspendMutation,
  useTenantReactivateMutation,
  TenantListDto,
  TenantStatus,
} from '@/store/api/tenancy'
import { SortDirection } from '@/store/api'
import { Trash2, Plus, Pencil, PauseCircle, PlayCircle, Users, Eye, Building2, SlidersHorizontal } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { ExportFormat, successToast, exportData, isAllowed, apiErrorAlert, confirmDeleteAlert, confirmAlert, errorAlert } from '@/lib/utils'
import { ApiErrorMessages, Badge } from '@/components/ui'
import { useAppSelector } from '@/store/hooks'
import { Allow } from '@/allow'
import { DataTableProvider, DataTableToolbar, DataTablePagination, DataTable, DataTableRowActions, DataTableFilterButton, DataTableToolbarButton, DataTableExportButton, createDataTableColumnHelper } from '@/components/ui/data-table'
import { TenantFilterPanel, TenantFilters } from './tenant-filter-panel'
import { useOpenTenant, useTableUrlState } from '@/hooks'
import { parseAsStringEnum } from 'nuqs'

/**
 * Interactive client-side data table that lists tenants with sorting, pagination, search and
 * lifecycle-status filtering synced to the URL, and permission-gated create, update, member,
 * suspend/reactivate and delete actions. The system-created tenant offers no lifecycle action,
 * since the API refuses to rename, suspend or delete it.
 */
export const TenantTable = () => {
  const url = useTableUrlState({
    filters: {
      status: parseAsStringEnum(['Active', 'Suspended'] as const).withOptions({
        clearOnDefault: true,
        history: 'push',
      }),
    },
  })

  const [isExporting, setIsExporting] = useState(false)
  const [filtersOpen, setFiltersOpen] = useState(false)
  const [pendingFilters, setPendingFilters] = useState<TenantFilters>({
    status: url.filters.status ?? '',
  })
  const { t } = useTranslation()

  // While the filter panel is open, the draft follows the URL each time the applied filter changes
  // (opening the panel included), so the user sees the currently-applied filter.
  const appliedFiltersKey = filtersOpen ? (url.filters.status ?? '') : null
  const [syncedFiltersKey, setSyncedFiltersKey] = useState<string | null>(null)
  if (appliedFiltersKey !== syncedFiltersKey) {
    setSyncedFiltersKey(appliedFiltersKey)
    if (appliedFiltersKey !== null) {
      setPendingFilters({ status: url.filters.status ?? '' })
    }
  }

  // Derived "applied" filters for the query and the active-count badge.
  const appliedFilters: TenantFilters = { status: url.filters.status ?? '' }
  const activeFiltersCount = [appliedFilters.status].filter(Boolean).length

  const {
    data: tenantListResponse,
    isFetching: isGettingTenants,
    error: getTenantsApiError,
  } = useTenantListQuery({
    page: url.page,
    pageSize: url.pageSize,
    sortField: url.sortField ?? undefined,
    sortDirection: url.sortDirection === 'desc' ? SortDirection.Desc : SortDirection.Asc,
    search: url.search || undefined,
    status: (appliedFilters.status || undefined) as TenantStatus | undefined,
  })

  const [fetchTenants] = useLazyTenantListQuery()
  const [deleteTenant, { isLoading: isDeletingTenant }] = useTenantDeleteMutation()
  const [suspendTenant, { isLoading: isSuspendingTenant }] = useTenantSuspendMutation()
  const [reactivateTenant, { isLoading: isReactivatingTenant }] = useTenantReactivateMutation()

  const authState = useAppSelector((state) => state.auth)
  const canCreate = isAllowed(authState, [Allow.Tenant_Create])
  const canUpdate = isAllowed(authState, [Allow.Tenant_Update])
  const canSuspend = isAllowed(authState, [Allow.Tenant_Suspend])
  const canReactivate = isAllowed(authState, [Allow.Tenant_Reactivate])
  const canDelete = isAllowed(authState, [Allow.Tenant_Delete])
  const canViewMembers = isAllowed(authState, [Allow.TenantMember_View])
  const canViewDetail = isAllowed(authState, [Allow.Tenant_Detail])
  const canViewFeatures = isAllowed(authState, [Allow.FeatureValue_View])
  // The account signs in to a tenant from here only when it is a member of that tenant - the tenant's
  // host refuses its sign-in otherwise - so the action is offered on exactly the rows among its
  // memberships that have an address. Each host keeps its own session, so signing in asks the API for a
  // single-use sign-in ticket and opens the tenant's address in a new tab, signed in there, never
  // switching in place. It is membership rather than a permission, so it is read off the tenants the
  // account belongs to rather than through isAllowed.
  const memberTenantUrls = new Map(authState.tenants.map((tenant) => [tenant.id, tenant.url]))
  const canOpenTenant = (tenantId: string): boolean => Boolean(memberTenantUrls.get(tenantId))
  const { openTenant, isOpening } = useOpenTenant()

  const handleSearch = () => {
    url.filters.setMany({
      status: pendingFilters.status === '' ? null : (pendingFilters.status as 'Active' | 'Suspended'),
    })
    url.resetPage()
    setFiltersOpen(false)
  }

  const handleClear = () => {
    setPendingFilters({ status: '' })
    url.filters.clearFilters()
    url.resetPage()
  }

  const handleFilterChange = (newFilters: TenantFilters) => {
    setPendingFilters(newFilters)
  }

  const handleExport = async (format: ExportFormat, all: boolean) => {
    setIsExporting(true)
    try {
      let dataToExport: TenantListDto[] = []
      if (all) {
        const response = await fetchTenants({
          page: url.page,
          pageSize: url.pageSize,
          sortField: url.sortField ?? undefined,
          sortDirection: url.sortDirection === 'desc' ? SortDirection.Desc : SortDirection.Asc,
          search: url.search || undefined,
          all: true,
          status: (appliedFilters.status || undefined) as TenantStatus | undefined,
        })
        if (response.error) {
          apiErrorAlert(response.error)
          return
        }
        dataToExport = response.data?.items ?? []
      } else {
        dataToExport = tenantListResponse?.items || []
      }

      if (dataToExport.length === 0) return

      // Every header and the sheet name are translated, because the export is read by the person who
      // asked for it and not by the API.
      const rows = dataToExport.map((tenant) => ({
        [(t('table.columns.name') || 'Name')]: tenant.name,
        [(t('table.columns.identifier') || 'Identifier')]: tenant.identifier,
        [(t('table.columns.status') || 'Status')]: tenant.status === TenantStatus.Active ? t('page.tenants.status.active') || 'Active' : t('page.tenants.status.suspended') || 'Suspended',
        [(t('table.columns.userCount') || 'Users')]: tenant.userCount,
        [(t('table.columns.edition') || 'Edition')]: tenant.editionName ?? '',
      }))
      exportData(format, rows, t('page.tenants.title') || 'Tenants', 'tenants')
    } finally {
      setIsExporting(false)
    }
  }

  const handleDelete = async (tenantId: string) => {
    const result = await confirmDeleteAlert({
      titleText: t('page.tenants.deleteTitle') || 'Delete Tenant',
      text: t('page.tenants.deleteConfirm') || 'Are you sure you want to delete this tenant?',
    })

    if (result.isConfirmed) {
      const response = await deleteTenant({ id: tenantId })
      if (response.error) {
        apiErrorAlert(response.error)
        return
      }
      if (response.data?.success) {
        successToast.fire({ text: t('page.tenants.deleteSuccess') || 'Tenant deleted successfully' })
      } else if (response.data?.message) {
        await errorAlert({ text: response.data?.message })
      }
    }
  }

  const handleSuspend = async (tenantId: string) => {
    const result = await confirmAlert({
      titleText: t('page.tenants.suspendTitle') || 'Suspend Tenant',
      text: t('page.tenants.suspendConfirm') || 'Are you sure you want to suspend this tenant? Its members lose access until it is reactivated.',
    })

    if (result.isConfirmed) {
      const response = await suspendTenant({ id: tenantId })
      if (response.error) {
        apiErrorAlert(response.error)
        return
      }
      successToast.fire({ text: t('page.tenants.suspendSuccess') || 'Tenant suspended successfully' })
    }
  }

  const handleReactivate = async (tenantId: string) => {
    const result = await confirmAlert({
      titleText: t('page.tenants.reactivateTitle') || 'Reactivate Tenant',
      text: t('page.tenants.reactivateConfirm') || 'Are you sure you want to reactivate this tenant?',
    })

    if (result.isConfirmed) {
      const response = await reactivateTenant({ id: tenantId })
      if (response.error) {
        apiErrorAlert(response.error)
        return
      }
      successToast.fire({ text: t('page.tenants.reactivateSuccess') || 'Tenant reactivated successfully' })
    }
  }

  const isLifecycleBusy = isSuspendingTenant || isReactivatingTenant || isDeletingTenant

  const columnHelper = createDataTableColumnHelper<TenantListDto>()
  const columns = columnHelper.columns([
    columnHelper.accessor('name', {
      header: t('table.columns.name') || 'Name',
      cell: (info) => <span className="font-medium text-foreground">{info.getValue()}</span>,
    }),
    columnHelper.accessor('identifier', {
      meta: { card: 'subtitle' },
      header: t('table.columns.identifier') || 'Identifier',
      cell: (info) => <span className="font-mono text-[13px] text-muted-foreground">{info.getValue()}</span>,
    }),
    // Filled per page by the API from the editions table rather than held on the tenant row, so like
    // the member count it cannot be sorted on. A tenant on no plan shows a dash rather than an empty
    // cell, so "no plan" and "not loaded" do not look the same.
    columnHelper.accessor('editionName', {
      header: t('table.columns.edition') || 'Edition',
      cell: (info) =>
        info.getValue() ? (
          <Badge variant="info" type="outline">{info.getValue()}</Badge>
        ) : (
          <span className="text-subtle-foreground">&mdash;</span>
        ),
      enableSorting: false,
    }),
    // The count is computed per page by the API and is not a column of the tenants table, so it
    // cannot be sorted on.
    columnHelper.accessor('userCount', {
      header: t('table.columns.userCount') || 'Users',
      cell: (info) => <Badge variant="primary">{info.getValue()}</Badge>,
      enableSorting: false,
    }),
    columnHelper.accessor('status', {
      meta: { card: 'badge' },
      header: t('table.columns.status') || 'Status',
      cell: (info) =>
        info.getValue() === TenantStatus.Active ? (
          <Badge variant="success">{t('page.tenants.status.active') || 'Active'}</Badge>
        ) : (
          <Badge variant="danger">{t('page.tenants.status.suspended') || 'Suspended'}</Badge>
        ),
    }),
    columnHelper.display({
      id: 'actions',
      header: t('table.actions') || 'Actions',
      cell: (info) => {
        const tenant = info.row.original
        // The system-created tenant is protected from every lifecycle change,
        // so those actions are omitted rather than shown and then refused.
        const canChangeLifecycle = !tenant.systemCreated

        const isActive = tenant.status === TenantStatus.Active

        return (
          <div className="flex items-center gap-2">
            <DataTableRowActions
              actions={[
                {
                  label: t('common.edit') || 'Edit',
                  icon: <Pencil className="h-4 w-4" />,
                  href: `/tenants/${tenant.id}/update`,
                  hidden: !(canUpdate && canChangeLifecycle),
                },
                {
                  label: t('page.tenants.actions.detail') || 'Detail',
                  icon: <Eye className="h-4 w-4" />,
                  href: `/tenants/${tenant.id}/detail`,
                  hidden: !canViewDetail,
                },
                {
                  label: t('page.tenants.actions.members') || 'Members',
                  icon: <Users className="h-4 w-4" />,
                  href: `/tenants/${tenant.id}/members`,
                  hidden: !canViewMembers,
                },
                {
                  label: t('page.features.actionLabel') || 'Features',
                  icon: <SlidersHorizontal className="h-4 w-4" />,
                  href: `/tenants/${tenant.id}/features`,
                  hidden: !canViewFeatures,
                },
                {
                  label: t('page.tenants.signIn') || 'Sign in',
                  icon: <Building2 className="h-4 w-4" />,
                  variant: 'primary',
                  onClick: () => openTenant(tenant.id),
                  disabled: isOpening,
                  hidden: !(canOpenTenant(tenant.id) && isActive),
                },
                {
                  label: t('page.tenants.actions.suspend') || 'Suspend',
                  icon: <PauseCircle className="h-4 w-4" />,
                  variant: 'warning',
                  onClick: () => handleSuspend(tenant.id),
                  disabled: isLifecycleBusy,
                  hidden: !(canSuspend && canChangeLifecycle && isActive),
                },
                {
                  label: t('page.tenants.actions.reactivate') || 'Reactivate',
                  icon: <PlayCircle className="h-4 w-4" />,
                  variant: 'success',
                  onClick: () => handleReactivate(tenant.id),
                  disabled: isLifecycleBusy,
                  hidden: !(canReactivate && canChangeLifecycle && tenant.status === TenantStatus.Suspended),
                },
                {
                  label: t('common.delete') || 'Delete',
                  icon: <Trash2 className="h-4 w-4" />,
                  variant: 'danger',
                  onClick: () => handleDelete(tenant.id),
                  disabled: isLifecycleBusy,
                  hidden: !(canDelete && canChangeLifecycle),
                },
              ]}
            />
          </div>
        )
      },
    }),
  ])

  if (getTenantsApiError) {
    return (
      <div className="flex justify-center items-center">
        <ApiErrorMessages error={getTenantsApiError} />
      </div>
    )
  }

  return (
    <DataTableProvider
      data={tenantListResponse?.items || []}
      rowCount={tenantListResponse?.total || 0}
      columns={columns}
      enableRowSelection={false}
      sorting={url.sorting}
      setSorting={url.setSorting}
      pagination={url.pagination}
      setPagination={url.setPagination}
      globalFilter={url.searchInput}
      setGlobalFilter={url.setGlobalFilter}
      isFetching={isGettingTenants}
    >
      <DataTableToolbar>
        {/* Filter Button in toolbar */}
        <DataTableFilterButton
          isOpen={filtersOpen}
          onToggle={() => setFiltersOpen(!filtersOpen)}
          activeFiltersCount={activeFiltersCount}
        />

        {canCreate && (
          <DataTableToolbarButton primary label={t('table.createLink') || 'Create'} icon={<Plus size={16} />} href="/tenants/create" />
        )}
        <DataTableExportButton onExport={handleExport} isExporting={isExporting} disabled={isGettingTenants || !tenantListResponse?.total} />
      </DataTableToolbar>

      {/* Filter Panel - positioned between toolbar and table */}
      {filtersOpen && (
        <TenantFilterPanel
          filters={pendingFilters}
          onChange={handleFilterChange}
          onSearch={handleSearch}
          onClear={handleClear}
        />
      )}
      <DataTable cardsBelow="lg" />

      <DataTablePagination siblingCount={1} />
    </DataTableProvider>
  )
}
