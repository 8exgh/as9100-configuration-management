import { download } from '../../api/client'
import type { ItemDetail as ItemDetailModel, RevisionDetail } from '../../api/types'
import { formatUtc, StatusBadge } from '../../components/StatusBadge'
import { useUserNames } from '../../auth/UserNames'
import { AttachDocument } from '../attachDocument/AttachDocument'
import { CreateRevision } from '../createRevision/CreateRevision'
import { SubmitForReview } from '../submitForReview/SubmitForReview'

/**
 * Spec §9 `GetItemDetail` — the complete ordered revision history. Obsolete revisions stay listed
 * forever; they are never removed (spec §3.5).
 */
export function ItemDetailPanel({
  item,
  onChanged,
  onError,
}: {
  item: ItemDetailModel
  onChanged: () => void
  onError: (error: unknown) => void
}) {
  const { nameOf } = useUserNames()
  const openRevision = item.revisions.find((revision) => revision.status === 'Draft' || revision.status === 'UnderReview')

  return (
    <section className="panel">
      <header className="detail-header">
        <div>
          <h2>
            <span className="mono">{item.controlledId}</span> {item.title}
          </h2>
          <p className="muted">
            {item.itemType} · owner {nameOf(item.ownerUserId)} · {item.revisions.length} revision
            {item.revisions.length === 1 ? '' : 's'}
          </p>
        </div>
        <div className="detail-actions">
          <CreateRevision item={item} onChanged={onChanged} onError={onError} />
          {openRevision?.status === 'Draft' && (
            <SubmitForReview item={item} revision={openRevision} onChanged={onChanged} onError={onError} />
          )}
        </div>
      </header>

      {openRevision?.status === 'Draft' && (
        <AttachDocument item={item} revision={openRevision} onChanged={onChanged} onError={onError} />
      )}

      <div className="scroll-x">
        <table className="revisions">
          <thead>
            <tr>
              <th>Rev</th>
              <th>Status</th>
              <th>Change description</th>
              <th>Author</th>
              <th>Approver</th>
              <th>Created</th>
              <th>Submitted</th>
              <th>Approved</th>
              <th>Obsoleted</th>
              <th>Attachment</th>
            </tr>
          </thead>
          <tbody>
            {item.revisions.map((revision) => (
              <RevisionRow
                key={revision.revisionId}
                item={item}
                revision={revision}
                isCurrent={revision.revisionId === item.currentApprovedRevisionId}
                onError={onError}
              />
            ))}
          </tbody>
        </table>
      </div>
    </section>
  )
}

function RevisionRow({
  item,
  revision,
  isCurrent,
  onError,
}: {
  item: ItemDetailModel
  revision: RevisionDetail
  isCurrent: boolean
  onError: (error: unknown) => void
}) {
  const { nameOf } = useUserNames()
  const fetchAttachment = async () => {
    try {
      await download(
        `/api/items/${item.controlledItemId}/revisions/${revision.revisionId}/attachment`,
        revision.attachmentFileName ?? 'attachment',
      )
    } catch (error) {
      onError(error)
    }
  }

  return (
    <tr className={revision.status === 'Obsolete' ? 'obsolete' : undefined}>
      <td>
        <span className="rev">{revision.revisionLabel}</span>
        {isCurrent && <span className="current-marker" title="Current approved revision"> ●</span>}
      </td>
      <td><StatusBadge status={revision.status} /></td>
      <td>
        {revision.changeDescription || <span className="muted">—</span>}
        {revision.rejectionReason && <div className="rejection">Rejected: {revision.rejectionReason}</div>}
      </td>
      <td>{nameOf(revision.authorUserId)}</td>
      <td>{revision.approverUserId ? nameOf(revision.approverUserId) : <span className="muted">—</span>}</td>
      <td className="mono small">{formatUtc(revision.createdUtc)}</td>
      <td className="mono small">{formatUtc(revision.submittedUtc)}</td>
      <td className="mono small">{formatUtc(revision.approvedUtc)}</td>
      <td className="mono small">{formatUtc(revision.obsoletedUtc)}</td>
      <td>
        {revision.hasAttachment ? (
          <button type="button" className="link" onClick={fetchAttachment}>
            {revision.attachmentFileName}
            {revision.attachmentInherited && <span className="muted"> (inherited)</span>}
          </button>
        ) : (
          <span className="muted">—</span>
        )}
      </td>
    </tr>
  )
}
