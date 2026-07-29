// Mirrors the query DTOs returned by the .NET slices.

export type RevisionStatus = 'Draft' | 'UnderReview' | 'Approved' | 'Obsolete'

export interface RegisterRow {
  controlledItemId: string
  controlledId: string
  itemType: 'Document' | 'Part'
  title: string
  ownerUserId: string
  approvedRevisionLabel: string | null
  approvedRevisionStatus: RevisionStatus | null
  openRevisionLabel: string | null
  openRevisionStatus: RevisionStatus | null
  revisionCount: number
}

export interface RevisionDetail {
  revisionId: string
  revisionLabel: string
  status: RevisionStatus
  title: string
  changeDescription: string
  authorUserId: string
  approverUserId: string | null
  rejectionReason: string | null
  createdUtc: string
  submittedUtc: string | null
  approvedUtc: string | null
  obsoletedUtc: string | null
  supersededByRevisionId: string | null
  copiedFromRevisionId: string | null
  hasAttachment: boolean
  attachmentFileName: string | null
  attachmentContentType: string | null
  attachmentSizeBytes: number | null
  attachmentInherited: boolean
}

export interface ItemDetail {
  controlledItemId: string
  controlledId: string
  itemType: 'Document' | 'Part'
  title: string
  ownerUserId: string
  currentApprovedRevisionId: string | null
  revisions: RevisionDetail[]
}

export interface PendingApproval {
  controlledItemId: string
  controlledId: string
  itemType: 'Document' | 'Part'
  itemTitle: string
  revisionId: string
  revisionLabel: string
  changeDescription: string
  authorUserId: string
  submittedUtc: string | null
}

export interface SupersededApprovedRevision {
  controlledItemId: string
  controlledId: string
  supersededRevisionId: string
  supersededRevisionLabel: string
  supersededByRevisionId: string
  supersededByRevisionLabel: string
}
