import { useState } from 'react'
import { command } from '../../api/client'
import type { ItemDetail, RevisionDetail } from '../../api/types'

/** Spec §7 `SubmitRevisionForReview`: Draft → UnderReview. */
export function SubmitForReview({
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
  const [busy, setBusy] = useState(false)

  const submit = async () => {
    setBusy(true)
    try {
      await command(`/api/items/${item.controlledItemId}/revisions/${revision.revisionId}/submit`)
      onChanged()
    } catch (error) {
      onError(error)
    } finally {
      setBusy(false)
    }
  }

  return (
    <button type="button" className="primary" disabled={busy} onClick={submit}>
      Submit {revision.revisionLabel} for review
    </button>
  )
}
