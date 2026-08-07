import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react'
import { authenticatedJson } from '../api/client'

interface UserNamesValue {
  /** Display name for a user id, falling back to a shortened id for anything unknown. */
  nameOf: (userId: string) => string
  /** Re-fetch the directory — called after an admin creates an account. */
  refresh: () => void
}

const UserNamesContext = createContext<UserNamesValue | null>(null)

/**
 * The id-to-name directory of the signed-in organization. Events (and therefore every query DTO)
 * carry stable user ids; names are presentation-only and resolved here, so a rename never has to
 * touch the audit trail.
 */
export function UserNamesProvider({ children }: { children: ReactNode }) {
  const [names, setNames] = useState<Record<string, string>>({})

  const refresh = useCallback(() => {
    void (async () => {
      try {
        const directory = (await authenticatedJson('/api/users')) as unknown as {
          userId: string
          displayName: string
        }[]
        setNames(Object.fromEntries(directory.map((entry) => [entry.userId, entry.displayName])))
      } catch {
        // Directory failure only degrades display; ids still render.
      }
    })()
  }, [])

  useEffect(() => refresh(), [refresh])

  const value = useMemo<UserNamesValue>(
    () => ({
      nameOf: (userId) => {
        if (names[userId]) return names[userId]
        if (userId.startsWith('system:')) return 'system'
        // An unknown id (e.g. from before a directory refresh) — show enough to be identifiable.
        return userId.length > 12 ? `${userId.slice(0, 8)}…` : userId
      },
      refresh,
    }),
    [names, refresh],
  )

  return <UserNamesContext.Provider value={value}>{children}</UserNamesContext.Provider>
}

export function useUserNames(): UserNamesValue {
  const value = useContext(UserNamesContext)
  if (!value) throw new Error('useUserNames must be used inside UserNamesProvider')
  return value
}
