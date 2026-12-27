import { AlertTriangle } from 'lucide-react';

export const INPUT = 'w-full rounded-lg border border-input bg-background px-3 py-2 text-base focus:outline-none focus:ring-2 focus:ring-primary';
export const PRIMARY = 'inline-flex items-center justify-center gap-2 rounded-lg bg-primary px-4 py-2 text-primary-foreground hover:bg-primary/90 disabled:opacity-50';
export const PLAIN = 'inline-flex items-center justify-center gap-2 rounded-lg border border-border px-3 py-1.5 hover:bg-accent disabled:opacity-50';

export const messageOf = (error: unknown) => (error instanceof Error ? error.message : 'Bilinmeyen hata.');

export function Problem({ text }: { text: string }) {
  return (
    <p role="alert" className="flex items-start gap-2 text-sm text-red-600 dark:text-red-400">
      <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0" />
      {text}
    </p>
  );
}
