import { useRef, useState } from 'react'
import { ApiError, mutate, upload } from '../api/client'
import { useAuth } from '../auth/AuthContext'
import { useOrgLogo } from '../auth/OrgLogo'

/**
 * The organization's profile, for administrators: today just the logo shown in the app header.
 * Uploading replaces the previous logo outright — it is presentation, not a controlled record.
 */
export function OrganizationPanel() {
  const { session } = useAuth()
  const { logoUrl, refresh } = useOrgLogo()

  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const fileInput = useRef<HTMLInputElement>(null)

  const report = (thrown: unknown) =>
    setError(thrown instanceof ApiError ? thrown.friendlyMessage : thrown instanceof Error ? thrown.message : String(thrown))

  const uploadLogo = async (file: File) => {
    setBusy(true)
    setError(null)
    try {
      await upload('/api/admin/organization/logo', file, 'PUT')
      refresh()
    } catch (thrown) {
      report(thrown)
    } finally {
      setBusy(false)
      if (fileInput.current) fileInput.current.value = ''
    }
  }

  const removeLogo = async () => {
    setBusy(true)
    setError(null)
    try {
      await mutate('/api/admin/organization/logo', 'DELETE')
      refresh()
    } catch (thrown) {
      report(thrown)
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="panel">
      <h2>Organization</h2>

      {error && (
        <div className="error" role="alert">
          {error}
          <button type="button" className="link" onClick={() => setError(null)}>
            dismiss
          </button>
        </div>
      )}

      <div className="row org-logo-row">
        {logoUrl ? (
          <img className="org-logo-preview" src={logoUrl} alt={`${session?.organizationName} logo`} />
        ) : (
          <span className="muted small">No logo uploaded — the header shows the organization name alone.</span>
        )}

        <input
          ref={fileInput}
          type="file"
          accept="image/png,image/jpeg,image/svg+xml,image/webp,image/gif"
          hidden
          onChange={(e) => {
            const file = e.target.files?.[0]
            if (file) void uploadLogo(file)
          }}
        />
        <button type="button" className="secondary" disabled={busy} onClick={() => fileInput.current?.click()}>
          {logoUrl ? 'Replace logo' : 'Upload logo'}
        </button>
        {logoUrl && (
          <button type="button" className="danger" disabled={busy} onClick={() => void removeLogo()}>
            Remove
          </button>
        )}
      </div>
      <p className="muted small">PNG, JPEG, SVG, WebP or GIF, up to 2 MB. Shown beside the register title for everyone in {session?.organizationName}.</p>
    </section>
  )
}
