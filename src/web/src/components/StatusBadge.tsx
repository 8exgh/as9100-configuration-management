import type { RevisionStatus } from '../api/types'

export function StatusBadge({ status }: { status: RevisionStatus }) {
  return <span className={`badge badge-${status.toLowerCase()}`}>{status}</span>
}

export function formatUtc(value: string | null): string {
  if (!value) return '—'
  return new Date(value).toISOString().replace('T', ' ').slice(0, 19) + 'Z'
}
