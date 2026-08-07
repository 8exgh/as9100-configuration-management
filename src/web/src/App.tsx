import { useCallback, useEffect, useState } from 'react'
import { OrganizationPanel } from './admin/OrganizationPanel'
import { UsersPage } from './admin/UsersPage'
import { ApiError, getLastEventSequence, query } from './api/client'
import type { ItemDetail, PendingApproval, RegisterRow, SupersededApprovedRevision } from './api/types'
import { AuthGate } from './auth/AuthGate'
import { useAuth } from './auth/AuthContext'
import { OrgLogoProvider, useOrgLogo } from './auth/OrgLogo'
import { UserNamesProvider } from './auth/UserNames'
import { ApprovalQueue } from './slices/approvalQueue/ApprovalQueue'
import { ItemDetailPanel } from './slices/itemDetail/ItemDetail'
import { RegisterItemForm } from './slices/register/RegisterItemForm'
import { RegisterList } from './slices/register/RegisterList'

type View = 'register' | 'users'

export default function App() {
  const { session, ready } = useAuth()

  if (!ready) return null
  if (!session) return <AuthGate />

  return (
    <UserNamesProvider>
      <OrgLogoProvider>
        <SignedInApp key={session.userId} />
      </OrgLogoProvider>
    </UserNamesProvider>
  )
}

function SignedInApp() {
  const { session, signOut, isAdmin } = useAuth()
  const { logoUrl } = useOrgLogo()

  const [view, setView] = useState<View>('register')
  const [register, setRegister] = useState<RegisterRow[]>([])
  const [pending, setPending] = useState<PendingApproval[]>([])
  const [superseded, setSuperseded] = useState<SupersededApprovedRevision[]>([])
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [detail, setDetail] = useState<ItemDetail | null>(null)
  const [error, setError] = useState<string | null>(null)

  const reportError = useCallback((thrown: unknown) => {
    setError(thrown instanceof ApiError ? thrown.friendlyMessage : String(thrown))
  }, [])

  /**
   * Every refresh goes through the API client, which attaches the highest `eventSequence` this
   * session has caused as `minEventSequence` — so the views below always reflect the command that
   * was just issued, with no manual reload and no polling race (spec §9.1).
   */
  const refresh = useCallback(async () => {
    try {
      setRegister(await query<RegisterRow[]>('/api/register'))
      setPending(await query<PendingApproval[]>('/api/queries/pending-my-approval'))
      setSuperseded(await query<SupersededApprovedRevision[]>('/api/internal/superseded'))
      setError(null)
    } catch (thrown) {
      reportError(thrown)
    }
  }, [reportError])

  useEffect(() => {
    void refresh()
  }, [refresh])

  useEffect(() => {
    if (selectedId === null) {
      setDetail(null)
      return
    }
    void (async () => {
      try {
        setDetail(await query<ItemDetail>(`/api/items/${selectedId}`))
      } catch (thrown) {
        reportError(thrown)
      }
    })()
  }, [selectedId, register, reportError])

  // The auto-obsolete processor runs server-side on a ~1s tick. While an item is mid-supersession
  // we poll so the register visibly settles without the user having to reload.
  useEffect(() => {
    if (superseded.length === 0) return
    const timer = setTimeout(() => void refresh(), 1000)
    return () => clearTimeout(timer)
  }, [superseded, refresh])

  const onChanged = useCallback(() => void refresh(), [refresh])

  return (
    <div className="app">
      <header className="app-header">
        <div className="brand">
          {logoUrl && <img className="org-logo" src={logoUrl} alt={`${session!.organizationName} logo`} />}
          <div>
            <h1>AS9100 Controlled Item Register</h1>
            <p className="muted small">
              {session!.organizationName} · read model at event{' '}
              <span className="mono">{getLastEventSequence() ?? '—'}</span>
            </p>
          </div>
        </div>
        <div className="session-bar">
          <div className="session-user">
            <strong>{session!.displayName}</strong>
            <span className="roles">{session!.roles.join(' + ')}</span>
          </div>
          {view === 'users' ? (
            <button type="button" className="secondary" onClick={() => setView('register')}>
              Register
            </button>
          ) : (
            isAdmin && (
              <button type="button" className="secondary" onClick={() => setView('users')}>
                Users
              </button>
            )
          )}
          <button type="button" className="secondary" onClick={signOut}>
            Sign out
          </button>
        </div>
      </header>

      {error && (
        <div className="error" role="alert">
          {error}
          <button type="button" className="link" onClick={() => setError(null)}>
            dismiss
          </button>
        </div>
      )}

      {view === 'users' ? (
        <>
          <OrganizationPanel />
          <UsersPage />
        </>
      ) : (
        <>
          {superseded.length > 0 && (
            <div className="notice">
              Background processor is obsoleting {superseded.length} superseded revision
              {superseded.length === 1 ? '' : 's'}…
            </div>
          )}

          <main className="layout">
            <section className="panel">
              <h2>Register</h2>
              <RegisterItemForm
                onRegistered={(controlledItemId) => {
                  setSelectedId(controlledItemId)
                  void refresh()
                }}
              />
              <RegisterList rows={register} selectedId={selectedId} onSelect={setSelectedId} />
            </section>

            <section className="panel">
              <h2>Pending my approval</h2>
              <ApprovalQueue pending={pending} onChanged={onChanged} onError={reportError} />
            </section>
          </main>

          {detail && <ItemDetailPanel item={detail} onChanged={onChanged} onError={reportError} />}
        </>
      )}
    </div>
  )
}
