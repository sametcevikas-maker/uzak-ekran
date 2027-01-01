'use client';

import { useEffect, useState } from 'react';
import { Building2, User } from 'lucide-react';
import { CodeField, Field, Problem, Submit } from '@/components/AuthFields';
import { ForgotPassword } from '@/components/ForgotPassword';
import { NoticeLink } from '@/components/NoticeLink';
import { SecondStep } from '@/components/SecondStep';
import { AuthError, FormError, login } from '@/lib/auth';
import { justDeleted } from '@/lib/leave';
import { passwordProblem } from '@/lib/password';
import { signUp, signUpState, verifySignUp, type SignUpForm } from '@/lib/signup';

/** Signing in and, where the server allows it, signing up. */
export function AuthScreen() {
  const [offers, setOffers] = useState({ open: false, reset: false, notice: false });
  const [joining, setJoining] = useState(false);
  const [forgot, setForgot] = useState(false);
  // Typed once, for whichever form comes next.
  const [email, setEmail] = useState('');
  // Set when the password was right and the account wants a code too.
  const [ticket, setTicket] = useState('');
  const [deleted, setDeleted] = useState(false);

  useEffect(() => setDeleted(justDeleted()), []);

  useEffect(() => {
    let gone = false;
    void signUpState().then((state) => !gone && setOffers(state));
    return () => {
      gone = true;
    };
  }, []);

  const tab = (on: boolean) =>
    `flex-1 rounded-md py-2 text-sm font-medium transition-colors ${on ? 'bg-card shadow-sm' : 'text-muted-foreground hover:text-foreground'}`;

  return (
    <div className="app-height flex w-full overflow-y-auto bg-gradient-to-br from-background via-background to-muted">
      <div className="m-auto w-full max-w-md p-8 compact:p-6 bg-card border border-border rounded-xl shadow-xl compact:border-0 compact:shadow-none compact:bg-transparent">
        <div className="text-center mb-6">
          <div className="w-16 h-16 mx-auto mb-4 bg-primary rounded-xl flex items-center justify-center">
            <svg className="w-8 h-8 text-primary-foreground" fill="none" stroke="currentColor" viewBox="0 0 24 24">
              <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M9 19v-6a2 2 0 00-2-2H5a2 2 0 00-2 2v6a2 2 0 002 2h2a2 2 0 002-2zm0 0V9a2 2 0 012-2h2a2 2 0 012 2v10m-6 0a2 2 0 002 2h2a2 2 0 002-2m0 0V5a2 2 0 012-2h2a2 2 0 012 2v14a2 2 0 01-2 2h-2a2 2 0 01-2-2z" />
            </svg>
          </div>
          <h1 className="text-2xl font-bold">UzakEkran Panel</h1>
          <p className="text-muted-foreground mt-1">
            {ticket
              ? 'İki adımlı giriş'
              : forgot
                ? 'Hesabınıza yeni şifre verin'
                : joining
                  ? 'Hesabınızı açın, bilgisayarlarınızı ekleyin'
                  : 'Giriş yaparak bilgisayarlarınızı yönetin'}
          </p>
        </div>

        {deleted && (
          <p role="status" className="mb-6 rounded-lg border border-border bg-muted p-3 text-center text-sm">
            Hesabınız silindi.
          </p>
        )}

        {offers.open && !forgot && !ticket && (
          <div className="mb-6 flex gap-1 rounded-lg bg-muted p-1" role="group" aria-label="Giriş ya da üyelik">
            <button type="button" aria-pressed={!joining} onClick={() => setJoining(false)} className={tab(!joining)}>
              Giriş yap
            </button>
            <button type="button" aria-pressed={joining} onClick={() => setJoining(true)} className={tab(joining)}>
              Üye ol
            </button>
          </div>
        )}

        {ticket ? (
          <SecondStep
            ticket={ticket}
            onBack={() => {
              setTicket('');
              setForgot(false);
            }}
          />
        ) : forgot ? (
          <ForgotPassword email={email} onEmail={setEmail} onTicket={setTicket} onBack={() => setForgot(false)} />
        ) : offers.open && joining ? (
          <Join />
        ) : (
          <SignIn email={email} onEmail={setEmail} onTicket={setTicket} onForgot={offers.reset ? () => setForgot(true) : undefined} />
        )}
        {offers.notice && !ticket && (
          <div className="mt-4 text-center text-xs text-muted-foreground">
            {offers.open && joining && !forgot && 'Üye olmadan önce okuyun: '}
            <NoticeLink />
          </div>
        )}
      </div>
    </div>
  );
}

interface SignInProps {
  email: string;
  onEmail: (email: string) => void;
  onTicket: (ticket: string) => void;
  onForgot?: () => void;
}

function SignIn({ email, onEmail, onTicket, onForgot }: SignInProps) {
  const [password, setPassword] = useState('');
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setLoading(true);
    setError('');
    try {
      const ticket = await login(email, password);
      if (ticket) onTicket(ticket);
    } catch (err) {
      setError(err instanceof AuthError ? err.message : 'Giriş başarısız. Lütfen tekrar deneyin.');
      setPassword('');
    } finally {
      setLoading(false);
    }
  };

  return (
    <form onSubmit={handleSubmit} className="space-y-4">
      <Problem text={error} />
      <Field label="E-posta" type="email" value={email} onChange={(e) => onEmail(e.target.value)} placeholder="ornek@domain.com" autoComplete="email" />
      <Field label="Şifre" type="password" value={password} onChange={(e) => setPassword(e.target.value)} placeholder="••••••••" autoComplete="current-password" />
      <Submit busy={loading}>{loading ? 'Giriş yapılıyor...' : 'Giriş Yap'}</Submit>
      {onForgot && (
        <button type="button" onClick={onForgot} className="mx-auto block text-sm text-primary hover:underline">
          Şifremi unuttum
        </button>
      )}
    </form>
  );
}

const EMPTY: SignUpForm = { kind: 'personal', name: '', email: '', password: '', phone: '', company: '' };

const KINDS = [
  { kind: 'personal', label: 'Kişisel', about: 'Kendi bilgisayarlarım', icon: User },
  { kind: 'company', label: 'Kurumsal', about: 'Firmamın bilgisayarları', icon: Building2 },
] as const;

function Join() {
  const [form, setForm] = useState(EMPTY);
  const [repeat, setRepeat] = useState('');
  // Set while the mailed code is awaited.
  const [pending, setPending] = useState<string | null>(null);
  const [code, setCode] = useState('');
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');

  const set = (field: keyof SignUpForm) => (e: React.ChangeEvent<HTMLInputElement>) => setForm({ ...form, [field]: e.target.value });

  const act = async (action: () => Promise<void>) => {
    setLoading(true);
    setError('');
    try {
      await action();
    } catch (err) {
      setError(err instanceof FormError ? err.message : 'Üyelik tamamlanamadı. Lütfen tekrar deneyin.');
    } finally {
      setLoading(false);
    }
  };

  const send = () =>
    act(async () => {
      setCode('');
      setPending(await signUp(form));
    });

  const submit = (e: React.FormEvent) => {
    e.preventDefault();
    if (form.kind === 'company' && !form.company.trim()) return setError('Kurumsal üyelikte firma adı zorunludur.');
    const problem = passwordProblem(form.password, repeat);
    if (problem) return setError(problem);
    void send();
  };

  if (pending) {
    return (
      <form
        onSubmit={(e) => {
          e.preventDefault();
          void act(() => verifySignUp(pending, code));
        }}
        className="space-y-4"
      >
        <p className="text-sm text-muted-foreground">
          <span className="break-all font-medium text-foreground">{form.email.trim()}</span> adresine 6 haneli bir kod gönderdik. Gelmediyse
          istenmeyen posta klasörüne de bakın.
        </p>
        <Problem text={error} />
        <CodeField value={code} onChange={setCode} />
        <Submit busy={loading} disabled={code.length !== 6}>
          Hesabı aç
        </Submit>
        <div className="flex justify-between text-sm">
          <button
            type="button"
            onClick={() => {
              setPending(null);
              setError('');
            }}
            className="text-muted-foreground hover:underline"
          >
            Bilgileri düzelt
          </button>
          <button type="button" disabled={loading} onClick={() => void send()} className="text-primary hover:underline disabled:opacity-50">
            Yeni kod gönder
          </button>
        </div>
      </form>
    );
  }

  return (
    <form onSubmit={submit} className="space-y-4">
      <Problem text={error} />
      <fieldset>
        <legend className="mb-1 text-sm font-medium">Üyelik türü</legend>
        <div className="grid grid-cols-2 gap-2">
          {KINDS.map(({ kind, label, about, icon: Icon }) => (
            <label
              key={kind}
              className={`cursor-pointer rounded-lg border p-3 focus-within:ring-2 focus-within:ring-ring ${form.kind === kind ? 'border-primary bg-primary/10' : 'border-border hover:bg-accent'}`}
            >
              <input type="radio" name="kind" checked={form.kind === kind} onChange={() => setForm({ ...form, kind })} className="sr-only" />
              <span className="flex items-center gap-2 font-medium">
                <Icon className="h-4 w-4" />
                {label}
              </span>
              <span className="mt-1 block text-xs text-muted-foreground">{about}</span>
            </label>
          ))}
        </div>
      </fieldset>
      {form.kind === 'company' && (
        <Field label="Firma adı" value={form.company} onChange={set('company')} maxLength={120} autoComplete="organization" />
      )}
      <Field label="Ad soyad" value={form.name} onChange={set('name')} maxLength={60} autoComplete="name" />
      <Field label="E-posta" type="email" value={form.email} onChange={set('email')} placeholder="ornek@domain.com" autoComplete="email" />
      <Field label="Telefon" optional type="tel" value={form.phone} onChange={set('phone')} maxLength={24} autoComplete="tel" />
      <Field label="Şifre" type="password" value={form.password} onChange={set('password')} hint="En az 8 karakter" autoComplete="new-password" />
      <Field label="Şifre (tekrar)" type="password" value={repeat} onChange={(e) => setRepeat(e.target.value)} autoComplete="new-password" />
      <Submit busy={loading}>Üye ol</Submit>
    </form>
  );
}
