import { useState } from 'react'
import { command } from '../../api/client'
import type { PendingApproval } from '../../api/types'
import { formatUtc } from '../../components/StatusBadge'
import { useUserNames } from '../../auth/UserNames'

/**
 * Spec §9 `GetPendingMyApproval` plus the approve/reject commands.
 *
 * The query already excludes revisions the signed-in user authored, so this list only ever offers
 * approvals that will actually succeed — self-approval is refused at the command with 422, and the
 * UI should not present a button that leads there.
 */
export function ApprovalQueue({
  pending,
  onChanged,
  onError,
}: {
  pending: PendingApproval[]
  onChanged: () => void
  onError: (error: unknown) => void
}) {
  if (pending.length === 0) {
    return <p className="empty">Nothing is waiting on you.</p>
  }

  return (
    <ul className="queue">
      {pending.map((entry) => (
        <QueueEntry key={entry.revisionId} entry={entry} onChanged={onChanged} onError={onError} />
      ))}
    </ul>
  )
}

function QueueEntry({
  entry,
  onChanged,
  onError,
}: {
  entry: PendingApproval
  onChanged: () => void
  onError: (error: unknown) => void
}) {
  const { nameOf } = useUserNames()
  const [busy, setBusy] = useState(false)
  const [rejecting, setRejecting] = useState(false)
  const [reason, setReason] = useState('')

  const run = async (action: () => Promise<unknown>) => {
    setBusy(true)
    try {
      await action()
      setRejecting(false)
      setReason('')
      onChanged()
    } catch (error) {
      onError(error)
    } finally {
      setBusy(false)
    }
  }

  const base = `/api/items/${entry.controlledItemId}/revisions/${entry.revisionId}`

  return (
    <li>
      <div className="queue-head">
        <span className="mono">{entry.controlledId}</span> <span className="rev">{entry.revisionLabel}</span>
        <span className="muted"> — {entry.itemTitle}</span>
      </div>
      <div className="muted small">
        by {nameOf(entry.authorUserId)} · submitted {formatUtc(entry.submittedUtc)}
      </div>
      {entry.changeDescription && <div className="change-desc">{entry.changeDescription}</div>}

      {rejecting ? (
        <div className="row">
          <input
            autoFocus
            value={reason}
            onChange={(event) => setReason(event.target.value)}
            placeholder="Reason for rejection (required)"
          />
          <button
            type="button"
            className="danger"
            disabled={busy || reason.trim() === ''}
            onClick={() => void run(() => command(`${base}/reject`, { reason }))}
          >
            Confirm reject
          </button>
          <button type="button" className="link" onClick={() => setRejecting(false)}>
            Cancel
          </button>
        </div>
      ) : (
        <div className="row">
          <button
            type="button"
            className="primary"
            disabled={busy}
            onClick={() => void run(() => command(`${base}/approve`))}
          >
            Approve
          </button>
          <button type="button" className="danger" disabled={busy} onClick={() => setRejecting(true)}>
            Reject
          </button>
        </div>
      )}
    </li>
  )
}
