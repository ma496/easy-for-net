'use client'
import { useEffect, useState } from 'react'
import { useTranslation, humanizeKey } from '@/i18n'
import { DataTableProvider, DataTableToolbar, DataTablePagination, DataTable, DataTableRowActions, DataTableFilterButton, DataTableToolbarButton, createDataTableColumnHelper, type DataTableBulkAction, type DataTableBulkActionHelpers } from '@/components/ui/data-table'
import { ApiErrorMessages, Badge, LocalizedLink, Truncated } from '@/components/ui'
import { apiErrorAlert, cn, confirmAlert, confirmDeleteAlert, notificationVariables, showBulkResult, successToast, formatRelativeTime } from '@/lib/utils'
import {
  NotificationDto,
  NotificationType,
  useNotificationListQuery,
  useNotificationMarkAsReadMutation,
  useNotificationMarkAsUnreadMutation,
  useNotificationMarkAllAsReadMutation,
  useNotificationDeleteMutation,
  useNotificationBulkMarkAsReadMutation,
  useNotificationBulkMarkAsUnreadMutation,
  useNotificationBulkDeleteMutation,
} from '@/store/api/notifications'
import { SortDirection } from '@/store/api'
import { Check, Trash2, Mail, CheckCheck, AlertCircle, AlertTriangle, CheckCircle, Info } from 'lucide-react'
import { NotificationFilterPanel, NotificationFilters } from './notification-filter-panel'
import { useTableUrlState } from '@/hooks'
import { parseAsString, parseAsStringEnum } from 'nuqs'
import { adminPath } from '@/lib/paths'

/**
 * Interactive client-side data table that lists notifications with pagination, search, read/group filters synced to the URL, and mark-as-read/mark-as-unread/delete per row and for the selected rows, plus a mark-all-as-read action.
 */
export const NotificationTable = () => {
  const url = useTableUrlState({
    filters: {
      isRead: parseAsStringEnum(['true', 'false'] as const).withOptions({
        clearOnDefault: true,
        history: 'push',
      }),
      group: parseAsString.withOptions({
        clearOnDefault: true,
        history: 'push',
      }),
    },
  })

  const [filtersOpen, setFiltersOpen] = useState(false)
  const [pendingFilters, setPendingFilters] = useState<NotificationFilters>({
    isRead: url.filters.isRead ?? '',
    group: url.filters.group ?? '',
  })
  const { t, i18n } = useTranslation()

  const getIsReadValue = (value: string): boolean | null => {
    if (value === 'true') return true
    if (value === 'false') return false
    return null
  }

  // When the filter panel opens, sync the draft values from the URL.
  useEffect(() => {
    if (filtersOpen) {
      // eslint-disable-next-line react-hooks/set-state-in-effect
      setPendingFilters({
        isRead: url.filters.isRead ?? '',
        group: url.filters.group ?? '',
      })
    }
  }, [filtersOpen, url.filters.isRead, url.filters.group])

  const appliedFilters: NotificationFilters = {
    isRead: url.filters.isRead ?? '',
    group: url.filters.group ?? '',
  }
  const activeFiltersCount = [appliedFilters.isRead, appliedFilters.group].filter(Boolean).length

  const {
    data: notificationResponse,
    isFetching: isGettingNotifications,
    error: getNotificationsError,
  } = useNotificationListQuery({
    page: url.page,
    pageSize: url.pageSize,
    // Only Date sorts, and the API refuses any other field an old address may still name.
    sortField: url.sortField === 'createdAt' ? url.sortField : undefined,
    sortDirection: url.sortDirection === 'desc' ? SortDirection.Desc : SortDirection.Asc,
    search: url.search || undefined,
    isRead: getIsReadValue(appliedFilters.isRead),
    group: appliedFilters.group || undefined,
  })

  const [markAsRead, { isLoading: isMarkingAsRead }] = useNotificationMarkAsReadMutation()
  const [markAsUnread, { isLoading: isMarkingAsUnread }] = useNotificationMarkAsUnreadMutation()
  const [markAllAsRead, { isLoading: isMarkingAllAsRead }] = useNotificationMarkAllAsReadMutation()
  const [deleteNotification, { isLoading: isDeletingNotification }] = useNotificationDeleteMutation()
  const [bulkMarkAsRead, { isLoading: isBulkMarkingAsRead }] = useNotificationBulkMarkAsReadMutation()
  const [bulkMarkAsUnread, { isLoading: isBulkMarkingAsUnread }] = useNotificationBulkMarkAsUnreadMutation()
  const [bulkDelete, { isLoading: isBulkDeleting }] = useNotificationBulkDeleteMutation()
  const isBulkActionPending = isBulkMarkingAsRead || isBulkMarkingAsUnread || isBulkDeleting

  const handleSearch = () => {
    url.filters.setMany({
      isRead: pendingFilters.isRead === '' ? null : (pendingFilters.isRead as 'true' | 'false'),
      group: pendingFilters.group === '' ? null : pendingFilters.group,
    })
    url.resetPage()
    setFiltersOpen(false)
  }

  const handleClear = () => {
    const clearedFilters = { isRead: '', group: '' }
    setPendingFilters(clearedFilters)
    url.filters.clearFilters()
    url.resetPage()
  }

  const handleFilterChange = (newFilters: NotificationFilters) => {
    setPendingFilters(newFilters)
  }

  const handleMarkAsRead = async (id: string) => {
    const { error } = await markAsRead({ id })
    if (error) {
      apiErrorAlert(error)
      return
    } else {
      successToast.fire({
        text: t('notifications.markedAsRead') || 'Notification marked as read',
      })
    }
  }

  const handleMarkAsUnread = async (id: string) => {
    const { error } = await markAsUnread({ id })
    if (error) {
      apiErrorAlert(error)
      return
    } else {
      successToast.fire({
        text: t('notifications.markedAsUnread') || 'Notification marked as unread',
      })
    }
  }

  const handleMarkAllAsRead = async () => {
    const result = await confirmAlert({
      titleText: t('notifications.markAllReadConfirmTitle') || 'Mark All as Read',
      text: t('notifications.markAllReadConfirmText') || 'Are you sure you want to mark all notifications as read?',
    })
    if (result.isConfirmed) {
      const { error } = await markAllAsRead({})
      if (error) {
        apiErrorAlert(error)
        return
      } else {
        successToast.fire({
          text: t('notifications.markedAllAsRead') || 'All notifications marked as read',
        })
      }
    }
  }

  const handleDelete = async (id: string) => {
    const result = await confirmDeleteAlert({
      titleText: t('notifications.deleteTitle') || 'Delete Notification',
      text: t('notifications.deleteConfirm') || 'Are you sure you want to delete this notification?',
    })
    if (result.isConfirmed) {
      const { error } = await deleteNotification({ id })
      if (error) {
        apiErrorAlert(error)
        return
      } else {
        successToast.fire({
          text: t('notifications.deleted') || 'Notification deleted',
        })
      }
    }
  }

  const handleBulkMarkAsRead = async (rows: NotificationDto[], { clearSelection, focusSelectAll, focusBar }: DataTableBulkActionHelpers) => {
    const { data, error } = await bulkMarkAsRead({ ids: rows.map((row) => row.id) })
    if (error) {
      apiErrorAlert(error, undefined, focusBar)
      return
    }
    clearSelection()
    await showBulkResult({ ...data, successText: t('notifications.bulk.markedAsRead', { count: data.succeeded }) || `Marked as read: ${data.succeeded}`, onClose: focusSelectAll })
  }

  const handleBulkMarkAsUnread = async (rows: NotificationDto[], { clearSelection, focusSelectAll, focusBar }: DataTableBulkActionHelpers) => {
    const { data, error } = await bulkMarkAsUnread({ ids: rows.map((row) => row.id) })
    if (error) {
      apiErrorAlert(error, undefined, focusBar)
      return
    }
    clearSelection()
    await showBulkResult({ ...data, successText: t('notifications.bulk.markedAsUnread', { count: data.succeeded }) || `Marked as unread: ${data.succeeded}`, onClose: focusSelectAll })
  }

  const handleBulkDelete = async (rows: NotificationDto[], { clearSelection, focusSelectAll, focusBar }: DataTableBulkActionHelpers) => {
    const result = await confirmDeleteAlert({
      titleText: t('notifications.bulk.deleteTitle') || 'Delete notifications',
      text:
        t('notifications.bulk.deleteConfirm', { count: rows.length }) ||
        `Notifications selected: ${rows.length}. This cannot be undone. Notifications shared with other people will be skipped.`,
      confirmButtonText: t('common.delete') || 'Delete',
    })
    if (!result.isConfirmed) return

    const { data, error } = await bulkDelete({ ids: rows.map((row) => row.id) })
    if (error) {
      apiErrorAlert(error, undefined, focusBar)
      return
    }
    clearSelection()
    await showBulkResult({ ...data, successText: t('notifications.bulk.deleted', { count: data.succeeded }) || `Notifications deleted: ${data.succeeded}`, onClose: focusSelectAll })
  }

  const bulkActions: DataTableBulkAction<NotificationDto>[] = [
    {
      label: t('notifications.markAsRead') || 'Mark as read',
      icon: <Check className="h-4 w-4" />,
      onClick: handleBulkMarkAsRead,
      disabled: (rows) => rows.every((row) => row.isRead),
      isLoading: isBulkMarkingAsRead,
    },
    {
      label: t('notifications.markAsUnread') || 'Mark as unread',
      icon: <Mail className="h-4 w-4" />,
      onClick: handleBulkMarkAsUnread,
      disabled: (rows) => rows.every((row) => !row.isRead),
      isLoading: isBulkMarkingAsUnread,
    },
    {
      label: t('notifications.delete') || 'Delete',
      icon: <Trash2 className="h-4 w-4" />,
      variant: 'danger',
      onClick: handleBulkDelete,
      isLoading: isBulkDeleting,
    },
  ]

  /** The notification's title in the current language, with its variables filled in. */
  const getTitle = ({ titleKey, metadata }: NotificationDto) => t(titleKey, notificationVariables(metadata)) || humanizeKey(titleKey)

  /** The type's badge, carrying its icon so the column reads at a glance. */
  const getTypeBadge = (type: NotificationType) => {
    switch (type) {
      case NotificationType.Warning:
        return (
          <Badge variant="warning">
            <AlertTriangle className="h-3 w-3" />
            {t('notifications.types.warning') || 'Warning'}
          </Badge>
        )
      case NotificationType.Error:
        return (
          <Badge variant="danger">
            <AlertCircle className="h-3 w-3" />
            {t('notifications.types.error') || 'Error'}
          </Badge>
        )
      case NotificationType.Success:
        return (
          <Badge variant="success">
            <CheckCircle className="h-3 w-3" />
            {t('notifications.types.success') || 'Success'}
          </Badge>
        )
      default:
        return (
          <Badge variant="primary">
            <Info className="h-3 w-3" />
            {t('notifications.types.info') || 'Info'}
          </Badge>
        )
    }
  }

  const isRowActionPending = isMarkingAsRead || isMarkingAsUnread || isMarkingAllAsRead || isDeletingNotification || isBulkActionPending

  const columnHelper = createDataTableColumnHelper<NotificationDto>()
  const columns = columnHelper.columns([
    columnHelper.accessor('type', {
      header: t('table.columns.type') || 'Type',
      cell: (info) => getTypeBadge(info.getValue()),
      enableSorting: false,
    }),
    columnHelper.accessor('titleKey', {
      meta: { card: 'title' },
      header: t('table.columns.title') || 'Title',
      cell: (info) => (
        <span className="inline-flex min-w-0 items-center gap-2">
          {/* An unread notification is marked with a dot and a heavier title. */}
          {!info.row.original.isRead && <span className="size-2 shrink-0 rounded-full bg-primary" aria-hidden="true" />}
          <LocalizedLink
            href={adminPath(`/notifications/${info.row.original.id}`)}
            className={cn('text-foreground hover:text-primary hover:underline', info.row.original.isRead ? 'font-normal' : 'font-semibold')}
          >
            {getTitle(info.row.original)}
          </LocalizedLink>
        </span>
      ),
      // The API knows the translation key, not the text shown, so its order would look random.
      enableSorting: false,
    }),
    columnHelper.accessor('messageKey', {
      meta: { card: 'subtitle' },
      header: t('table.columns.message') || 'Message',
      cell: (info) => <Truncated text={t(info.getValue(), notificationVariables(info.row.original.metadata)) || humanizeKey(info.getValue())} className="text-muted-foreground" underline={false} />,
      enableSorting: false,
    }),
    columnHelper.accessor('group', {
      header: t('table.columns.group') || 'Group',
      cell: (info) => {
        const group = info.getValue()
        return <span className="text-muted-foreground">{group ? t(`notifications.groups.${group}`) || group : <span className="text-subtle-foreground">&mdash;</span>}</span>
      },
      enableSorting: false,
    }),
    columnHelper.accessor('isRead', {
      meta: { card: 'badge' },
      header: t('table.columns.status') || 'Status',
      cell: (info) =>
        info.getValue() ? (
          <Badge variant="secondary">{t('notifications.read') || 'Read'}</Badge>
        ) : (
          <Badge variant="primary" type="outline">
            {t('notifications.unread') || 'Unread'}
          </Badge>
        ),
      // Unread ones come first anyway, and the filter shows either kind alone.
      enableSorting: false,
    }),
    columnHelper.accessor('createdAt', {
      header: t('table.columns.date') || 'Date',
      cell: (info) => <span className="whitespace-nowrap text-muted-foreground">{formatRelativeTime(info.getValue(), i18n.language)}</span>,
    }),
    columnHelper.display({
      id: 'actions',
      header: t('table.actions') || 'Actions',
      cell: (info) => (
        <DataTableRowActions
          actions={[
            {
              label: t('notifications.markAsRead') || 'Mark as read',
              icon: <Check className="h-4 w-4" />,
              onClick: () => handleMarkAsRead(info.row.original.id),
              disabled: isRowActionPending,
              hidden: info.row.original.isRead,
            },
            {
              label: t('notifications.markAsUnread') || 'Mark as unread',
              icon: <Mail className="h-4 w-4" />,
              onClick: () => handleMarkAsUnread(info.row.original.id),
              disabled: isRowActionPending,
              hidden: !info.row.original.isRead,
            },
            {
              label: t('notifications.delete') || 'Delete',
              icon: <Trash2 className="h-4 w-4" />,
              variant: 'danger',
              onClick: () => handleDelete(info.row.original.id),
              disabled: isRowActionPending,
            },
          ]}
        />
      ),
    }),
  ])

  if (getNotificationsError) {
    return (
      <div className="flex items-center justify-center">
        <ApiErrorMessages error={getNotificationsError} />
      </div>
    )
  }

  return (
    <DataTableProvider
      data={notificationResponse?.items || []}
      rowCount={notificationResponse?.total || 0}
      columns={columns}
      enableRowSelection
      getRowId={(row) => row.id}
      getRowLabel={getTitle}
      selectionScope={JSON.stringify([url.search, appliedFilters.isRead, appliedFilters.group])}
      selectionDisabled={isBulkActionPending}
      sorting={url.sorting}
      setSorting={url.setSorting}
      pagination={url.pagination}
      setPagination={url.setPagination}
      globalFilter={url.searchInput}
      setGlobalFilter={url.setGlobalFilter}
      isFetching={isGettingNotifications}
    >
      <DataTableToolbar>
        <DataTableFilterButton isOpen={filtersOpen} onToggle={() => setFiltersOpen(!filtersOpen)} activeFiltersCount={activeFiltersCount} />

        <DataTableToolbarButton label={t('notifications.markAllRead') || 'Mark all as read'} icon={<CheckCheck size={16} />} onClick={handleMarkAllAsRead} disabled={!notificationResponse?.items?.some((n) => !n.isRead)} />
      </DataTableToolbar>

      {filtersOpen && <NotificationFilterPanel filters={pendingFilters} onChange={handleFilterChange} onSearch={handleSearch} onClear={handleClear} />}
      <DataTable cardsBelow="lg" bulkActions={bulkActions} />
      <DataTablePagination siblingCount={1} />
    </DataTableProvider>
  )
}
