'use client'
import { useEditionListQuery, useLazyEditionListQuery, useEditionDeleteMutation, EditionListDto } from '@/store/api/tenancy'
import { Trash2, Plus, Pencil, SlidersHorizontal } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { isAllowed, confirmDeleteAlert, runRowAction } from '@/lib/utils'
import { Badge } from '@/components/ui'
import { useAppSelector } from '@/store/hooks'
import { Allow } from '@/allow'
import { DataTableProvider, DataTableToolbar, DataTablePagination, DataTable, DataTableRowActions, DataTableToolbarButton, DataTableExportButton, ListError, createDataTableColumnHelper } from '@/components/ui/data-table'
import { useListScreen, useTableUrlState } from '@/hooks'

/**
 * Interactive client-side data table listing the plans the platform sells, with sorting, pagination
 * and search synced to the URL, and permission-gated create, update, entitlement and delete actions.
 * A plan any tenant is on offers no delete action: the API refuses it, because deleting it would
 * silently drop every tenant on it to the declared defaults.
 */
export const EditionTable = () => {
  const url = useTableUrlState()
  const { t } = useTranslation()

  const list = useListScreen({
    url,
    useQuery: useEditionListQuery,
    useLazyQuery: useLazyEditionListQuery,
    args: (request) => request,
    export: {
      name: 'editions',
      title: t('page.editions.title') || 'Editions',
      row: (edition: EditionListDto) => ({
        [t('table.columns.name') || 'Name']: edition.name,
        [t('table.columns.description') || 'Description']: edition.description ?? '',
        [t('table.columns.displayOrder') || 'Order']: edition.displayOrder,
        [t('table.columns.tenantCount') || 'Tenants']: edition.tenantCount,
      }),
    },
  })

  const [deleteEdition, { isLoading: isDeletingEdition }] = useEditionDeleteMutation()

  const authState = useAppSelector((state) => state.auth)
  const canCreate = isAllowed(authState, [Allow.Edition_Create])
  const canUpdate = isAllowed(authState, [Allow.Edition_Update])
  const canDelete = isAllowed(authState, [Allow.Edition_Delete])
  const canViewFeatures = isAllowed(authState, [Allow.FeatureValue_View])

  const handleDelete = (editionId: string) =>
    runRowAction({
      confirm: () =>
        confirmDeleteAlert({
          titleText: t('page.editions.deleteTitle') || 'Delete Edition',
          text: t('page.editions.deleteConfirm') || 'Are you sure you want to delete this edition?',
        }),
      run: () => deleteEdition({ id: editionId }),
      successText: t('page.editions.deleteSuccess') || 'Edition deleted successfully',
    })

  const columnHelper = createDataTableColumnHelper<EditionListDto>()
  const columns = columnHelper.columns([
    columnHelper.accessor('name', {
      header: t('table.columns.name') || 'Name',
      cell: (info) => <span className="font-medium text-foreground">{info.getValue()}</span>,
    }),
    columnHelper.accessor('description', {
      meta: { card: 'subtitle' },
      header: t('table.columns.description') || 'Description',
      cell: (info) => <span className="line-clamp-2 max-w-md text-muted-foreground">{info.getValue() ?? ''}</span>,
      enableSorting: false,
    }),
    columnHelper.accessor('displayOrder', {
      header: t('table.columns.displayOrder') || 'Order',
      cell: (info) => <span className="tabular-nums">{info.getValue()}</span>,
    }),
    // Counted per page off the tenant rows rather than held on the plan, so it cannot be sorted on.
    columnHelper.accessor('tenantCount', {
      header: t('table.columns.tenantCount') || 'Tenants',
      cell: (info) => <Badge variant="primary">{info.getValue()}</Badge>,
      enableSorting: false,
    }),
    columnHelper.display({
      id: 'actions',
      header: t('table.actions') || 'Actions',
      cell: (info) => {
        const edition = info.row.original
        // A plan tenants are on cannot be deleted, so the action is omitted rather than shown and
        // then refused.
        const canBeDeleted = edition.tenantCount === 0

        return (
          <DataTableRowActions
            actions={[
              {
                label: t('common.edit') || 'Edit',
                icon: <Pencil className="h-4 w-4" />,
                href: `/editions/${edition.id}/update`,
                hidden: !canUpdate,
              },
              {
                label: t('page.features.actionLabel') || 'Features',
                icon: <SlidersHorizontal className="h-4 w-4" />,
                href: `/editions/${edition.id}/features`,
                hidden: !canViewFeatures,
              },
              {
                label: t('common.delete') || 'Delete',
                icon: <Trash2 className="h-4 w-4" />,
                variant: 'danger',
                onClick: () => handleDelete(edition.id),
                disabled: isDeletingEdition,
                hidden: !(canDelete && canBeDeleted),
              },
            ]}
          />
        )
      },
    }),
  ])

  if (list.error) return <ListError error={list.error} />

  return (
    <DataTableProvider {...list.table} columns={columns}>
      <DataTableToolbar>
        {canCreate && (
          <DataTableToolbarButton primary label={t('table.createLink') || 'Create'} icon={<Plus size={16} />} href="/editions/create" />
        )}
        <DataTableExportButton {...list.exportButton} />
      </DataTableToolbar>

      <DataTable />

      <DataTablePagination siblingCount={1} />
    </DataTableProvider>
  )
}
