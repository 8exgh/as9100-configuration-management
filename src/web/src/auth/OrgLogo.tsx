import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { fetchBlobUrl } from '../api/client'

interface OrgLogoValue {
  /** Object URL for the organization's logo, or null while loading / when none is set. */
  logoUrl: string | null
  /** Re-fetch the logo — called after an admin uploads or removes it. */
  refresh: () => void
}

const OrgLogoContext = createContext<OrgLogoValue | null>(null)

/**
 * The signed-in organization's logo, fetched once per session through the authenticated API
 * (a plain <img src> can't carry the bearer token) and shared as an object URL.
 */
export function OrgLogoProvider({ children }: { children: ReactNode }) {
  const [logoUrl, setLogoUrl] = useState<string | null>(null)
  const currentUrl = useRef<string | null>(null)

  const adopt = useCallback((next: string | null) => {
    if (currentUrl.current) URL.revokeObjectURL(currentUrl.current)
    currentUrl.current = next
    setLogoUrl(next)
  }, [])

  const refresh = useCallback(() => {
    void (async () => {
      try {
        adopt(await fetchBlobUrl('/api/organization/logo'))
      } catch {
        // A logo failure only degrades display; the header falls back to text.
      }
    })()
  }, [adopt])

  useEffect(() => {
    refresh()
    return () => adopt(null)
  }, [refresh, adopt])

  const value = useMemo<OrgLogoValue>(() => ({ logoUrl, refresh }), [logoUrl, refresh])

  return <OrgLogoContext.Provider value={value}>{children}</OrgLogoContext.Provider>
}

export function useOrgLogo(): OrgLogoValue {
  const value = useContext(OrgLogoContext)
  if (!value) throw new Error('useOrgLogo must be used inside OrgLogoProvider')
  return value
}
