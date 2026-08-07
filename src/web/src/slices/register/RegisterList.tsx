import type { RegisterRow } from '../../api/types'
import { useUserNames } from '../../auth/UserNames'
import { StatusBadge } from '../../components/StatusBadge'

/** Spec §9 `GetRegister` — the controlled item register. */
export function RegisterList({
  rows,
  selectedId,
  onSelect,
}: {
  rows: RegisterRow[]
  selectedId: string | null
  onSelect: (controlledItemId: string) => void
}) {
  const { nameOf } = useUserNames()
  if (rows.length === 0) {
    return <p className="empty">No controlled items yet. Register one to get started.</p>
  }

  return (
    <div className="scroll-x">
      <table className="register">
        <thead>
          <tr>
            <th>Controlled ID</th>
            <th>Type</th>
            <th>Title</th>
            <th>Owner</th>
            <th>Current</th>
            <th>In flight</th>
          </tr>
        </thead>
        <tbody>
          {rows.map((row) => (
            <tr
              key={row.controlledItemId}
              className={row.controlledItemId === selectedId ? 'selected' : undefined}
              onClick={() => onSelect(row.controlledItemId)}
            >
              <td className="mono">{row.controlledId}</td>
              <td>{row.itemType}</td>
              <td>{row.title}</td>
              <td>{nameOf(row.ownerUserId)}</td>
              <td>
                {row.approvedRevisionLabel ? (
                  <>
                    <span className="rev">{row.approvedRevisionLabel}</span>{' '}
                    <StatusBadge status={row.approvedRevisionStatus!} />
                  </>
                ) : (
                  <span className="muted">none approved</span>
                )}
              </td>
              <td>
                {row.openRevisionLabel ? (
                  <>
                    <span className="rev">{row.openRevisionLabel}</span>{' '}
                    <StatusBadge status={row.openRevisionStatus!} />
                  </>
                ) : (
                  <span className="muted">—</span>
                )}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
