import { expect, test } from '@playwright/test'
import {
  actAs,
  approveFromQueue,
  detailPanel,
  openApp,
  queueEntry,
  registerItem,
  registerRow,
  submitOpenRevisionForReview,
  uniqueTitle,
} from './helpers'

test('author registers, attaches, submits; approver approves; register shows the approved revision', async ({
  page,
}) => {
  const title = uniqueTitle('Quality Manual')

  await openApp(page)

  // alice (Author) registers a document — the controlled ID is system-assigned.
  await registerItem(page, title, 'Document', 'Initial issue for e2e.')
  await expect(detailPanel(page)).toContainText(/DOC-\d+/)
  await expect(detailPanel(page)).toContainText('Draft')

  // She attaches a document to the draft revision A.
  await detailPanel(page)
    .locator('input[type=file]')
    .setInputFiles({
      name: 'quality-manual.pdf',
      mimeType: 'application/pdf',
      buffer: Buffer.from('%PDF-1.4 e2e fixture attachment'),
    })
  await expect(detailPanel(page)).toContainText('quality-manual.pdf')

  // Draft → UnderReview.
  await submitOpenRevisionForReview(page)

  // bob (Approver) finds it in his queue and approves.
  await actAs(page, 'bob')
  await expect(queueEntry(page, title)).toContainText('by alice')
  await approveFromQueue(page, title)

  // The register now lists revision A as the current approved revision.
  await expect(registerRow(page, title)).toContainText('Approved')
  await expect(registerRow(page, title).locator('.rev').first()).toHaveText('A')
})

test('approver rejects with a reason; the revision returns to Draft for rework and resubmission', async ({
  page,
}) => {
  const title = uniqueTitle('Wing Bracket')
  const reason = 'Missing torque spec on fastener callout.'

  await openApp(page)
  await registerItem(page, title, 'Part')
  await expect(detailPanel(page)).toContainText(/PRT-\d+/)
  await submitOpenRevisionForReview(page)

  // bob rejects, and a reason is mandatory.
  await actAs(page, 'bob')
  const entry = queueEntry(page, title)
  await entry.getByRole('button', { name: 'Reject' }).click()
  await expect(entry.getByRole('button', { name: 'Confirm reject' })).toBeDisabled()
  await entry.getByPlaceholder(/Reason for rejection/).fill(reason)
  await entry.getByRole('button', { name: 'Confirm reject' }).click()
  await expect(entry).toHaveCount(0)

  // Rejection returns the revision to Draft (spec §10): alice sees the reason verbatim on
  // revision A, which is open for rework — so no new revision can be started.
  await actAs(page, 'alice')
  await registerRow(page, title).click()
  await expect(detailPanel(page)).toContainText(`Rejected: ${reason}`)
  await expect(detailPanel(page).locator('tbody tr')).toHaveCount(1)
  await expect(detailPanel(page).locator('tbody tr .badge')).toHaveText('Draft')
  await expect(
    detailPanel(page).getByRole('button', { name: 'Create next revision' }),
  ).toBeDisabled()

  // She reworks and resubmits the same revision, and this time bob approves it.
  await submitOpenRevisionForReview(page)
  await actAs(page, 'bob')
  await approveFromQueue(page, title)
  await expect(registerRow(page, title)).toContainText('Approved')
})

test('approving revision B supersedes A, and the background processor obsoletes it', async ({
  page,
}) => {
  const title = uniqueTitle('Process Spec')

  await openApp(page)
  await registerItem(page, title)
  await submitOpenRevisionForReview(page)
  await actAs(page, 'bob')
  await approveFromQueue(page, title)

  // alice raises revision B against the approved item and submits it.
  await actAs(page, 'alice')
  await registerRow(page, title).click()
  await detailPanel(page).getByRole('button', { name: 'Create next revision' }).click()
  await submitOpenRevisionForReview(page)

  await actAs(page, 'bob')
  await approveFromQueue(page, title)

  // Back on the item: B is current, and A — superseded — is auto-obsoleted within a tick or
  // two of the server-side processor. The obsolete row stays in the history forever.
  await actAs(page, 'alice')
  await registerRow(page, title).click()
  await expect(detailPanel(page)).toContainText('Obsolete')
  await expect(detailPanel(page).locator('.current-marker')).toHaveCount(1)

  const currentRow = detailPanel(page)
    .locator('tbody tr')
    .filter({ has: page.locator('.current-marker') })
  await expect(currentRow.locator('.rev')).toHaveText('B')
  await expect(registerRow(page, title).locator('.rev').first()).toHaveText('B')
})
