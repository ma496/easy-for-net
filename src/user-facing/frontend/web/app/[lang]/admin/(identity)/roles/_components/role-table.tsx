'use client'
import { DataTableProvider, DataTableToolbar, DataTablePagination, DataTable, DataTableRowActions, DataTableToolbarButton, DataTableExportButton, ListError, createDataTableColumnHelper } from '@/components/ui/data-table'
import { useRoleListQuery, useLazyRoleListQuery, useRoleDeleteMutation, RoleListDto } from '@/store/api/identity'
import { Trash2, Plus, Pencil, Shield } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { isAllowed, confirmDeleteAlert, runRowAction } from '@/lib/utils'
import { Badge } from '@/components/ui'
import { useAppSelector } from '@/store/hooks'
import { Allow } from '@/allow'
import { useListScreen, useTableUrlState } from '@/hooks'
import { adminPath } from '@/lib/paths'

/**
 * Interactive client-side data table that lists roles with sorting, pagination, search, and per-row update/delete/change-permissions actions gated by the user's permissions.
 * Also supports exporting the current page or the full filtered set to Excel or CSV.
 */
export const RoleTable = () => {
  const url = useTableUrlState()
  const { t } = useTranslation()

  const list = useListScreen({
    url,
    useQuery: useRoleListQuery,
    useLazyQuery: useLazyRoleListQuery,
    args: (request) => request,
    export: {
      name: 'roles',
      title: t('page.roles.title') || 'Roles',
      row: (role: RoleListDto) => ({
        [t('table.columns.name') || 'Name']: role.name,
        [t('table.columns.description') || 'Description']: role.description,
        [t('table.columns.userCount') || 'Users']: role.userCount,
      }),
    },
  })

  const [deleteRole, { isLoading: isDeletingRole }] = useRoleDeleteMutation()

  const authState = useAppSelector((state) => state.auth)
  const canCreate = isAllowed(authState, [Allow.Role_Create])
  const canUpdate = isAllowed(authState, [Allow.Role_Update])
  const canDelete = isAllowed(authState, [Allow.Role_Delete])
  const canChangePermissions = isAllowed(authState, [Allow.Role_ChangePermissions])

  const handleDelete = (roleId: string) =>
    runRowAction({
      confirm: () =>
        confirmDeleteAlert({
          titleText: t('page.roles.deleteTitle') || 'Delete Role',
          text: t('page.roles.deleteConfirm') || 'Are you sure you want to delete this role?',
        }),
      run: () => deleteRole({ id: roleId }),
      successText: t('page.roles.deleteSuccess') || 'Role deleted successfully',
    })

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

  if (list.error) return <ListError error={list.error} />

  return (
    <DataTableProvider {...list.table} columns={columns}>
      <DataTableToolbar>
        {canCreate && (
          <DataTableToolbarButton primary label={t('table.createLink') || 'Create'} icon={<Plus size={16} />} href={adminPath('/roles/create')} />
        )}
        <DataTableExportButton {...list.exportButton} />
      </DataTableToolbar>
      <DataTable />
      <DataTablePagination siblingCount={1} />
    </DataTableProvider>
  )
}
