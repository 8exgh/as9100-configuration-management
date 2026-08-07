import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react'
import { authenticatedJson, resetEventSequence, setBearerToken, setOnUnauthorized } from '../api/client'

export interface Session {
  accessToken: string
  userId: string
  displayName: string
  email: string
  roles: string[]
  organizationName: string
}

interface AuthContextValue {
  session: Session | null
  /** True until the stored session (if any) has been validated against the API. */
  ready: boolean
  signIn: (email: string, password: string) => Promise<void>
  registerOrganization: (organizationName: string, adminName: string, email: string, password: string) => Promise<void>
  signOut: () => void
  isAdmin: boolean
}

const AuthContext = createContext<AuthContextValue | null>(null)

const STORAGE_KEY = 'as9100.session'

function loadStored(): Session | null {
  try {
    const raw = localStorage.getItem(STORAGE_KEY)
    return raw ? (JSON.parse(raw) as Session) : null
  } catch {
    return null
  }
}

async function toSession(response: Response): Promise<Session> {
  if (!response.ok) {
    let detail = response.statusText
    try {
      const body = await response.json()
      detail = body.error ?? body.detail ?? detail
    } catch {
      // Non-JSON body.
    }
    if (response.status === 401) detail = 'Wrong email or password.'
    if (response.status === 429) detail = 'Too many attempts. Wait a minute and try again.'
    throw new Error(detail)
  }
  const body = await response.json()
  return {
    accessToken: body.accessToken,
    userId: body.userId,
    displayName: body.displayName,
    email: body.email,
    roles: body.roles,
    organizationName: body.organizationName,
  }
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<Session | null>(null)
  const [ready, setReady] = useState(false)

  const adopt = useCallback((next: Session | null) => {
    setBearerToken(next?.accessToken ?? null)
    resetEventSequence() // event sequences are per-organization; a new session starts fresh
    if (next) localStorage.setItem(STORAGE_KEY, JSON.stringify(next))
    else localStorage.removeItem(STORAGE_KEY)
    setSession(next)
  }, [])

  // Restore the stored session once, revalidating the token against /auth/me — a stale or
  // tampered token lands on the sign-in page instead of a wall of failed queries.
  useEffect(() => {
    const stored = loadStored()
    if (!stored) {
      setReady(true)
      return
    }
    setBearerToken(stored.accessToken)
    void (async () => {
      try {
        const me = await authenticatedJson('/auth/me')
        adopt({ ...stored, displayName: me.displayName, roles: me.roles, organizationName: me.organizationName })
      } catch {
        adopt(null)
      } finally {
        setReady(true)
      }
    })()
  }, [adopt])

  // Any 401 mid-session (an expired token, a disabled account) ends the session.
  useEffect(() => {
    setOnUnauthorized(() => adopt(null))
    return () => setOnUnauthorized(null)
  }, [adopt])

  const signIn = useCallback(
    async (email: string, password: string) => {
      const response = await fetch('/auth/login', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email, password }),
      })
      adopt(await toSession(response))
    },
    [adopt],
  )

  const registerOrganization = useCallback(
    async (organizationName: string, adminName: string, email: string, password: string) => {
      const response = await fetch('/auth/register-organization', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ organizationName, adminName, email, password }),
      })
      adopt(await toSession(response))
    },
    [adopt],
  )

  const signOut = useCallback(() => adopt(null), [adopt])

  const value = useMemo<AuthContextValue>(
    () => ({
      session,
      ready,
      signIn,
      registerOrganization,
      signOut,
      isAdmin: session?.roles.includes('Admin') ?? false,
    }),
    [session, ready, signIn, registerOrganization, signOut],
  )

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}

export function useAuth(): AuthContextValue {
  const value = useContext(AuthContext)
  if (!value) throw new Error('useAuth must be used inside AuthProvider')
  return value
}
