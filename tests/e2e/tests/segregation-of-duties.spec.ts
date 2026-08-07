import { expect, test, type APIRequestContext } from '@playwright/test'
import {
  actAs,
  apiToken,
  approveFromQueue,
  auth,
  openAppAs,
  queueEntry,
  registerItem,
  setupOrg,
  submitOpenRevisionForReview,
  uniqueTitle,
} from './helpers'

async function findRevision(
  request: APIRequestContext,
  token: string,
  title: string,
): Promise<{ controlledItemId: string; revisionId: string }> {
  const register = await (await request.get('/api/register', { headers: auth(token) })).json()
  const row = register.find((entry: { title: string }) => entry.title === title)
  expect(row, `register row for "${title}"`).toBeTruthy()

  const detail = await (
    await request.get(`/api/items/${row.controlledItemId}`, { headers: auth(token) })
  ).json()
  return { controlledItemId: row.controlledItemId, revisionId: detail.revisions[0].revisionId }
}

test('segregation of duties: an author-approver cannot approve their own revision', async ({
  page,
  request,
}) => {
  const org = await setupOrg(request)
  const title = uniqueTitle('Fixture Plate')

  // dave holds Author + Approver. He authors and submits a revision through the UI…
  await openAppAs(page, org, 'dave')
  await registerItem(page, title)
  await submitOpenRevisionForReview(page)

  // …and his own submission never appears in his approval queue.
  await expect(queueEntry(page, title)).toHaveCount(0)

  // The UI refusing to offer the button is not the control — the command is. Straight at the
  // API, dave's self-approval is refused with 422 (segregation of duties, spec §5)…
  const dave = await apiToken(request, org, 'dave')
  const { controlledItemId, revisionId } = await findRevision(request, dave, title)
  const approvePath = `/api/items/${controlledItemId}/revisions/${revisionId}/approve`

  const selfApproval = await request.post(approvePath, { headers: auth(dave), data: {} })
  expect(selfApproval.status()).toBe(422)

  // …a Reviewer without the Approver role is refused with 403 before any 422 can mislead…
  const carol = await apiToken(request, org, 'carol')
  const wrongRole = await request.post(approvePath, { headers: auth(carol), data: {} })
  expect(wrongRole.status()).toBe(403)

  // …and an independent approver succeeds.
  await actAs(page, org, 'bob')
  await approveFromQueue(page, title)
})
