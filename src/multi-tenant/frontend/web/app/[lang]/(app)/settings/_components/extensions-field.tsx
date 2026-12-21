'use client'

import { type KeyboardEvent } from 'react'
import { useField, useFormikContext } from 'formik'
import { X } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { Badge, Button } from '@/components/ui'
import { Input } from '@/components/ui/form'
import { addExtensions, type RejectedExtension } from './settings-form'

/**
 * The form `status` the extensions editor reads its refusals from. The add row and the card's Save
 * both set it, and Formik's `resetForm` (a save's answer, Discard) clears it.
 */
export interface ExtensionsFieldStatus {
  rejectedExtensions?: RejectedExtension[]
}

/** Props for the allowed-extensions editor: the Formik fields it edits, the add input's id, and whether it may be changed. */
interface ExtensionsFieldProps {
  /** The `string[]` field holding the list. */
  name: string
  /** The `string` field holding the add box's text, which the card's Save adds before sending. */
  pendingName: string
  /** The add input's id - the label's target - while it may be edited; the list's id while read-only. */
  id: string
  /** The id of the label naming the list. */
  labelId: string
  canUpdate: boolean
}

/**
 * Edits a list of file extensions held in a Formik field: one chip per entry in insertion order, each
 * removable, and an add row that takes one entry or several separated by commas, semicolons or spaces.
 * Entries are normalised before they are checked; a refused one stays in the box with the reason under
 * it, while the valid entries typed with it are added. Read-only, it shows the chips alone.
 */
export const ExtensionsField = ({ name, pendingName, id, labelId, canUpdate }: ExtensionsFieldProps) => {
  const { t } = useTranslation()
  const { status, setStatus } = useFormikContext<unknown>()
  const [field, meta, helpers] = useField<string[]>(name)
  const [pendingField, , pendingHelpers] = useField<string>(pendingName)
  const extensions = field.value
  const text = pendingField.value
  const rejected = (status as ExtensionsFieldStatus | undefined)?.rejectedExtensions ?? []

  const add = () => {
    const result = addExtensions(extensions, text)
    if (result.extensions.length !== extensions.length) void helpers.setValue(result.extensions)
    void pendingHelpers.setValue(result.remainder)
    setStatus({ rejectedExtensions: result.rejected } satisfies ExtensionsFieldStatus)
  }

  const remove = (extension: string) => {
    void helpers.setValue(extensions.filter((candidate) => candidate !== extension))
  }

  const onKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    // Enter would submit the card's form; a comma ends an entry. Backspace is left alone, so it never removes a chip.
    if (event.key === 'Enter' || event.key === ',') {
      event.preventDefault()
      add()
    }
  }

  const messageOf = ({ extension, problem }: RejectedExtension) =>
    problem === 'denied'
      ? t('page.settings.files.denied', { ext: extension }) || `“${extension}” can never be allowed, because browsers can run it as a page or script.`
      : t('page.settings.files.invalid', { ext: extension }) || `“${extension}” is not a valid extension. Use letters and digits only.`

  const messages = rejected.length > 0 ? rejected.map(messageOf) : typeof meta.error === 'string' ? [meta.error] : []
  const emptyText = t('page.settings.files.emptyWarning') || 'No file types are allowed. Every upload will be refused.'

  return (
    <div className="flex flex-col gap-3">
      {extensions.length > 0 ? (
        <ul id={canUpdate ? undefined : id} aria-labelledby={labelId} className="flex flex-wrap gap-1.5">
          {extensions.map((extension) => (
            <li key={extension} className="min-w-0">
              <Badge variant="secondary" dir="ltr" className="max-w-full font-mono">
                <span className="truncate">{extension}</span>
                {canUpdate && (
                  <button
                    type="button"
                    onClick={() => remove(extension)}
                    aria-label={t('page.settings.files.remove', { ext: extension }) || `Remove ${extension}`}
                    className="-my-1 -me-1.5 grid size-6 shrink-0 cursor-pointer place-content-center rounded-full hover:bg-secondary/20 focus-visible:ring-2 focus-visible:ring-primary focus-visible:outline-none"
                  >
                    <X className="size-3" />
                  </button>
                )}
              </Badge>
            </li>
          ))}
        </ul>
      ) : canUpdate ? (
        <div role="status" className="rounded-lg border border-warning/40 bg-warning/10 p-3 text-sm text-warning">
          {emptyText}
        </div>
      ) : (
        <p id={id} className="text-sm text-muted-foreground">
          {emptyText}
        </p>
      )}

      {canUpdate && (
        <div className="flex flex-col gap-1.5">
          <div className="flex items-center gap-2">
            <Input
              id={id}
              name={pendingName}
              dir="ltr"
              className="min-w-0 flex-1"
              value={text}
              placeholder={t('page.settings.files.addPlaceholder') || 'e.g. pdf, docx'}
              aria-invalid={messages.length > 0}
              aria-describedby={`${id}-hint${messages.length > 0 ? ` ${id}-error` : ''}`}
              onChange={(event) => {
                void pendingHelpers.setValue(event.target.value)
                if (rejected.length > 0) setStatus({ rejectedExtensions: [] } satisfies ExtensionsFieldStatus)
              }}
              onKeyDown={onKeyDown}
            />
            <Button type="button" variant="outline" className="shrink-0" onClick={add} disabled={text.trim().length === 0}>
              {t('page.settings.files.add') || 'Add'}
            </Button>
          </div>
          {messages.length > 0 && (
            <div id={`${id}-error`} role="alert" className="flex flex-col gap-0.5 text-xs text-danger">
              {messages.map((message, index) => (
                <p key={index}>{message}</p>
              ))}
            </div>
          )}
          <p id={`${id}-hint`} className="text-xs text-muted-foreground">
            {t('page.settings.files.hint') || 'Enter extensions without the dot. Separate several with commas. Some types, such as html, svg and js, can never be allowed.'}
          </p>
        </div>
      )}
    </div>
  )
}
