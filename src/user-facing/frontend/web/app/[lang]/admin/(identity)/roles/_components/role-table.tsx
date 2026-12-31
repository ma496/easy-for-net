'use client'
import { DataTableProvider, DataTableToolbar, DataTablePagination, DataTable, DataTableRowActions, DataTableToolbarButton, DataTableExportButton, createDataTableColumnHelper } from '@/components/ui/data-table'
import { useState } from 'react'
import { useRoleListQuery, useLazyRoleListQuery, useRoleDeleteMutation, RoleListDto } from '@/store/api/identity'
import { SortDirection } from '@/store/api'
import { Trash2, Plus, Pencil, Shield } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { apiErrorAlert, exportData, ExportFormat, isAllowed, confirmDeleteAlert, errorAlert, successToast } from '@/lib/utils'
import { Badge, ApiErrorMessages } from '@/components/ui'
import { useAppSelector } from '@/store/hooks'
import { Allow } from '@/allow'
import { useTableUrlState } from '@/hooks'
import { adminPath } from '@/lib/paths'

/**
 * Interactive client-side data table that lists roles with sorting, pagination, search, and per-row update/delete/change-permissions actions gated by the user's permissions.
 * Also supports exporting the current page or the full filtered set to Excel or CSV.
 */
export const RoleTable = () => {
  const url = useTableUrlState()

  const [isExporting, setIsExporting] = useState(false)
  const { t } = useTranslation()

  const {
    data: roleListResponse,
    isFetching: isGettingRoles,
    error: roleListError
  } = useRoleListQuery({
    page: url.page,
    pageSize: url.pageSize,
    sortField: url.sortField ?? undefined,
    sortDirection: url.sortDirection === 'desc' ? SortDirection.Desc : SortDirection.Asc,
    search: url.search || undefined,
  })

  const [fetchRoles] = useLazyRoleListQuery()
  const [deleteRole, { isLoading: isDeletingRole }] = useRoleDeleteMutation()

  const authState = useAppSelector((state) => state.auth)
  const canCreate = isAllowed(authState, [Allow.Role_Create])
  const canUpdate = isAllowed(authState, [Allow.Role_Update])
  const canDelete = isAllowed(authState, [Allow.Role_Delete])
  const canChangePermissions = isAllowed(authState, [Allow.Role_ChangePermissions])

  const handleExport = async (format: ExportFormat, all: boolean) => {
    setIsExporting(true)
    try {
      let dataToExport: RoleListDto[] = []
      if (all) {
        const response = await fetchRoles({
          page: url.page,
          pageSize: url.pageSize,
          sortField: url.sortField ?? undefined,
          sortDirection: url.sortDirection === 'desc' ? SortDirection.Desc : SortDirection.Asc,
          search: url.search || undefined,
          all: true,
        })
        if (response.error) {
          apiErrorAlert(response.error)
          return
        }
        dataToExport = response.data?.items ?? []
      } else {
        dataToExport = roleListResponse?.items || []
      }

      if (dataToExport.length === 0) return

      const rows = dataToExport.map((role) => ({
        Name: role.name,
        Description: role.description,
        Users: role.userCount,
      }))
      exportData(format, rows, 'Roles', 'roles')
    } finally {
      setIsExporting(false)
    }
  }

  const handleDelete = async (roleId: string) => {
    const result = await confirmDeleteAlert({
      titleText: t('page.roles.deleteTitle') || 'Delete Role',
      text: t('page.roles.deleteConfirm') || 'Are you sure you want to delete this role?',
    })

    if (result.isConfirmed) {
      const response = await deleteRole({ id: roleId })
      if (response.error) {
        apiErrorAlert(response.error)
        return
      }
      if (response.data?.success) {
        successToast.fire({
          text: t('page.roles.deleteSuccess') || 'Role deleted successfully',
        })
      } else if (response.data?.message) {
        await errorAlert({
          text: response.data.message,
        })
      }
    }
  }

  const columnHelper = createDataTableColumnHelper<RoleListDto>()
  const columns = columnHelper.columns([
    columnHelper.accessor('name', {
      header: t('table.columns.name') || 'Name',
      cell: (info) => <span className="font-medium text-foreground">{info.getValue()}</span>,
    }),
    columnHelper.accessor('description', {
      meta: { card: 'subtitle' },
      header: t('table.columns.description') || 'Description',
      // Long descriptions are clamped so one role cannot stretch its row; the card shows the subtitle in full.
      cell: (info) => <span className="line-clamp-2 max-w-xl text-muted-foreground">{info.getValue()}</span>,
    }),
    columnHelper.accessor('userCount', {
      header: t('table.columns.userCount') || 'Users',
      cell: (info) => <Badge variant='primary'>{info.getValue()}</Badge>,
      enableSorting: false,
    }),
    columnHelper.display({
      id: 'actions',
      header: t('table.actions') || 'Actions',
      cell: (info) => (
        <DataTableRowActions
          actions={[
            {
              label: t('common.edit') || 'Edit',
              icon: <Pencil className="h-4 w-4" />,
              href: adminPath(`/roles/${info.row.original.id}/update`),
              hidden: !canUpdate,
            },
            {
              label: t('page.roles.permissions') || 'Permissions',
              icon: <Shield className="h-4 w-4" />,
              href: adminPath(`/roles/${info.row.original.id}/change-permissions`),
              hidden: !canChangePermissions,
            },
            {
              label: t('common.delete') || 'Delete',
              icon: <Trash2 className="h-4 w-4" />,
              variant: 'danger',
              onClick: () => handleDelete(info.row.original.id),
              disabled: isDeletingRole,
              hidden: !canDelete,
            },
          ]}
        />
      ),
    }),
  ])

  if (roleListError) {
    return (
      <div className="py-6">
        <ApiErrorMessages error={roleListError} />
      </div>
    )
  }

  return (
    <DataTableProvider
      data={roleListResponse?.items || []}
      rowCount={roleListResponse?.total || 0}
      columns={columns}
      enableRowSelection={false}
      sorting={url.sorting}
      setSorting={url.setSorting}
      pagination={url.pagination}
      setPagination={url.setPagination}
      globalFilter={url.searchInput}
      setGlobalFilter={url.setGlobalFilter}
      isFetching={isGettingRoles}
    >
      <DataTableToolbar>
        {canCreate && (
          <DataTableToolbarButton primary label={t('table.createLink') || 'Create'} icon={<Plus size={16} />} href={adminPath('/roles/create')} />
        )}
        <DataTableExportButton onExport={handleExport} isExporting={isExporting} disabled={isGettingRoles || !roleListResponse?.total} />
      </DataTableToolbar>
      <DataTable />
      <DataTablePagination siblingCount={1} />
    </DataTableProvider>
  )
}
