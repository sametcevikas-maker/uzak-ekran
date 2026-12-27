'use client';

import { useState } from 'react';
import { AlertTriangle, Building2, Loader2, Plus } from 'lucide-react';
import { INPUT, PLAIN, PRIMARY } from '@/components/chat/parts';
import { ConfirmButton } from '@/components/EnrollmentPanel';
import { useCompanies } from '@/hooks/useCompanies';
import { addCompany, deleteCompany, MAIN_COMPANY, renameCompany } from '@/lib/accounts';
import type { Company } from '@/types';

/** The longest name of a company the server takes. */
const MAX_NAME = 120;

/** The companies that share this server (ADR-016). For who runs it. */
export function CompaniesSection() {
  const { all: companies } = useCompanies();
  const [name, setName] = useState('');
  const [renaming, setRenaming] = useState<{ id: string; name: string } | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);

  async function act(action: () => Promise<void>): Promise<boolean> {
    setBusy(true);
    setError('');
    try {
      await action();
      return true;
    } catch (err) {
      setError((err as Error).message);
      return false;
    } finally {
      setBusy(false);
    }
  }

  const add = async (e: React.FormEvent) => {
    e.preventDefault();
    if (await act(() => addCompany(name.trim()))) setName('');
  };

  const rename = async (e: React.FormEvent) => {
    e.preventDefault();
    if (renaming && (await act(() => renameCompany(renaming.id, renaming.name.trim())))) setRenaming(null);
  };

  const row = (c: Company) =>
    renaming?.id === c.id ? (
      <form onSubmit={rename} className="flex flex-wrap items-center gap-2">
        <input
          value={renaming.name}
          onChange={(e) => setRenaming({ id: c.id, name: e.target.value })}
          maxLength={MAX_NAME}
          aria-label={`${c.name}: yeni ad`}
          autoFocus
          className={`${INPUT} min-w-0 flex-1`}
        />
        <button type="submit" disabled={busy || !renaming.name.trim()} className={PRIMARY}>
          Kaydet
        </button>
        <button type="button" onClick={() => setRenaming(null)} className={PLAIN}>
          Vazgeç
        </button>
      </form>
    ) : (
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="min-w-0">
          <p className="font-medium break-words">{c.name}</p>
          <p className="text-sm text-muted-foreground">
            {c.accounts} hesap · {c.computers} cihaz
            {c.signed_up && ` · üye oldu (${c.kind === 'personal' ? 'kişisel' : 'kurumsal'})`}
          </p>
        </div>
        <div className="flex flex-wrap gap-2">
          <button type="button" onClick={() => setRenaming({ id: c.id, name: c.name })} disabled={busy} aria-label={`${c.name}: adını değiştir`} className={PLAIN}>
            Adını değiştir
          </button>
          {c.id !== MAIN_COMPANY && c.accounts === 0 && c.computers === 0 && (
            <ConfirmButton label="Sil" confirmLabel="Evet, sil" name={c.name} disabled={busy} onConfirm={() => void act(() => deleteCompany(c.id))} />
          )}
        </div>
      </div>
    );

  return (
    <section className="bg-card border border-border rounded-xl p-6 space-y-6">
      <div className="space-y-1">
        <h3 className="flex items-center gap-2 text-lg font-semibold">
          <Building2 className="w-5 h-5" />
          Firmalar
        </h3>
        <p className="text-sm text-muted-foreground">
          Bir firmanın hesapları öbür firmanın bilgisayarlarını, hesaplarını ve sohbetlerini görmez. İçinde hesap ya da cihaz olan firma
          silinemez.
        </p>
      </div>

      <ul className="divide-y divide-border">
        {companies.map((c) => (
          <li key={c.id} className="py-3">
            {row(c)}
          </li>
        ))}
      </ul>

      <form onSubmit={add} className="flex flex-wrap items-end gap-2">
        <label className="min-w-0 flex-1">
          <span className="mb-1 block text-sm font-medium">Yeni firma</span>
          <input value={name} onChange={(e) => setName(e.target.value)} maxLength={MAX_NAME} autoComplete="off" className={INPUT} />
        </label>
        <button type="submit" disabled={busy || !name.trim()} className={PRIMARY}>
          {busy ? <Loader2 className="w-4 h-4 animate-spin" /> : <Plus className="w-4 h-4" />}
          Firma ekle
        </button>
      </form>

      {error && (
        <p role="alert" className="flex items-start gap-2 text-sm text-red-600 dark:text-red-400">
          <AlertTriangle className="mt-0.5 h-4 w-4 flex-shrink-0" />
          {error}
        </p>
      )}
    </section>
  );
}
