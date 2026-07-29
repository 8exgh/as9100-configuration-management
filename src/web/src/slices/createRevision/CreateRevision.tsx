import { useState } from 'react'
import { command } from '../../api/client'
import type { ItemDetail } from '../../api/types'

/**
 * Spec §7 `CreateRevision`. Disabled while a revision is still open, because the command would
 * come back 409 — the UI should not offer an action the write model will refuse.
 */
export function CreateRevision({
  item,
  onChanged,
  onError,
}: {
  item: ItemDetail
  onChanged: () => void
  onError: (error: unknown) => void
}) {
  const [busy, setBusy] = useState(false)
  const openRevision = item.revisions.find((revision) => revision.status === 'Draft' || revision.status === 'UnderReview')

  const create = async () => {
    setBusy(true)
    try {
      await command(`/api/items/${item.controlledItemId}/revisions`, {})
      onChanged()
    } catch (error) {
      onError(error)
    } finally {
      setBusy(false)
    }
  }

  return (
    <button
      type="button"
      className="secondary"
      disabled={busy || openRevision !== undefined}
      title={openRevision ? `Revision ${openRevision.revisionLabel} is still ${openRevision.status}` : undefined}
      onClick={create}
    >
      Create next revision
    </button>
  )
}
