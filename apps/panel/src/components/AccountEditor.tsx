'use client';

import { useState } from 'react';
import { AccessFields } from '@/components/AccessFields';
import { INPUT, PLAIN, PRIMARY } from '@/components/chat/parts';
import { useCompanies } from '@/hooks/useCompanies';
import { givenName, type Access, type Account, type AccountChange } from '@/lib/accounts';
import { isOperator, useAppStore } from '@/store';

export const NO_ACCESS: Access = { role: 'member', allComputers: false, computers: [] };

/**
 * Which company an account is in. Only who runs the server has a choice, once there are several;
 * those who signed up by themselves stay in their own.
 */
export function CompanyField({ value, onChange }: { value: string; onChange: (id: string) => void }) {
  const operator = useAppStore(isOperator);
  const { companies } = useCompanies();
  if (!operator || companies.length < 2 || !companies.some((c) => c.id === value)) return null;
  return (
    <label className="block">
      <span className="block text-sm font-medium mb-1">Firması</span>
      <select value={value} onChange={(e) => onChange(e.target.value)} className={INPUT}>
        {companies.map((c) => (
          <option key={c.id} value={c.id}>
            {c.name}
          </option>
        ))}
      </select>
    </label>
  );
}

interface AccountEditorProps {
  account: Account;
  /** One's own account: only its name can be changed. */
  own: boolean;
  busy: boolean;
  onSave: (change: AccountChange) => void;
  onCancel: () => void;
}

/** Changes the name, the company and the rights of an account that is there already. */
export function AccountEditor({ account, own, busy, onSave, onCancel }: AccountEditorProps) {
  const [name, setName] = useState(givenName(account));
  const [company, setCompany] = useState(account.company);
  const given: Access = { role: account.role, allComputers: account.allComputers, computers: account.computers };
  const [access, setAccess] = useState(given);
  const { companies } = useCompanies();
  const operator = useAppStore(isOperator);
  const onlyCompany = operator && companies.length === 1 && companies[0].id === account.company;

  /** Another company has other computers, and who runs the server is only in the main one. */
  function move(id: string) {
    setCompany(id);
    if (id === account.company) return setAccess(given);
    setAccess({ ...NO_ACCESS, role: access.role === 'admin' ? 'company_admin' : access.role });
  }

  function submit(e: React.FormEvent) {
    e.preventDefault();
    onSave({ name: name.trim(), ...(own ? {} : { access, ...(company !== account.company ? { company } : {}) }) });
  }

  return (
    <form onSubmit={submit} aria-label={`${account.email}: düzenle`} className="space-y-4 rounded-lg border border-border p-4">
      <label className="block">
        <span className="block text-sm font-medium mb-1">Adı</span>
        <input value={name} onChange={(e) => setName(e.target.value)} maxLength={60} autoComplete="off" className={INPUT} />
      </label>
      {!own && (
        <>
          <CompanyField value={company} onChange={move} />
          {onlyCompany && (
            <p className="text-sm text-muted-foreground">Başka bir firmaya bağlamak için önce aşağıdaki Firmalar bölümünden firmayı ekleyin.</p>
          )}
          <AccessFields company={company} value={access} onChange={setAccess} />
        </>
      )}
      <div className="flex gap-2">
        <button type="submit" disabled={busy} className={PRIMARY}>
          Kaydet
        </button>
        <button type="button" onClick={onCancel} className={PLAIN}>
          Vazgeç
        </button>
      </div>
    </form>
  );
}
