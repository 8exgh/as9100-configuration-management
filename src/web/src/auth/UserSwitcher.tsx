import { useEffect, useState } from 'react'
import { setBearerToken } from '../api/client'

export interface Persona {
  userId: string
  roles: string[]
}

/**
 * Preset personas covering the four roles in spec §5. Switching between them is what makes the
 * segregation-of-duties rule demonstrable by hand: alice authors, bob approves, and dave holds
 * both roles so his self-approval is refused with 422 rather than 403.
 */
export const PERSONAS: Persona[] = [
  { userId: 'alice', roles: ['Author'] },
  { userId: 'bob', roles: ['Approver'] },
  { userId: 'carol', roles: ['Reviewer'] },
  { userId: 'dave', roles: ['Author', 'Approver'] },
  { userId: 'erin', roles: ['Admin'] },
]

export function useCurrentPersona(): {
  persona: Persona
  setPersona: (persona: Persona) => void
  ready: boolean
} {
  const [persona, setPersona] = useState<Persona>(PERSONAS[0])
  const [ready, setReady] = useState(false)

  useEffect(() => {
    let cancelled = false
    setReady(false)
    setBearerToken(null)

    void (async () => {
      const response = await fetch('/auth/dev-token', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ userId: persona.userId, roles: persona.roles }),
      })
      const { accessToken } = await response.json()
      if (cancelled) return
      setBearerToken(accessToken)
      setReady(true)
    })()

    return () => {
      cancelled = true
    }
  }, [persona])

  return { persona, setPersona, ready }
}

export function UserSwitcher({
  persona,
  onChange,
}: {
  persona: Persona
  onChange: (persona: Persona) => void
}) {
  return (
    <div className="user-switcher">
      <span className="label">Acting as</span>
      {PERSONAS.map((candidate) => (
        <button
          key={candidate.userId}
          type="button"
          className={candidate.userId === persona.userId ? 'persona active' : 'persona'}
          onClick={() => onChange(candidate)}
        >
          <strong>{candidate.userId}</strong>
          <span className="roles">{candidate.roles.join(' + ')}</span>
        </button>
      ))}
    </div>
  )
}
