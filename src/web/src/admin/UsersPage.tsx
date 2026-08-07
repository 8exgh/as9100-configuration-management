import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { ApiError, authenticatedJson, mutate } from '../api/client'
import { useAuth } from '../auth/AuthContext'
import { useUserNames } from '../auth/UserNames'

const ALL_ROLES = ['Author', 'Reviewer', 'Approver', 'Admin'] as const

interface AdminUser {
  userId: string
  name: string
  email: string
  roles: string[]
  disabled: boolean
}

/**
 * Administration of the organization's accounts: create them, assign one or more roles, disable
 * them. The API enforces the invariant that the last enabled administrator can neither lose the
 * Admin role nor be disabled — this page just surfaces its refusals.
 */
export function UsersPage() {
  const { session } = useAuth()
  const { refresh: refreshNames } = useUserNames()

  const [users, setUsers] = useState<AdminUser[]>([])
  const [error, setError] = useState<string | null>(null)

  const [name, setName] = useState('')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [roles, setRoles] = useState<string[]>(['Author'])
  const [busy, setBusy] = useState(false)

  const report = (thrown: unknown) =>
    setError(thrown instanceof ApiError ? thrown.friendlyMessage : thrown instanceof Error ? thrown.message : String(thrown))

  const load = useCallback(async () => {
    try {
      setUsers((await authenticatedJson('/api/admin/users')) as unknown as AdminUser[])
    } catch (thrown) {
      report(thrown)
    }
  }, [])

  useEffect(() => {
    void load()
  }, [load])

  const toggleNewRole = (role: string) =>
    setRoles((current) => (current.includes(role) ? current.filter((r) => r !== role) : [...current, role]))

  const create = async (event: FormEvent) => {
    event.preventDefault()
    setBusy(true)
    setError(null)
    try {
      await mutate('/api/admin/users', 'POST', { name, email, password, roles })
      setName('')
      setEmail('')
      setPassword('')
      setRoles(['Author'])
      await load()
      refreshNames()
    } catch (thrown) {
      report(thrown)
    } finally {
      setBusy(false)
    }
  }

  const replaceRoles = async (user: AdminUser, nextRoles: string[]) => {
    setError(null)
    try {
      await mutate(`/api/admin/users/${user.userId}/roles`, 'PUT', { roles: nextRoles })
      await load()
    } catch (thrown) {
      report(thrown)
      await load() // restore checkboxes to server truth after a refusal
    }
  }

  const setDisabled = async (user: AdminUser, disabled: boolean) => {
    setError(null)
    try {
      await mutate(`/api/admin/users/${user.userId}/disabled`, 'PUT', { disabled })
      await load()
    } catch (thrown) {
      report(thrown)
    }
  }

  return (
    <section className="panel">
      <h2>Users</h2>

      {error && (
        <div className="error" role="alert">
          {error}
          <button type="button" className="link" onClick={() => setError(null)}>
            dismiss
          </button>
        </div>
      )}

      <form className="stack create-user" onSubmit={create}>
        <div className="row">
          <input placeholder="Full name" value={name} onChange={(e) => setName(e.target.value)} required />
          <input
            type="email"
            placeholder="Email"
            value={email}
            onChange={(e) => setEmail(e.target.value)}
            autoComplete="off"
            required
          />
          <input
            type="password"
            placeholder="Password (10+ characters)"
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            autoComplete="new-password"
            minLength={10}
            required
          />
        </div>
        <div className="row">
          <span className="muted small">Roles:</span>
          {ALL_ROLES.map((role) => (
            <label key={role} className="role-check">
              <input type="checkbox" checked={roles.includes(role)} onChange={() => toggleNewRole(role)} />
              {role}
            </label>
          ))}
          <button type="submit" className="primary" disabled={busy || roles.length === 0}>
            Create account
          </button>
        </div>
      </form>

      <div className="scroll-x">
        <table className="users">
          <thead>
            <tr>
              <th>Name</th>
              <th>Email</th>
              <th>Roles</th>
              <th>Status</th>
              <th />
            </tr>
          </thead>
          <tbody>
            {users.map((user) => (
              <tr key={user.userId} className={user.disabled ? 'obsolete' : undefined}>
                <td>
                  {user.name}
                  {user.userId === session?.userId && <span className="muted small"> (you)</span>}
                </td>
                <td>{user.email}</td>
                <td>
                  {ALL_ROLES.map((role) => (
                    <label key={role} className="role-check">
                      <input
                        type="checkbox"
                        checked={user.roles.includes(role)}
                        onChange={(e) =>
                          void replaceRoles(
                            user,
                            e.target.checked ? [...user.roles, role] : user.roles.filter((r) => r !== role),
                          )
                        }
                      />
                      {role}
                    </label>
                  ))}
                </td>
                <td>{user.disabled ? 'Disabled' : 'Active'}</td>
                <td>
                  {user.userId !== session?.userId && (
                    <button
                      type="button"
                      className={user.disabled ? 'secondary' : 'danger'}
                      onClick={() => void setDisabled(user, !user.disabled)}
                    >
                      {user.disabled ? 'Enable' : 'Disable'}
                    </button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  )
}
