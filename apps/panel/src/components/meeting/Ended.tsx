import { PLAIN, PRIMARY } from '@/components/meeting/parts';

/** What is left of a meeting that is over for this person. */
export function Ended({ text, onBack, onClose }: { text: string; onBack?: () => void; onClose?: () => void }) {
  return (
    <div className="flex h-full flex-col items-center justify-center gap-6 p-4 text-center">
      <p className="text-xl" role="status">
        {text}
      </p>
      <div className="flex flex-wrap justify-center gap-3">
        {onBack && (
          <button type="button" onClick={onBack} className={PRIMARY}>
            Yeniden katıl
          </button>
        )}
        {onClose && (
          <button type="button" onClick={onClose} className={PLAIN.replace('px-3 py-1.5', 'px-4 py-2')}>
            Kapat
          </button>
        )}
      </div>
    </div>
  );
}
