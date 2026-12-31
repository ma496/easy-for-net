'use client'
import {
  useTenantListQuery,
  useLazyTenantListQuery,
  useTenantDeleteMutation,
  useTenantSuspendMutation,
  useTenantReactivateMutation,
  TenantListDto,
  TenantStatus,
} from '@/store/api/tenancy'
import { Trash2, Plus, Pencil, PauseCircle, PlayCircle, Users, Eye, Building2, SlidersHorizontal } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { isAllowed, confirmDeleteAlert, confirmAlert, runRowAction } from '@/lib/utils'
import { Badge } from '@/components/ui'
import { useAppSelector } from '@/store/hooks'
import { Allow } from '@/allow'
import { DataTableProvider, DataTableToolbar, DataTablePagination, DataTable, DataTableRowActions, DataTableFilterButton, DataTableToolbarButton, DataTableExportButton, ListError, createDataTableColumnHelper } from '@/components/ui/data-table'
import { TenantFilterPanel, type TenantFilters } from './tenant-filter-panel'
import { useFilterDraft, useListScreen, useOpenTenant, useTableUrlState } from '@/hooks'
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

  const { t } = useTranslation()

  const appliedFilters: TenantFilters = { status: url.filters.status ?? '' }
  const filters = useFilterDraft({
    url,
    applied: appliedFilters,
    apply: (draft) => url.filters.setMany({ status: draft.status === '' ? null : (draft.status as 'Active' | 'Suspended') }),
  })

  const list = useListScreen({
    url,
    useQuery: useTenantListQuery,
    useLazyQuery: useLazyTenantListQuery,
    args: (request) => ({ ...request, status: (appliedFilters.status || undefined) as TenantStatus | undefined }),
    export: {
      name: 'tenants',
      title: t('page.tenants.title') || 'Tenants',
      row: (tenant: TenantListDto) => ({
        [t('table.columns.name') || 'Name']: tenant.name,
        [t('table.columns.identifier') || 'Identifier']: tenant.identifier,
        [t('table.columns.status') || 'Status']: tenant.status === TenantStatus.Active ? t('page.tenants.status.active') || 'Active' : t('page.tenants.status.suspended') || 'Suspended',
        [t('table.columns.userCount') || 'Users']: tenant.userCount,
        [t('table.columns.edition') || 'Edition']: tenant.editionName ?? '',
      }),
    },
  })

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

  const handleDelete = (tenantId: string) =>
    runRowAction({
      confirm: () =>
        confirmDeleteAlert({
          titleText: t('page.tenants.deleteTitle') || 'Delete Tenant',
          text: t('page.tenants.deleteConfirm') || 'Are you sure you want to delete this tenant?',
        }),
      run: () => deleteTenant({ id: tenantId }),
      successText: t('page.tenants.deleteSuccess') || 'Tenant deleted successfully',
    })

  const handleSuspend = (tenantId: string) =>
    runRowAction({
      confirm: () =>
        confirmAlert({
          titleText: t('page.tenants.suspendTitle') || 'Suspend Tenant',
          text: t('page.tenants.suspendConfirm') || 'Are you sure you want to suspend this tenant? Its members lose access until it is reactivated.',
        }),
      run: () => suspendTenant({ id: tenantId }),
      successText: t('page.tenants.suspendSuccess') || 'Tenant suspended successfully',
    })

  const handleReactivate = (tenantId: string) =>
    runRowAction({
      confirm: () =>
        confirmAlert({
          titleText: t('page.tenants.reactivateTitle') || 'Reactivate Tenant',
          text: t('page.tenants.reactivateConfirm') || 'Are you sure you want to reactivate this tenant?',
        }),
      run: () => reactivateTenant({ id: tenantId }),
      successText: t('page.tenants.reactivateSuccess') || 'Tenant reactivated successfully',
    })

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

  if (list.error) return <ListError error={list.error} />

  return (
    <DataTableProvider {...list.table} columns={columns}>
      <DataTableToolbar>
        {/* Filter Button in toolbar */}
        <DataTableFilterButton {...filters.button} />

        {canCreate && (
          <DataTableToolbarButton primary label={t('table.createLink') || 'Create'} icon={<Plus size={16} />} href="/tenants/create" />
        )}
        <DataTableExportButton {...list.exportButton} />
      </DataTableToolbar>

      {/* Filter Panel - positioned between toolbar and table */}
      {filters.isOpen && <TenantFilterPanel {...filters.panel} />}
      <DataTable cardsBelow="lg" />

      <DataTablePagination siblingCount={1} />
    </DataTableProvider>
  )
}
