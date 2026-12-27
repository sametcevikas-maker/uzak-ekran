'use client';

import { useCallback, useEffect, useMemo } from 'react';
import { mayUseComputers, useAppStore } from '@/store';
import { loadCompanies } from '@/lib/accounts';
import type { Company } from '@/types';

const NONE: Company[] = [];

/** Without the companies of those who signed up by themselves: they are not for who runs the server to fill. */
export const withoutSignUps = (companies: Company[], own: string | undefined) => companies.filter((c) => !c.signed_up || c.id === own);

/** The companies this account sees (`all` with those of who signed up), and how to call one by its ID. */
export function useCompanies() {
  const allowed = useAppStore(mayUseComputers);
  const all = useAppStore((s) => s.companies) ?? NONE;
  const own = useAppStore((s) => s.auth.user?.company);
  const companies = useMemo(() => withoutSignUps(all, own), [all, own]);

  useEffect(() => {
    if (allowed) void loadCompanies();
  }, [allowed]);

  /**
   * The company's name where there is more than one to tell apart, else "". What is left of a
   * deleted company stays with it, out of everybody else's sight.
   */
  const labelOf = useCallback(
    (id: string | undefined) => {
      const known = all.find((c) => c.id === id);
      if (known) return all.length > 1 ? known.name : '';
      return id && all.length > 0 ? 'Silinmiş firma' : '';
    },
    [all],
  );
  return { companies, all, labelOf };
}
