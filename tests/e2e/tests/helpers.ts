import { expect, type APIRequestContext, type Locator, type Page } from '@playwright/test'

/** Titles are unique per run so specs sharing one event store never read each other's rows. */
export function uniqueTitle(prefix: string): string {
  return `${prefix} ${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`
}

export async function openApp(page: Page): Promise<void> {
  await page.goto('/')
  await expect(page.getByRole('heading', { name: 'AS9100 Controlled Item Register' })).toBeVisible()
  // The app boots as alice; the first register query completing means her token is live.
  await expect(page.locator('.persona.active')).toContainText('alice')
}

/**
 * Switches persona and waits for the refresh it triggers to complete. The superseded query is
 * the last of the three the app refires, so its response means the new token is in force and
 * every list on screen belongs to this persona.
 */
export async function actAs(page: Page, userId: string): Promise<void> {
  const button = page.locator('.persona', { hasText: userId })
  if ((await button.getAttribute('class'))?.includes('active')) return

  const refreshed = page.waitForResponse(
    (response) => response.url().includes('/api/internal/superseded') && response.ok(),
  )
  await button.click()
  await refreshed
}

/** The item-detail panel — the only panel with a `.detail-header`. */
export function detailPanel(page: Page): Locator {
  return page.locator('section.panel').filter({ has: page.locator('.detail-header') })
}

export function registerRow(page: Page, title: string): Locator {
  return page.locator('table.register tbody tr').filter({ hasText: title })
}

export function queueEntry(page: Page, title: string): Locator {
  return page.locator('.queue li').filter({ hasText: title })
}

/** Registers a controlled item and waits for its detail panel to open. */
export async function registerItem(
  page: Page,
  title: string,
  itemType: 'Document' | 'Part' = 'Document',
  reason?: string,
): Promise<void> {
  await page.locator('select').selectOption(itemType)
  await page.getByPlaceholder('Title, e.g. Quality Manual').fill(title)
  if (reason) await page.getByPlaceholder(/Reason for change/).fill(reason)
  await page.getByRole('button', { name: 'Register controlled item' }).click()
  await expect(detailPanel(page)).toContainText(title)
}

export async function submitOpenRevisionForReview(page: Page): Promise<void> {
  await detailPanel(page)
    .getByRole('button', { name: /^Submit .+ for review$/ })
    .click()
  await expect(detailPanel(page)).toContainText('UnderReview')
}

/** Approves the queue entry for `title` as the currently signed-in approver. */
export async function approveFromQueue(page: Page, title: string): Promise<void> {
  await queueEntry(page, title).getByRole('button', { name: 'Approve' }).click()
  await expect(queueEntry(page, title)).toHaveCount(0)
}

// --- direct API access, for the paths the UI deliberately never offers ---

export async function devToken(
  request: APIRequestContext,
  userId: string,
  roles: string[],
): Promise<string> {
  const response = await request.post('/auth/dev-token', { data: { userId, roles } })
  expect(response.ok()).toBeTruthy()
  return (await response.json()).accessToken as string
}

export function auth(token: string): Record<string, string> {
  return { Authorization: `Bearer ${token}` }
}
