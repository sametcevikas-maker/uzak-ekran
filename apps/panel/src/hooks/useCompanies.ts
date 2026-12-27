'use client';

import { useCallback, useEffect } from 'react';
import { mayUseComputers, useAppStore } from '@/store';
import { loadCompanies } from '@/lib/accounts';
import type { Company } from '@/types';

const NONE: Company[] = [];

/** The companies this account sees, and how to call one by its ID. */
export function useCompanies() {
  const allowed = useAppStore(mayUseComputers);
  const companies = useAppStore((s) => s.companies) ?? NONE;

  useEffect(() => {
    if (allowed) void loadCompanies();
  }, [allowed]);

  /**
   * The company's name where there is more than one to tell apart, else "". What is left of a
   * deleted company stays with it, out of everybody else's sight.
   */
  const labelOf = useCallback(
    (id: string | undefined) => {
      const known = companies.find((c) => c.id === id);
      if (known) return companies.length > 1 ? known.name : '';
      return id && companies.length > 0 ? 'Silinmiş firma' : '';
    },
    [companies],
  );
  return { companies, labelOf };
}
