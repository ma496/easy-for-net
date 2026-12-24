'use client'

import { type ReactNode } from 'react'
import { DialogTitle } from '@headlessui/react'
import { Lock } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { Badge, Button, LocalizedLink, Modal } from '@/components/ui'
import type { AuditFieldChange, AuditLogListDto, AuditValue } from '@/store/api/audit'
import { cn } from '@/lib/utils'
import { auditLogHref } from './audit-log-filters'
import { actionText, actionVariant, actorText, changeSides, cutText, fieldText, kindText, reasonText, recordText, showsValues, valueText } from './audit-log-text'

/** Props for the AuditLogEntryModal. The entry outlives `isOpen`, so its content stays through the closing animation. */
interface AuditLogEntryModalProps {
  entry: AuditLogListDto | null
  isOpen: boolean
  onClose: () => void
}

const linkClassName = 'text-xs font-medium text-primary hover:underline'

/** One labelled fact about an entry; a missing one shows a dash. */
const Fact = ({ label, wide = false, children }: { label: string; wide?: boolean; children: ReactNode }) => (
  <div className={cn('min-w-0', wide && 'sm:col-span-2')}>
    <dt className="text-xs text-muted-foreground">{label}</dt>
    <dd className="mt-1 wrap-anywhere text-foreground">{children || <span className="text-subtle-foreground">&mdash;</span>}</dd>
  </div>
)

/** Shows one audit log entry in full: when, who, which record, where from, and each field's old and new value. */
export const AuditLogEntryModal = ({ entry, isOpen, onClose }: AuditLogEntryModalProps) => {
  const { t, i18n } = useTranslation()

  if (!entry) return null

  const actor = actorText(t, entry)
  const fields = entry.changes?.fields ?? []

  return (
    <Modal isOpen={isOpen} onClose={onClose} size="lg" className="max-w-3xl!">
      <Modal.Header>
        <DialogTitle as="h2" className="flex flex-wrap items-center gap-2 wrap-anywhere">
          <Badge variant={actionVariant(entry.action)}>{actionText(t, entry.action)}</Badge>
          <span>
            <bdi>{recordText(t, entry)}</bdi>
          </span>
        </DialogTitle>
      </Modal.Header>

      <dl className="grid grid-cols-1 gap-4 sm:grid-cols-2">
        {entry.changes?.reason && (
          <Fact label={t('page.auditLog.columns.reason') || 'Reason'} wide>
            {reasonText(t, entry.changes.reason)}
          </Fact>
        )}
        <Fact label={t('table.columns.date') || 'Date'}>{new Intl.DateTimeFormat(i18n.language, { dateStyle: 'full', timeStyle: 'long' }).format(new Date(entry.createdAt))}</Fact>
        <Fact label={t('page.auditLog.columns.actor') || 'Done by'}>
          <div className={cn(!actor.isPerson && 'text-subtle-foreground')}>
            <bdi>{actor.text}</bdi>
          </div>
          {entry.actorId && (
            <LocalizedLink href={auditLogHref({ actorId: entry.actorId })} className={linkClassName} onClick={onClose}>
              {t('page.auditLog.sameActor') || 'Everything by this person'}
            </LocalizedLink>
          )}
        </Fact>
        <Fact label={t('page.auditLog.columns.kind') || 'Kind of record'}>{entry.entityType && kindText(t, entry.entityType)}</Fact>
        <Fact label={t('page.auditLog.columns.recordId') || 'Record ID'}>
          {entry.entityId && (
            <>
              <div className="font-mono text-xs break-all">
                <bdi dir="ltr">{entry.entityId}</bdi>
              </div>
              {entry.entityType && (
                <LocalizedLink href={auditLogHref({ entityType: entry.entityType, entityId: entry.entityId })} className={linkClassName} onClick={onClose}>
                  {t('page.auditLog.sameRecord') || 'Everything about this record'}
                </LocalizedLink>
              )}
            </>
          )}
        </Fact>
        {!entry.actorWithheld && (
          <>
            <Fact label={t('page.auditLog.columns.ipAddress') || 'IP address'}>
              {entry.ipAddress && <bdi dir="ltr">{entry.ipAddress}</bdi>}
            </Fact>
            <Fact label={t('page.auditLog.columns.browser') || 'Browser'} wide>
              {entry.userAgent && (
                <bdi dir="ltr" className="text-xs">
                  {entry.userAgent}
                </bdi>
              )}
            </Fact>
          </>
        )}
      </dl>

      {fields.length > 0 && <Changes entry={entry} fields={fields} />}

      <Modal.Footer>
        <Button type="button" variant="secondary" onClick={onClose}>
          {t('common.close') || 'Close'}
        </Button>
      </Modal.Footer>
    </Modal>
  )
}

const rowClassName = 'grid gap-2 sm:grid-cols-[10rem_minmax(0,1fr)_minmax(0,1fr)]'

/** The recorded fields of an entry, one row each: stacked and labelled on a phone, in columns under a header from `sm`. */
const Changes = ({ entry, fields }: { entry: AuditLogListDto; fields: AuditFieldChange[] }) => {
  const { t } = useTranslation()
  const sides = changeSides(entry.action)
  const beforeLabel = t('page.auditLog.before') || 'Before'
  const afterLabel = t('page.auditLog.after') || 'After'
  const valueLabel = t('page.auditLog.value') || 'Value'

  return (
    <section className="mt-6">
      <h3 className="mb-2 text-sm font-semibold text-foreground">{t('page.auditLog.columns.changes') || 'Changes'}</h3>
      {/* Every cell below carries its own label for a screen reader, so the header row is only for the eye. Rows
          that all span the value columns have nothing for it to head. */}
      {fields.some(showsValues) && (
        <div aria-hidden="true" className={cn(rowClassName, 'hidden pb-2 text-xs font-medium text-muted-foreground sm:grid')}>
          <span>{t('page.auditLog.field') || 'Field'}</span>
          {sides === 'both' ? (
            <>
              <span>{beforeLabel}</span>
              <span>{afterLabel}</span>
            </>
          ) : (
            <span className="col-span-2">{valueLabel}</span>
          )}
        </div>
      )}
      <ul>
        {fields.map((field) => (
          <li key={field.name} className={cn(rowClassName, 'border-t border-border py-3')}>
            <span className="font-medium wrap-anywhere text-foreground">{fieldText(t, field.name)}</span>
            {field.hidden ? (
              <span className="flex items-start gap-2 text-muted-foreground sm:col-span-2">
                <Lock aria-hidden="true" className="mt-0.5 size-4 shrink-0" />
                {t('page.auditLog.hidden') || 'Hidden. The log never keeps this value.'}
              </span>
            ) : field.added || field.removed ? (
              <div className="space-y-2 sm:col-span-2">
                <Names label={t('page.auditLog.added') || 'Added'} variant="success" field={field.name} names={field.added} />
                <Names label={t('page.auditLog.removed') || 'Removed'} variant="danger" field={field.name} names={field.removed} />
              </div>
            ) : sides === 'both' ? (
              <>
                <Value label={beforeLabel} value={field.old} />
                <Value label={afterLabel} value={field.new} />
              </>
            ) : (
              <Value label={valueLabel} value={field[sides]} className="sm:col-span-2" />
            )}
            {field.cut && <p className="text-xs text-muted-foreground sm:col-span-2 sm:col-start-2">{cutText(t)}</p>}
          </li>
        ))}
      </ul>
    </section>
  )
}

/**
 * One recorded value under its label, always as text: what the log holds was typed by anyone. The block keeps the
 * page's direction, so the value stays under its heading, and only the text inside takes a direction of its own.
 */
const Value = ({ label, value, className }: { label: string; value: AuditValue | undefined; className?: string }) => {
  const { t } = useTranslation()
  const { text, type } = valueText(t, value)

  return (
    <div className={cn('min-w-0', className)}>
      <span className="block text-xs text-muted-foreground sm:sr-only">{label}</span>
      <span className={cn('block wrap-anywhere whitespace-pre-wrap', type === 'json' && 'font-mono text-xs', type === 'placeholder' && 'text-muted-foreground')}>
        <bdi dir={type === 'json' ? 'ltr' : 'auto'}>{text}</bdi>
      </span>
    </div>
  )
}

/** The names a set gained or lost, as badges after their label. */
const Names = ({ label, variant, field, names }: { label: string; variant: 'success' | 'danger'; field: string; names?: string[] }) => {
  if (!names?.length) return null

  return (
    <div className="flex flex-wrap items-center gap-1.5">
      <span className="text-xs text-muted-foreground">{label}</span>
      {names.map((name) => (
        // Permissions are codes, which read left to right in every language.
        <Badge key={name} variant={variant} dir={field === 'permissions' ? 'ltr' : 'auto'} className="wrap-anywhere whitespace-normal">
          {name}
        </Badge>
      ))}
    </div>
  )
}
