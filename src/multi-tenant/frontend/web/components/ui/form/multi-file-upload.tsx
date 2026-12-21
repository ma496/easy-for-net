'use client'
import React, { useId, useState, useEffect } from 'react'
import { Plus, Trash2, Loader2, Pencil, Lock } from 'lucide-react'
import { apiErrorAlert, canUploadFile, cn, confirmDeleteAlert, effectiveMaxUploadBytes, errorAlert, formatMegabytes } from '@/lib/utils'
import { usePlanMaxUploadBytes } from '@/hooks'
import { useTranslation } from '@/i18n'
import { useAppSelector } from '@/store/hooks'
import { IconButton } from '..'
import { useFileUploadMutation, useLazyFileGetQuery, useFileDeleteMutation } from '@/store/api/file-management'
import { ReactSortable } from 'react-sortablejs'
import Image from 'next/image'

/** Props for the MultiFileUpload component, which uploads and reorders multiple files via the file-management API, exposing replace/delete actions for each file and notifying the parent of the new filename list. */
interface MultiFileUploadProps {
  label?: string
  name: string
  fileNames?: string[]
  onFilesChanged: (fileNames: string[]) => void
  maxSizeBytes?: number
  accept?: string
  forceDelete?: boolean
}

/**
 * MultiFileUpload is a client component that renders a grid of uploaded files with drag-to-reorder, replace, and delete actions, plus a dropzone tile for adding new files; it integrates with the file-management API and revokes object URLs on cleanup.
 */
export const MultiFileUpload = ({
  label,
  // name,
  fileNames = [],
  onFilesChanged,
  maxSizeBytes = 10 * 1024 * 1024,
  accept = 'image/*',
  forceDelete = true,
}: MultiFileUploadProps) => {
  const { t } = useTranslation()
  // The stricter of the prop and the caller's plan, so a file the API would refuse is refused here first.
  const maxBytes = effectiveMaxUploadBytes(maxSizeBytes, usePlanMaxUploadBytes()) ?? maxSizeBytes
  const inputId = useId()
  // Every file uploaded here belongs to the active tenant (or the site), so adding or replacing one needs File.Upload, as the API decides.
  const authState = useAppSelector((state) => state.auth)
  const canUpload = canUploadFile(authState, false)
  const uploadNotPermitted = t('file.uploadNotPermitted') || "You don't have permission to upload files."
  const [uploadFile, { isLoading: isUploading }] = useFileUploadMutation()
  const [deleteFile] = useFileDeleteMutation()
  const [lazyFileGet] = useLazyFileGetQuery()
  const [fileUrls, setFileUrls] = useState<{ [key: string]: string }>({})
  const [replacingIndex, setReplacingIndex] = useState<number | null>(null)
  const replaceInputRef = React.useRef<HTMLInputElement>(null)
  const replaceInputId = useId()

  const fileUrlsRef = React.useRef(fileUrls)
  useEffect(() => {
    fileUrlsRef.current = fileUrls
  }, [fileUrls])

  // Fetches each listed file the component has no address for yet, and records the addresses once they arrive.
  useEffect(() => {
    const loadFileUrls = async () => {
      const urls: { [key: string]: string } = {}
      for (const fileName of fileNames) {
        if (!fileUrlsRef.current[fileName]) {
          const result = await lazyFileGet({ fileName })
          if (result.error) {
            apiErrorAlert(result.error, [404])
            continue
          }
          if (result.data) {
            const blob = result.data as Blob
            const url = URL.createObjectURL(blob)
            urls[fileName] = url
          }
        }
      }
      if (Object.keys(urls).length > 0) {
        setFileUrls((prev: { [key: string]: string }) => ({ ...prev, ...urls }))
      }
    }
    void loadFileUrls()
  }, [fileNames, lazyFileGet])

  useEffect(() => {
    return () => {
      // Cleanup all object URLs on unmount
      Object.values(fileUrlsRef.current).forEach((url) => {
        if (typeof url === 'string' && url.startsWith('blob:')) {
          URL.revokeObjectURL(url)
        }
      })
    }
  }, [])

  const handleFileChange = async (e: React.ChangeEvent<HTMLInputElement>) => {
    const files = Array.from(e.target.files || [])
    if (files.length === 0 || !canUpload) return

    const newFileNames = [...fileNames]
    for (const file of files) {
      if (file.size > maxBytes) {
        errorAlert({ text: t('file.tooLarge', { max: formatMegabytes(maxBytes) }) || `File is too large. You can only upload files up to ${formatMegabytes(maxBytes)} MB.` })
        continue
      }

      const res = await uploadFile({ file })
      if (res.error) {
        apiErrorAlert(res.error)
        continue
      }
      if (res.data) {
        newFileNames.push(res.data.fileName)
        const url = URL.createObjectURL(file)
        setFileUrls((prev: { [key: string]: string }) => ({ ...prev, [res.data!.fileName]: url }))
      }
    }
    onFilesChanged(newFileNames)
    e.target.value = ''
  }

  const handleReplaceClick = (index: number) => {
    if (!canUpload) return
    setReplacingIndex(index)
    setTimeout(() => {
      replaceInputRef.current?.click()
    }, 0)
  }

  const handleReplaceChange = async (e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0]
    if (!file || replacingIndex === null || !canUpload) return

    if (file.size > maxBytes) {
      errorAlert({ text: t('file.tooLarge', { max: formatMegabytes(maxBytes) }) || `File is too large. You can only upload files up to ${formatMegabytes(maxBytes)} MB.` })
      e.target.value = ''
      return
    }

    const oldFileName = fileNames[replacingIndex]
    const res = await uploadFile({ file })
    if (res.error) {
      apiErrorAlert(res.error)
    }
    if (res.data) {
      if (forceDelete && oldFileName) {
        await deleteFile({ fileName: oldFileName })
      }
      const newFileNames = [...fileNames]
      newFileNames[replacingIndex] = res.data.fileName
      onFilesChanged(newFileNames)

      const url = URL.createObjectURL(file)
      setFileUrls((prev: { [key: string]: string }) => ({ ...prev, [res.data!.fileName]: url }))

      if (fileUrls[oldFileName]?.startsWith('blob:')) {
        URL.revokeObjectURL(fileUrls[oldFileName])
      }
    }
    setReplacingIndex(null)
    e.target.value = ''
  }

  const handleRemove = async (index: number) => {
    const fileNameToRemove = fileNames[index]
    const result = await confirmDeleteAlert({
      titleText: t('file.deleteTitle') || 'Delete File',
      text: t('file.deleteConfirm') || 'Are you sure you want to delete this file?',
    })

    if (result.isConfirmed) {
      if (forceDelete) {
        await deleteFile({ fileName: fileNameToRemove })
      }
      const newFileNames = [...fileNames]
      newFileNames.splice(index, 1)
      onFilesChanged(newFileNames)

      if (fileUrls[fileNameToRemove]) {
        URL.revokeObjectURL(fileUrls[fileNameToRemove])
        const newUrls = { ...fileUrls }
        delete newUrls[fileNameToRemove]
        setFileUrls(newUrls)
      }
    }
  }

  return (
    <div className="space-y-4">
      {label && (
        <label htmlFor={inputId} className="label form-label">
          {label}
        </label>
      )}

      <div className="grid grid-cols-2 gap-4 sm:grid-cols-3 md:grid-cols-4">
        <ReactSortable
          list={fileNames.map((name) => ({ id: name, name }))}
          setList={(newList) => onFilesChanged(newList.map((item) => item.name))}
          className="contents"
          animation={200}
          ghostClass="opacity-50"
        >
          {fileNames.map((fileName, index) => (
            <div key={fileName} className="group relative aspect-square cursor-move overflow-hidden rounded-lg border border-border bg-surface-2">
              {fileUrls[fileName] ? (
                <Image src={fileUrls[fileName]} alt="" width={1} height={1} unoptimized className="h-full w-full object-contain" />
              ) : (
                <div className="flex h-full w-full items-center justify-center">
                  <Loader2 className="h-6 w-6 animate-spin text-primary" />
                </div>
              )}
              <div className="absolute inset-0 flex items-center justify-center gap-2 bg-black/40 opacity-0 transition-opacity group-hover:opacity-100">
                {canUpload && (
                  <IconButton
                    variant="info"
                    size="sm"
                    rounded="full"
                    icon={<Pencil className="h-4 w-4" />}
                    onClick={(e) => {
                      e.stopPropagation()
                      handleReplaceClick(index)
                    }}
                    title={t('common.edit') || 'Edit'}
                  />
                )}
                <IconButton
                  variant="danger"
                  size="sm"
                  rounded="full"
                  icon={<Trash2 className="h-4 w-4" />}
                  onClick={(e) => {
                    e.stopPropagation()
                    handleRemove(index)
                  }}
                  title={t('common.delete') || 'Delete'}
                />
              </div>
            </div>
          ))}
        </ReactSortable>

        {canUpload ? (
          <label
            htmlFor={inputId}
            className={cn(
              'flex aspect-square cursor-pointer flex-col items-center justify-center rounded-lg border-2 border-dashed border-border transition-colors hover:border-primary hover:bg-primary/5',
              isUploading && 'pointer-events-none opacity-50',
            )}
          >
            {isUploading ? (
              <Loader2 className="h-8 w-8 animate-spin text-primary" />
            ) : (
              <>
                <Plus className="mb-2 h-8 w-8 text-subtle-foreground" />
                <span className="text-xs text-subtle-foreground">{t('file.upload') || 'File Upload'}</span>
              </>
            )}
            <input id={inputId} type="file" multiple accept={accept} className="hidden" onChange={handleFileChange} disabled={isUploading} />
            <input id={replaceInputId} ref={replaceInputRef} type="file" accept={accept} className="hidden" onChange={handleReplaceChange} disabled={isUploading} />
          </label>
        ) : (
          <div className="flex aspect-square flex-col items-center justify-center gap-2 rounded-lg border-2 border-dashed border-border bg-surface-2 p-3 text-center">
            <Lock className="h-6 w-6 text-muted-foreground" aria-hidden="true" />
            <span className="text-xs break-words text-muted-foreground">{uploadNotPermitted}</span>
          </div>
        )}
      </div>
    </div>
  )
}
