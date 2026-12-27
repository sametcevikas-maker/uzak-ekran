import { Gauge } from 'lucide-react';
import { formatBytes } from '@/lib/utils';
import type { Company } from '@/types';

/** What somebody who signed up uses of what they may have. */
export function MemberUsage({ company, limits }: { company: Company; limits: NonNullable<Company['limits']> }) {
  const rows = [
    { label: 'Bilgisayar', used: company.computers, limit: limits.computers, show: String },
    { label: 'Hesap', used: company.accounts, limit: limits.accounts, show: String },
    { label: 'Sohbet dosyaları ve toplantı kayıtları', used: company.storage, limit: limits.storage, show: (n: number) => formatBytes(n) },
  ];
  return (
    <section className="bg-card border border-border rounded-xl p-6 space-y-6">
      <h3 className="flex items-center gap-2 text-lg font-semibold">
        <Gauge className="w-5 h-5" />
        Üyelik kullanımı
      </h3>
      <ul className="space-y-4">
        {rows.map(({ label, used, limit, show }) => (
          <li key={label}>
            <div className="mb-1 flex flex-wrap justify-between gap-x-4 text-sm">
              <span className="font-medium">{label}</span>
              <span className="text-muted-foreground">{used === undefined ? `en çok ${show(limit)}` : `${show(used)} / ${show(limit)}`}</span>
            </div>
            <div className="h-2 overflow-hidden rounded-full bg-muted" aria-hidden>
              <div
                className={`h-full rounded-full ${(used ?? 0) >= limit ? 'bg-red-500' : 'bg-primary'}`}
                style={{ width: `${Math.min(100, (100 * (used ?? 0)) / limit)}%` }}
              />
            </div>
          </li>
        ))}
      </ul>
    </section>
  );
}
