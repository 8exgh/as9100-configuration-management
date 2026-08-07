import { expect, test } from '@playwright/test'
import { PASSWORD, actAs, setupOrg } from './helpers'

/**
 * The multi-tenant front door, driven entirely through the UI: an organization self-registers
 * with its first administrator, the administrator creates an account with roles, and that
 * account signs in. Also pins the lock-out guard — the last administrator cannot demote
 * themselves.
 */
test('an organization self-registers; its admin creates accounts, assigns roles, and cannot demote the last admin', async ({
  page,
}) => {
  const suffix = `${Date.now().toString(36)}${Math.random().toString(36).slice(2, 6)}`
  const orgName = `Acme Aerospace ${suffix}`
  const adminEmail = `grace-${suffix}@e2e.local`
  const patEmail = `pat-${suffix}@e2e.local`

  // Self-register a new organization; the submitter lands signed in as its administrator.
  await page.goto('/')
  await page.getByRole('tab', { name: 'Create organization' }).click()
  await page.getByLabel('Organization name').fill(orgName)
  await page.getByLabel('Your name').fill('Grace Admin')
  await page.getByLabel('Email').fill(adminEmail)
  await page.getByLabel('Password').fill(PASSWORD)
  await page.locator('form button[type=submit]').click()

  await expect(page.locator('.session-user strong')).toHaveText('Grace Admin')
  await expect(page.locator('.app-header')).toContainText(orgName)
  await expect(page.locator('.session-user .roles')).toHaveText('Admin')

  // The admin creates an account holding two roles.
  await page.getByRole('button', { name: 'Users' }).click()
  await page.getByPlaceholder('Full name').fill('Pat Author')
  await page.getByPlaceholder('Email').fill(patEmail)
  await page.getByPlaceholder(/^Password/).fill(PASSWORD)
  await page.locator('.create-user .role-check', { hasText: 'Reviewer' }).locator('input').check()
  await page.getByRole('button', { name: 'Create account' }).click()

  const patRow = page.locator('table.users tbody tr', { hasText: 'Pat Author' })
  await expect(patRow).toBeVisible()
  await expect(patRow.locator('.role-check', { hasText: 'Author' }).locator('input')).toBeChecked()
  await expect(patRow.locator('.role-check', { hasText: 'Reviewer' }).locator('input')).toBeChecked()
  await expect(patRow.locator('.role-check', { hasText: 'Approver' }).locator('input')).not.toBeChecked()

  // Editing an existing account's roles: Grace grants herself Author…
  const ownRow = page.locator('table.users tbody tr', { hasText: 'Grace Admin' })
  await ownRow.locator('.role-check', { hasText: 'Author' }).locator('input').click()
  await expect(ownRow.locator('.role-check', { hasText: 'Author' }).locator('input')).toBeChecked()

  // …but the lock-out guard refuses to take Admin from the last enabled administrator. The
  // checkbox is controlled state, so the refused click never changes it — click, not uncheck.
  await ownRow.locator('.role-check', { hasText: 'Admin' }).locator('input').click()
  await expect(page.locator('.error')).toContainText('last administrator')
  await expect(ownRow.locator('.role-check', { hasText: 'Admin' }).locator('input')).toBeChecked()

  // The new account signs in and sees the register — but not the admin surface.
  await page.getByRole('button', { name: 'Sign out' }).click()
  await page.getByLabel('Email').fill(patEmail)
  await page.getByLabel('Password').fill(PASSWORD)
  await page.locator('form button[type=submit]').click()

  await expect(page.locator('.session-user strong')).toHaveText('Pat Author')
  await expect(page.locator('.session-user .roles')).toHaveText('Author + Reviewer')
  await expect(page.getByRole('heading', { name: 'Register', exact: true })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Users' })).toHaveCount(0)
})

/**
 * Tenant isolation, end to end: two organizations register items with the same title; neither
 * ever sees the other's rows, and their per-type controlled IDs advance independently — each
 * org's first document is DOC-000001.
 */
test('organizations are isolated: same-titled items, separate registers, independent controlled IDs', async ({
  page,
  request,
}) => {
  const title = 'Shared Quality Manual'

  const first = await setupOrg(request)
  const second = await setupOrg(request)

  await page.goto('/')
  await actAs(page, first, 'alice')
  await page.locator('select').selectOption('Document')
  await page.getByPlaceholder('Title, e.g. Quality Manual').fill(title)
  await page.getByRole('button', { name: 'Register controlled item' }).click()
  await expect(page.locator('table.register tbody tr', { hasText: title })).toContainText('DOC-000001')

  await actAs(page, second, 'alice')
  await expect(page.getByText('No controlled items yet')).toBeVisible()

  await page.locator('select').selectOption('Document')
  await page.getByPlaceholder('Title, e.g. Quality Manual').fill(title)
  await page.getByRole('button', { name: 'Register controlled item' }).click()
  const row = page.locator('table.register tbody tr', { hasText: title })
  await expect(row).toHaveCount(1)
  await expect(row).toContainText('DOC-000001')
})
