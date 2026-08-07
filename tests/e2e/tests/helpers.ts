import { expect, type APIRequestContext, type Locator, type Page } from '@playwright/test'

/** Titles are unique per run so specs sharing one stack never read each other's rows. */
export function uniqueTitle(prefix: string): string {
  return `${prefix} ${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`
}

export const PASSWORD = 'e2e-password-123'

export type PersonaKey = 'erin' | 'alice' | 'bob' | 'carol' | 'dave'

/**
 * The personas of spec §5, now as real accounts: alice authors, bob approves, carol reviews,
 * dave holds both roles so his self-approval is refusable, and erin is the administrator the
 * organization was registered with.
 */
const PERSONA_ROLES: Record<Exclude<PersonaKey, 'erin'>, string[]> = {
  alice: ['Author'],
  bob: ['Approver'],
  carol: ['Reviewer'],
  dave: ['Author', 'Approver'],
}

export interface OrgUser {
  name: string
  email: string
  roles: string[]
}

export interface Org {
  organizationName: string
  password: string
  users: Record<PersonaKey, OrgUser>
}

export function auth(token: string): Record<string, string> {
  return { Authorization: `Bearer ${token}` }
}

/**
 * Registers a fresh organization through the real self-registration endpoint and seeds the four
 * personas through the real admin API. Each spec gets its own organization, so multi-tenancy is
 * exercised constantly: every register, queue and detail view a spec reads is tenant-scoped.
 */
export async function setupOrg(
  request: APIRequestContext,
  options: { organizationName?: string; displayNames?: Partial<Record<PersonaKey, string>> } = {},
): Promise<Org> {
  const suffix = `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`
  const organizationName = options.organizationName ?? `E2E Org ${suffix}`
  const nameOf = (key: PersonaKey) => options.displayNames?.[key] ?? key

  const registered = await request.post('/auth/register-organization', {
    data: {
      organizationName,
      adminName: nameOf('erin'),
      email: `erin-${suffix}@e2e.local`,
      password: PASSWORD,
    },
  })
  expect(registered.ok(), 'organization self-registration').toBeTruthy()
  const adminToken = (await registered.json()).accessToken as string

  const users = {
    erin: { name: nameOf('erin'), email: `erin-${suffix}@e2e.local`, roles: ['Admin'] },
  } as Record<PersonaKey, OrgUser>

  for (const [key, roles] of Object.entries(PERSONA_ROLES) as [Exclude<PersonaKey, 'erin'>, string[]][]) {
    const email = `${key}-${suffix}@e2e.local`
    const created = await request.post('/api/admin/users', {
      headers: auth(adminToken),
      data: { name: nameOf(key), email, password: PASSWORD, roles },
    })
    expect(created.ok(), `create ${key}`).toBeTruthy()
    users[key] = { name: nameOf(key), email, roles }
  }

  return { organizationName, password: PASSWORD, users }
}

/** A bearer token for a persona, straight from the login endpoint — for direct API calls. */
export async function apiToken(request: APIRequestContext, org: Org, who: PersonaKey): Promise<string> {
  const response = await request.post('/auth/login', {
    data: { email: org.users[who].email, password: org.password },
  })
  expect(response.ok(), `login as ${who}`).toBeTruthy()
  return (await response.json()).accessToken as string
}

/** Fills the sign-in form and waits for the signed-in app's first refresh to land. */
async function signIn(page: Page, org: Org, who: PersonaKey): Promise<void> {
  await expect(page.getByRole('tab', { name: 'Sign in' })).toBeVisible()
  await page.getByLabel('Email').fill(org.users[who].email)
  await page.getByLabel('Password').fill(org.password)

  // The superseded query is the last of the three the app fires on sign-in, so its response
  // means every list on screen belongs to this persona.
  const refreshed = page.waitForResponse(
    (response) => response.url().includes('/api/internal/superseded') && response.ok(),
  )
  await page.locator('form button[type=submit]').click()
  await refreshed
  await expect(page.locator('.session-user strong')).toHaveText(org.users[who].name)
}

/** Opens the app signed in as a persona. */
export async function openAppAs(page: Page, org: Org, who: PersonaKey): Promise<void> {
  await page.goto('/')
  await signIn(page, org, who)
}

/** Switches persona by signing out and back in — the app has exactly one session at a time. */
export async function actAs(page: Page, org: Org, who: PersonaKey): Promise<void> {
  const current = page.locator('.session-user strong')
  if ((await current.count()) > 0) {
    // Same display name is not enough — specs hop between organizations whose personas share
    // names, so the header must also show this org before the switch can be skipped.
    const sameOrg = (await page.locator('.app-header').getByText(org.organizationName).count()) > 0
    if (sameOrg && (await current.textContent()) === org.users[who].name) return
    await page.getByRole('button', { name: 'Sign out' }).click()
  }
  await signIn(page, org, who)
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
