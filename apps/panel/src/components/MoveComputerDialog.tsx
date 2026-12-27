'use client';

import { useState } from 'react';
import { Dialog, INPUT, PLAIN, PRIMARY } from '@/components/chat/parts';
import { useCompanies } from '@/hooks/useCompanies';
import { refreshComputers } from '@/hooks/useComputerList';
import { moveComputer } from '@/lib/accounts';
import type { Computer } from '@/types';

/** Puts a computer in another company. */
export function MoveComputerDialog({ computer, onClose }: { computer: Computer; onClose: () => void }) {
  const { companies } = useCompanies();
  const others = companies.filter((c) => c.id !== computer.company);
  const [chosen, setChosen] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const company = chosen || others[0]?.id;

  const move = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!company) return;
    setBusy(true);
    setError('');
    try {
      await moveComputer(computer.id, company);
      await refreshComputers();
      onClose();
    } catch (err) {
      setError((err as Error).message);
      setBusy(false);
    }
  };

  return (
    <Dialog title={`${computer.name}: firmaya taşı`} onClose={onClose}>
      <form onSubmit={move} className="space-y-4">
        <label className="block">
          <span className="mb-1 block text-sm font-medium">Yeni firması</span>
          <select value={company} onChange={(e) => setChosen(e.target.value)} className={INPUT}>
            {others.map((c) => (
              <option key={c.id} value={c.id}>
                {c.name}
              </option>
            ))}
          </select>
        </label>
        <p className="text-sm text-muted-foreground">
          Eski firmasının hesapları bu bilgisayarı artık göremez, açık bağlantıları kapanır. Yeni firmanın kullanıcılarına ayrıca izin
          vermeniz gerekir.
        </p>
        {error && <p role="alert" className="text-sm text-red-600 dark:text-red-400">{error}</p>}
        <div className="flex justify-end gap-2">
          <button type="button" onClick={onClose} className={PLAIN}>
            Vazgeç
          </button>
          <button type="submit" disabled={busy || !company} className={PRIMARY}>
            Taşı
          </button>
        </div>
      </form>
    </Dialog>
  );
}
