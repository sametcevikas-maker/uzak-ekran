'use client';

import { useState } from 'react';
import { Check, Copy } from 'lucide-react';
import { INPUT } from '@/components/chat/parts';
import { copyText } from '@/lib/enrollment';
import { formatNumber, type Party } from '@/lib/sharing';
import type { Computer } from '@/types';

/** An ID to read out or to copy. */
export function NumberTag({ number, name, large }: { number: string; name: string; large?: boolean }) {
  const [copied, setCopied] = useState(false);
  const copy = async (e: React.MouseEvent) => {
    e.stopPropagation();
    if (!(await copyText(formatNumber(number)))) return;
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  };
  return (
    <button
      type="button"
      onClick={copy}
      aria-label={`${name}: ID'yi kopyala`}
      title="Kopyala"
      className={`inline-flex items-center gap-2 rounded-lg font-mono hover:bg-accent ${large ? 'border border-border px-4 py-2 text-2xl font-semibold' : 'px-1 text-sm'}`}
    >
      <span className="whitespace-nowrap">{formatNumber(number)}</span>
      {copied ? <Check className="h-4 w-4 text-green-600 dark:text-green-400" /> : <Copy className="h-4 w-4 text-muted-foreground" />}
      <span className="sr-only" role="status">
        {copied && 'Kopyalandı'}
      </span>
    </button>
  );
}

export function NumberField({ id, value, onChange, autoFocus }: { id: string; value: string; onChange: (value: string) => void; autoFocus?: boolean }) {
  return (
    <input
      id={id}
      value={value}
      onChange={(e) => onChange(formatNumber(e.target.value))}
      inputMode="numeric"
      autoComplete="off"
      placeholder="123 456 789"
      autoFocus={autoFocus}
      className={`${INPUT} font-mono text-lg tracking-wide`}
    />
  );
}

/** Who asks, or is given something, with what can be known about them. */
export function PartyLine({ party }: { party: Party }) {
  return (
    <>
      <p className="break-words font-medium">{party.name}</p>
      <p className="break-all text-sm text-muted-foreground">
        {party.kind === 'account' ? party.email : `Bilgisayar · ${party.owner}`}
        {party.unverified && <span className="text-amber-700 dark:text-amber-400"> · e-postası doğrulanmadı</span>}
      </p>
    </>
  );
}

/** Chooses which of the own computers somebody may connect to. */
export function ComputerChoice({
  computers,
  all,
  chosen,
  onChange,
}: {
  computers: Computer[];
  all: boolean;
  chosen: string[];
  onChange: (all: boolean, chosen: string[]) => void;
}) {
  const row = 'flex cursor-pointer items-center gap-3 px-3 py-2.5 text-sm';
  return (
    <fieldset>
      <legend className="mb-1 text-sm font-medium">Bağlanabileceği bilgisayarlar</legend>
      <div className="max-h-56 divide-y divide-border overflow-y-auto rounded-lg border border-border">
        {computers.map((c) => (
          <label key={c.id} className={row}>
            <input
              type="checkbox"
              checked={all || chosen.includes(c.id)}
              disabled={all}
              onChange={(e) => onChange(false, e.target.checked ? [...chosen, c.id] : chosen.filter((id) => id !== c.id))}
              className="h-4 w-4 accent-primary"
            />
            <span className="min-w-0 truncate">{c.name}</span>
          </label>
        ))}
        <label className={row}>
          <input type="checkbox" checked={all} onChange={(e) => onChange(e.target.checked, chosen)} className="h-4 w-4 accent-primary" />
          Hepsi, sonradan eklenecekler de
        </label>
      </div>
    </fieldset>
  );
}
