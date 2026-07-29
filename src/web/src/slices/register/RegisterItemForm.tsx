import { useState } from 'react'
import { command } from '../../api/client'

/** Spec §7 `RegisterControlledItem`. The controlled ID is system-generated — never entered here. */
export function RegisterItemForm({ onRegistered }: { onRegistered: (controlledItemId: string) => void }) {
  const [itemType, setItemType] = useState<'Document' | 'Part'>('Document')
  const [title, setTitle] = useState('')
  const [changeDescription, setChangeDescription] = useState('')
  const [busy, setBusy] = useState(false)

  const submit = async (event: React.FormEvent) => {
    event.preventDefault()
    setBusy(true)
    try {
      const result = await command('/api/items', { itemType, title, changeDescription })
      setTitle('')
      setChangeDescription('')
      onRegistered(result.controlledItemId as string)
    } finally {
      setBusy(false)
    }
  }

  return (
    <form className="stack" onSubmit={submit}>
      <div className="row">
        <select value={itemType} onChange={(event) => setItemType(event.target.value as 'Document' | 'Part')}>
          <option value="Document">Document (DOC-)</option>
          <option value="Part">Part (PRT-)</option>
        </select>
        <input
          value={title}
          onChange={(event) => setTitle(event.target.value)}
          placeholder="Title, e.g. Quality Manual"
          required
        />
      </div>
      <input
        value={changeDescription}
        onChange={(event) => setChangeDescription(event.target.value)}
        placeholder="Reason for change (optional — defaults to 'Initial issue.')"
      />
      <button type="submit" className="primary" disabled={busy || title.trim() === ''}>
        Register controlled item
      </button>
    </form>
  )
}
