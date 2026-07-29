import { useRef, useState } from 'react'
import { upload } from '../../api/client'
import type { ItemDetail, RevisionDetail } from '../../api/types'

/** Spec §7 `AttachRevisionDocument` — only ever offered on a Draft revision. */
export function AttachDocument({
  item,
  revision,
  onChanged,
  onError,
}: {
  item: ItemDetail
  revision: RevisionDetail
  onChanged: () => void
  onError: (error: unknown) => void
}) {
  const input = useRef<HTMLInputElement>(null)
  const [busy, setBusy] = useState(false)

  const send = async (file: File) => {
    setBusy(true)
    try {
      await upload(`/api/items/${item.controlledItemId}/revisions/${revision.revisionId}/attachment`, file)
      onChanged()
    } catch (error) {
      onError(error)
    } finally {
      setBusy(false)
      if (input.current) input.current.value = ''
    }
  }

  return (
    <div className="attach">
      <label>
        Attach a document to draft revision <span className="rev">{revision.revisionLabel}</span>
        <input
          ref={input}
          type="file"
          disabled={busy}
          onChange={(event) => {
            const file = event.target.files?.[0]
            if (file) void send(file)
          }}
        />
      </label>
      {revision.hasAttachment && revision.attachmentInherited && (
        <p className="muted small">
          Currently inheriting <strong>{revision.attachmentFileName}</strong> from the revision this was copied
          from. Uploading here replaces it for this revision only.
        </p>
      )}
    </div>
  )
}
