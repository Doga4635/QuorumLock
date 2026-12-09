import { StrictMode, useMemo, useState, type FormEvent } from 'react'
import { createRoot } from 'react-dom/client'
import { createApi, type Role, type Session } from './api'
import { AuthProvider, useAuth } from './auth'
import { AuditLogs, Webhooks } from './monitoring'
import { EventPools, Reservations } from './reservations'
import { ErrorCard } from './ui'
import './style.css'

const demoRoles: Role[] = ['Admin', 'Operator', 'Viewer']

function Brand() {
  return <div className="brand"><img className="brand-mark" src={`${import.meta.env.BASE_URL}quorumlock-logo.png`} alt="" />QuorumLock</div>
}

function Login() {
  const { signIn, signUp, expired } = useAuth()
  const [registering, setRegistering] = useState(false)
  const [username, setUsername] = useState('')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<unknown>()
  const demoPassword: string | undefined = import.meta.env.VITE_DEMO_PASSWORD

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setBusy(true)
    setError(undefined)
    try {
      if (registering) await signUp(username.trim(), email.trim(), password)
      else await signIn(username.trim(), password)
    } catch (error) {
      setError(error)
    } finally {
      setBusy(false)
    }
  }

  return <main className="login-layout">
    <div className="login-identity"><Brand /><p>Etkinlik ve rezervasyon yönetimi</p></div>
    <section className="panel login-panel">
      <div className="mb-4 flex flex-wrap gap-2" role="group" aria-label="Hesap işlemleri">
        {['Oturum aç', 'Kayıt ol'].map((label, index) => <button key={label} type="button"
          className={registering === Boolean(index) ? 'primary' : undefined}
          aria-pressed={registering === Boolean(index)} disabled={busy} onClick={() => {
            if (registering === Boolean(index)) return
            setRegistering(Boolean(index))
            setError(undefined)
            setPassword('')
          }}>{label}</button>)}
      </div>
      <h1>{registering ? 'Yeni üye oluştur' : 'Oturum aç'}</h1>
      {expired && <p className="notice conflict" role="status">Oturumunuz sona erdi. Devam etmek için tekrar giriş yapın.</p>}
      <ErrorCard error={error} conflictHint={null} />
      <form className="grid gap-4" onSubmit={submit}>
        <label>Kullanıcı adı<input autoComplete="username" required maxLength={100} value={username}
          onChange={event => setUsername(event.target.value)} disabled={busy} /></label>
        {registering && <label>E-posta<input type="email" autoComplete="email" required maxLength={254}
          value={email} onChange={event => setEmail(event.target.value)} disabled={busy} /></label>}
        <label>{registering ? 'Parola (en az 12 karakter)' : 'Parola'}
          <input type="password" autoComplete={registering ? 'new-password' : 'current-password'}
          required minLength={registering ? 12 : undefined} maxLength={1024} value={password}
          onChange={event => setPassword(event.target.value)} disabled={busy} /></label>
        <button className="primary" disabled={busy}>
          {registering ? (busy ? 'Hesap oluşturuluyor…' : 'Hesap oluştur ve giriş yap')
            : (busy ? 'Giriş yapılıyor…' : 'Giriş yap')}
        </button>
      </form>
      {!registering && <div className="demo">
        <h2>Demo hesapları</h2>
        <div className="flex flex-wrap gap-2">
          {demoRoles.map(role => <button key={role} disabled={busy} onClick={() => {
            setUsername(role.toLowerCase())
            if (demoPassword) setPassword(demoPassword)
            setError(undefined)
          }}>{role}</button>)}
        </div>
        {!demoPassword && <p className="muted">Demo parolası önceden ayarlanmamış. Backend’de belirlenen parolayı girin.</p>}
      </div>}
    </section>
  </main>
}

const screens = [
  { id: 'pools', title: 'Etkinlik havuzları', icon: '▦' },
  { id: 'reservations', title: 'Rezervasyonlar', icon: '▤' },
  { id: 'audit', title: 'Denetim kayıtları', icon: '☷' },
  { id: 'webhooks', title: 'Webhook teslimatları', icon: '↗' },
] as const

function Dashboard({ session }: { session: Session }) {
  const { signOut, expire } = useAuth()
  const [screen, setScreen] = useState<typeof screens[number]['id']>('pools')
  const { accessToken, role } = session
  const api = useMemo(() => createApi(accessToken, () => expire(accessToken)), [accessToken, expire])
  return <div className="dashboard">
    <aside className="sidebar">
      <Brand />
      <nav aria-label="Ana menü">
        {screens.filter(item => item.id !== 'webhooks' || role === 'Admin').map(item =>
          <button key={item.id} aria-current={screen === item.id ? 'page' : undefined} onClick={() => setScreen(item.id)}>
            <span aria-hidden="true">{item.icon}</span>{item.title}
          </button>)}
      </nav>
      <div className="account">
        <span className="role-icon" aria-hidden="true">{role[0]}</span>
        <div className="min-w-0">
          <strong className="block break-all">{session.username}</strong>
          <span>{role}</span>
          <button onClick={signOut}>Çıkış yap</button>
        </div>
      </div>
    </aside>
    <main className="workspace">
      {screen === 'pools' && <EventPools api={api} role={role} />}
      {screen === 'reservations' && <Reservations api={api} session={session} />}
      {screen === 'audit' && <AuditLogs api={api} />}
      {screen === 'webhooks' && role === 'Admin' && <Webhooks api={api} />}
    </main>
  </div>
}

function App() {
  const { session } = useAuth()
  return session ? <Dashboard key={session.accessToken} session={session} /> : <Login />
}

createRoot(document.getElementById('root')!).render(<StrictMode><AuthProvider><App /></AuthProvider></StrictMode>)
