import { useState, type FormEvent } from 'react'
import { useAuth } from './AuthContext'

type Mode = 'sign-in' | 'register'

/**
 * The unauthenticated surface: sign in to an existing organization, or self-register a new one —
 * which creates the organization and its first administrator account in one step.
 */
export function AuthGate() {
  const { signIn, registerOrganization } = useAuth()
  const [mode, setMode] = useState<Mode>('sign-in')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const [organizationName, setOrganizationName] = useState('')
  const [name, setName] = useState('')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')

  const submit = async (event: FormEvent) => {
    event.preventDefault()
    setBusy(true)
    setError(null)
    try {
      if (mode === 'sign-in') await signIn(email, password)
      else await registerOrganization(organizationName, name, email, password)
    } catch (thrown) {
      setError(thrown instanceof Error ? thrown.message : String(thrown))
    } finally {
      setBusy(false)
    }
  }

  const switchMode = (next: Mode) => {
    setMode(next)
    setError(null)
  }

  return (
    <div className="auth-page">
      <div className="auth-card panel">
        <h1>AS9100 Controlled Item Register</h1>
        <p className="muted small">Configuration management: identification, revision control, status accounting.</p>

        <div className="auth-tabs" role="tablist">
          <button
            type="button"
            role="tab"
            aria-selected={mode === 'sign-in'}
            className={mode === 'sign-in' ? 'auth-tab active' : 'auth-tab'}
            onClick={() => switchMode('sign-in')}
          >
            Sign in
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={mode === 'register'}
            className={mode === 'register' ? 'auth-tab active' : 'auth-tab'}
            onClick={() => switchMode('register')}
          >
            Create organization
          </button>
        </div>

        {error && (
          <div className="error" role="alert">
            {error}
          </div>
        )}

        <form className="stack" onSubmit={submit}>
          {mode === 'register' && (
            <>
              <label className="field">
                Organization name
                <input
                  value={organizationName}
                  onChange={(event) => setOrganizationName(event.target.value)}
                  placeholder="e.g. Orbital Machining Ltd."
                  required
                />
              </label>
              <label className="field">
                Your name
                <input value={name} onChange={(event) => setName(event.target.value)} placeholder="Full name" required />
              </label>
            </>
          )}

          <label className="field">
            Email
            <input
              type="email"
              value={email}
              onChange={(event) => setEmail(event.target.value)}
              autoComplete="username"
              required
            />
          </label>
          <label className="field">
            Password
            <input
              type="password"
              value={password}
              onChange={(event) => setPassword(event.target.value)}
              autoComplete={mode === 'sign-in' ? 'current-password' : 'new-password'}
              minLength={mode === 'register' ? 10 : undefined}
              required
            />
          </label>

          <button type="submit" className="primary" disabled={busy}>
            {mode === 'sign-in' ? 'Sign in' : 'Create organization'}
          </button>

          {mode === 'register' && (
            <p className="muted small">
              You become the organization's first administrator, and can create accounts for your team from the Users
              page.
            </p>
          )}
        </form>
      </div>
    </div>
  )
}
