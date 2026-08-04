/**
 * Waits until the stack is actually up before any test runs: /health is proxied through the
 * web tier to the API, so one poll proves web, api and postgres (schema init happens on API
 * start) are all ready. This is what lets `docker compose up` start the e2e container without
 * ordering guarantees beyond "the containers exist".
 */
export default async function globalSetup(): Promise<void> {
  const baseUrl = process.env.E2E_BASE_URL ?? 'http://localhost:5173'
  const deadline = Date.now() + 120_000

  for (;;) {
    try {
      const response = await fetch(`${baseUrl}/health`)
      if (response.ok) return
    } catch {
      // Not up yet.
    }
    if (Date.now() > deadline) {
      throw new Error(`Stack at ${baseUrl} did not become healthy within 120s`)
    }
    await new Promise((resolve) => setTimeout(resolve, 1_000))
  }
}
