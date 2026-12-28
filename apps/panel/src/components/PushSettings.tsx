'use client';

import { useEffect, useState } from 'react';
import { Bell } from 'lucide-react';
import { PLAIN, PRIMARY } from '@/components/chat/parts';
import { PushError, pushPlace, tryPush, turnOffPush, turnOnPush, type PushPlace } from '@/lib/push';
import { useChatStore } from '@/store/chat';
import { usePushStore } from '@/store/push';

/** How long the server waits before it sends the trial. */
const TRIAL_SECONDS = 5;

async function trial(): Promise<string> {
  if (await tryPush()) return 'Bildirim bu cihaza ulaştı. Görmediyseniz cihazın bildirim ayarlarına ve Odak ya da Rahatsız Etme kipine bakın.';
  throw new PushError('Bildirim gönderildi ama bu cihaza ulaşmadı. Bildirimleri bu cihazda kapatıp yeniden açın, sonra bir daha deneyin.');
}

/** Where this browser stands; null until the page is there. */
export function usePushPlace(): PushPlace | null {
  const [place, setPlace] = useState<PushPlace | null>(null);
  useEffect(() => setPlace(pushPlace()), []);
  return place;
}

/** Turning notifications on and off on this device. */
export function PushSettings() {
  const place = usePushPlace();
  const serverKey = useChatStore((s) => s.overview?.pushKey ?? '');
  const secureUrl = useChatStore((s) => s.overview?.secureUrl ?? '');
  const { device, text } = usePushStore();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');
  const [note, setNote] = useState('');

  /** Does it; what `action` returns, if it is text, is said afterwards. */
  const run = async (action: () => Promise<string | void>, during = '') => {
    setBusy(true);
    setProblem('');
    setNote(during);
    try {
      setNote((await action()) ?? '');
    } catch (error) {
      setNote('');
      setProblem(error instanceof PushError ? error.message : 'Olmadı. Lütfen tekrar deneyin.');
    }
    setBusy(false);
  };

  if (!place) return null;
  return (
    <div className="space-y-4 text-sm">
      <p className="text-muted-foreground">Panel kapalıyken ya da telefonun ekranı kapalıyken gelen arama ve mesajları bu cihaz haber verir.</p>
      {body()}
      {note && <p role="status">{note}</p>}
      {problem && (
        <p role="alert" className="text-red-600 dark:text-red-400">
          {problem}
        </p>
      )}
    </div>
  );

  function body() {
    if (place === 'program') return <p>Bu pencerede haberi Uzak Ekran programı verir; burada yapılacak bir şey yok.</p>;
    if (place === 'insecure') {
      return (
        <p>
          Bildirim yalnız güvenli (https) adreste çalışır.{' '}
          {secureUrl ? (
            <a href={secureUrl} className="font-medium underline">
              Güvenli adresi aç
            </a>
          ) : (
            'Bu sunucunun https adresi henüz ayarlanmamış.'
          )}
        </p>
      );
    }
    if (!serverKey) return <p>Bu sunucuda bildirimler açık değil. Yöneticinin panelin https adresini sunucuya yazması gerekir.</p>;
    if (place === 'install') {
      return (
        <div className="space-y-2">
          <p>iPhone ve iPad, bildirimi yalnız ana ekrana eklenen sayfaya verir:</p>
          <ol className="list-decimal space-y-1 pl-5">
            <li>Bu sayfayı Safari&apos;de açın, Paylaş düğmesine, sonra “Ana Ekrana Ekle”ye dokunun.</li>
            <li>Ana ekrandaki UzakEkran simgesinden açıp giriş yapın.</li>
            <li>Sohbet sayfasındaki zil düğmesinden bildirimleri açın.</li>
          </ol>
        </div>
      );
    }
    if (place === 'unsupported') return <p>Bu tarayıcı, sayfa kapalıyken bildirim gösteremiyor.</p>;
    if (!device) {
      return (
        <>
          {Notification.permission === 'denied' && (
            <p>Bildirim izni bu site için kapalı. iPhone&apos;da Ayarlar → Bildirimler → UzakEkran&apos;dan, tarayıcıda adresin yanındaki simgeden izin verin.</p>
          )}
          <button type="button" disabled={busy} onClick={() => void run(() => turnOnPush(serverKey, false))} className={PRIMARY}>
            <Bell className="h-4 w-4" /> Bu cihazda aç
          </button>
        </>
      );
    }
    return (
      <>
        <label className="flex cursor-pointer items-start gap-3">
          <input type="checkbox" checked={text} disabled={busy} onChange={(e) => void run(() => turnOnPush(serverKey, e.target.checked))} className="mt-1 rounded border-input" />
          <span>
            Mesajın metni de görünsün
            <span className="block text-muted-foreground">Kapalıyken yalnız kimin yazdığı görünür. Kilitli ekranı başkaları da görebilir.</span>
          </span>
        </label>
        <div className="flex flex-wrap gap-2">
          <button
            type="button"
            disabled={busy}
            onClick={() => void run(trial, `Bildirim ${TRIAL_SECONDS} saniye sonra gelecek. Telefonu şimdi kilitleyebilirsiniz.`)}
            className={PLAIN}
          >
            Deneme gönder
          </button>
          <button type="button" disabled={busy} onClick={() => void run(turnOffPush)} className={PLAIN}>
            Bu cihazda kapat
          </button>
        </div>
      </>
    );
  }
}
