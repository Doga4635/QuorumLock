import { createContext, useContext, useEffect, useState, type ReactNode } from 'react'
import { login, register, type Session } from './api'

const storageKey = 'quorumlock.session'
const AuthContext = createContext<{
  session: Session | null
  expired: boolean
  signIn: (username: string, password: string) => Promise<void>
  signUp: (username: string, email: string, password: string) => Promise<void>
  signOut: () => void
  expire: (token: string) => void
} | null>(null)

export function getSessionUserId(session: Session): string | null {
  // The subject is used for display decisions. The API validates the token and enforces ownership.
  const payload = session.accessToken.split('.')[1]
  if (!payload) return null

  try {
    const { sub } = JSON.parse(atob(payload.replace(/-/g, '+').replace(/_/g, '/')))
    return typeof sub === 'string' ? sub : null
  } catch {
    return null
  }
}

function readSession(): Session | null {
  try {
    const session: Session | null = JSON.parse(sessionStorage.getItem(storageKey) ?? 'null')
    if (session && ['Admin', 'Operator', 'Viewer'].includes(session.role) &&
        typeof session.username === 'string' &&
        typeof session.accessToken === 'string' && Date.parse(session.expiresAt) > Date.now()) return session
  } catch {
    // Ignore stale or malformed stored sessions.
  }
  return null
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const [auth, setAuth] = useState(() => ({ session: readSession(), expired: false }))

  useEffect(() => {
    if (!auth.session) {
      sessionStorage.removeItem(storageKey)
      return
    }
    sessionStorage.setItem(storageKey, JSON.stringify(auth.session))
    const timer = window.setTimeout(() => setAuth({ session: null, expired: true }),
      Math.max(0, Date.parse(auth.session.expiresAt) - Date.now()))
    return () => window.clearTimeout(timer)
  }, [auth.session])

  async function signIn(username: string, password: string) {
    const session = await login(username, password)
    setAuth({ session, expired: false })
  }

  async function signUp(username: string, email: string, password: string) {
    const session = await register(username, email, password)
    setAuth({ session, expired: false })
  }

  return <AuthContext.Provider value={{
    ...auth, signIn, signUp,
    signOut: () => setAuth({ session: null, expired: false }),
    expire: token => setAuth(current => current.session?.accessToken === token
      ? { session: null, expired: true } : current),
  }}>{children}</AuthContext.Provider>
}

export function useAuth() {
  const auth = useContext(AuthContext)
  if (!auth) throw new Error('AuthProvider is required.')
  return auth
}
