import { expect, test } from '@playwright/test'
import {
  actAs,
  approveFromQueue,
  detailPanel,
  openAppAs,
  queueEntry,
  registerItem,
  registerRow,
  setupOrg,
  submitOpenRevisionForReview,
} from '../tests/helpers'

/**
 * Not a test — this seeds a fresh stack with representative data and captures the README
 * screenshots. Run it against an empty stack for clean images:
 *
 *   docker compose -f docker-compose.e2e.yml down && \
 *   docker compose -f docker-compose.e2e.yml up --build -d api web
 *   E2E_BASE_URL=http://localhost:8080 npm run screenshots
 */
const shot = (name: string) => `../../docs/screenshots/${name}`

const pdf = (name: string) => ({
  name,
  mimeType: 'application/pdf',
  buffer: Buffer.from(`%PDF-1.4 ${name}`),
})

test('capture README screenshots', async ({ page, request }) => {
  test.setTimeout(300_000)

  const org = await setupOrg(request, {
    organizationName: 'Orbital Machining Ltd.',
    displayNames: {
      erin: 'Erin Vance',
      alice: 'Alice Nguyen',
      bob: 'Bob Ferreira',
      carol: 'Carol Osei',
      dave: 'Dave Kim',
    },
  })
  await openAppAs(page, org, 'alice')

  // Quality Manual: A approved → superseded by B → C in draft. The richest history.
  await registerItem(page, 'Quality Manual', 'Document', 'Initial issue.')
  await detailPanel(page).locator('input[type=file]').setInputFiles(pdf('QM-001-rev-A.pdf'))
  await expect(detailPanel(page)).toContainText('QM-001-rev-A.pdf')
  await submitOpenRevisionForReview(page)
  await actAs(page, org, 'bob')
  await approveFromQueue(page, 'Quality Manual')

  await actAs(page, org, 'alice')
  await registerRow(page, 'Quality Manual').click()
  await detailPanel(page).getByRole('button', { name: 'Create next revision' }).click()
  await submitOpenRevisionForReview(page)
  await actAs(page, org, 'bob')
  await approveFromQueue(page, 'Quality Manual')

  // A few more items so the register reads like a real one.
  await actAs(page, org, 'alice')
  await registerItem(page, 'Torque Calibration Procedure', 'Document', 'Calibration interval change.')
  await submitOpenRevisionForReview(page)
  await actAs(page, org, 'bob')
  await approveFromQueue(page, 'Torque Calibration Procedure')

  await actAs(page, org, 'alice')
  await registerItem(page, 'Anodize Process Spec', 'Document', 'First draft for review.')
  await registerItem(page, 'Wing Bracket Assembly', 'Part', 'Rev A for first article inspection.')
  await submitOpenRevisionForReview(page)

  // Back to the Quality Manual: raise draft C with its own attachment, and wait until the
  // background processor has obsoleted the superseded revision A.
  await registerRow(page, 'Quality Manual').click()
  await detailPanel(page).getByRole('button', { name: 'Create next revision' }).click()
  await detailPanel(page).locator('input[type=file]').setInputFiles(pdf('QM-001-rev-C.pdf'))
  await expect(detailPanel(page)).toContainText('QM-001-rev-C.pdf')
  await expect(detailPanel(page)).toContainText('Obsolete')

  // 1. The register as the author sees it, Quality Manual selected.
  await page.screenshot({ path: shot('register.png'), fullPage: true })

  // 2. The Quality Manual's full revision history, close up.
  await detailPanel(page).screenshot({ path: shot('item-detail.png') })

  // 3. The approver's queue with the Wing Bracket submission waiting.
  await actAs(page, org, 'bob')
  await expect(queueEntry(page, 'Wing Bracket Assembly')).toBeVisible()
  await page.screenshot({ path: shot('approval-queue.png') })
})
