'use client';

import { useId } from 'react';
import { isOperator, useAppStore } from '@/store';
import { isMeshOnly } from '@/lib/computers';
import { MAIN_COMPANY, ROLES, type Access, type Role } from '@/lib/accounts';

/** What an account of a company may do: its role and, for a member, its computers. */
export function AccessFields({ company, value, onChange }: { company: string; value: Access; onChange: (access: Access) => void }) {
  const operator = useAppStore(isOperator);
  const group = useId();
  const all = useAppStore((s) => s.computers);
  const computers = all.filter((c) => !isMeshOnly(c) && (c.company ?? MAIN_COMPANY) === company);
  // Who runs the server is in the main company, and only they name another.
  const roles = (Object.keys(ROLES) as Role[]).filter((role) => role !== 'admin' || (operator && company === MAIN_COMPANY));

  const toggle = (id: string, on: boolean) =>
    onChange({ ...value, computers: on ? [...value.computers, id] : value.computers.filter((c) => c !== id) });

  return (
    <div className="space-y-4">
      <fieldset>
        <legend className="mb-1 text-sm font-medium">Yetkisi</legend>
        <div className="space-y-2">
          {roles.map((role) => (
            <label key={role} className="flex cursor-pointer items-start gap-3">
              <input
                type="radio"
                name={group}
                checked={value.role === role}
                onChange={() => onChange({ ...value, role })}
                className="mt-1 h-4 w-4 accent-primary"
              />
              <span>
                <span className="block text-sm font-medium">{ROLES[role].label}</span>
                <span className="block text-sm text-muted-foreground">{ROLES[role].about}</span>
              </span>
            </label>
          ))}
        </div>
      </fieldset>

      {value.role === 'member' && (
        <fieldset>
          <legend className="mb-1 text-sm font-medium">Bağlanabileceği bilgisayarlar</legend>
          <div className="divide-y divide-border rounded-lg border border-border">
            <label className="flex cursor-pointer items-center gap-3 px-3 py-2.5 text-sm">
              <input
                type="checkbox"
                checked={value.allComputers}
                onChange={(e) => onChange({ ...value, allComputers: e.target.checked })}
                className="h-4 w-4 accent-primary"
              />
              Hepsi, sonradan eklenenler de
            </label>
            {!value.allComputers &&
              computers.map((c) => (
                <label key={c.id} className="flex cursor-pointer items-center gap-3 px-3 py-2.5 text-sm">
                  <input
                    type="checkbox"
                    checked={value.computers.includes(c.id)}
                    onChange={(e) => toggle(c.id, e.target.checked)}
                    className="h-4 w-4 accent-primary"
                  />
                  <span className="min-w-0 break-words">{c.name}</span>
                </label>
              ))}
          </div>
          {!value.allComputers && computers.length === 0 && (
            <p className="mt-1 text-sm text-muted-foreground">Bu firmada henüz bilgisayar yok.</p>
          )}
        </fieldset>
      )}
    </div>
  );
}
