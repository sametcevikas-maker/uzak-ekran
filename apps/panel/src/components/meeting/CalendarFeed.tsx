'use client';

import { useEffect, useState } from 'react';
import { CalendarCheck, Check, Copy, Loader2 } from 'lucide-react';
import { ConfirmButton } from '@/components/EnrollmentPanel';
import { INPUT, messageOf, PLAIN, PRIMARY, Problem } from '@/components/meeting/parts';
import { feedAddress, fetchFeed, subscribeAddress, switchFeed } from '@/lib/calendar';
import { copyText } from '@/lib/enrollment';
import { useAppStore } from '@/store';

/** The address under which a phone's own calendar follows this account's meetings. */
export function CalendarFeed() {
  const secureUrl = useAppStore((s) => s.meetingList?.secureUrl ?? '');
  const [token, setToken] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [copied, setCopied] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    fetchFeed().then(setToken, (e: unknown) => setError(messageOf(e)));
  }, []);

  const change = async (on: boolean) => {
    setBusy(true);
    setError('');
    try {
      setToken(await switchFeed(on));
    } catch (e) {
      setError(messageOf(e));
    }
    setBusy(false);
  };

  const address = token ? feedAddress(token, secureUrl) : '';
  const copy = async () => {
    if (!(await copyText(address))) return setError('Kopyalanamadı; adresi seçip kendiniz kopyalayın.');
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  };

  return (
    <section aria-label="Telefon takvimi" className="space-y-3 rounded-xl border border-border bg-card p-4">
      <p className="text-sm text-muted-foreground">
        Toplantılarınız telefonunuzun ya da bilgisayarınızın kendi takviminde de görünsün. Orası bu adresi arada bir kendisi okur; planladığınız, değiştirdiğiniz ve sildiğiniz toplantılar oraya da geçer.
      </p>
      {error && <Problem text={error} />}
      {token === null && !error && <Loader2 className="h-5 w-5 animate-spin" aria-label="Yükleniyor" />}
      {token === '' && (
        <button type="button" onClick={() => void change(true)} disabled={busy} className={PRIMARY}>
          <CalendarCheck className="h-4 w-4" /> Takvim adresi oluştur
        </button>
      )}
      {token && (
        <>
          <div className="flex flex-wrap gap-2">
            <input value={address} readOnly onFocus={(e) => e.target.select()} aria-label="Takvim adresi" className={`${INPUT} min-w-0 flex-1 basis-64 text-sm`} />
            <button type="button" onClick={() => void copy()} className={PLAIN}>
              {copied ? <Check className="h-4 w-4" /> : <Copy className="h-4 w-4" />}
              {copied ? 'Kopyalandı' : 'Kopyala'}
            </button>
            <a href={subscribeAddress(address)} className={PLAIN}>
              <CalendarCheck className="h-4 w-4" /> Bu cihazın takvimine bağla
            </a>
          </div>
          <ul className="list-disc space-y-1 pl-5 text-sm text-muted-foreground">
            <li>Düğme açılmazsa iPhone&apos;da: Ayarlar → Uygulamalar → Takvim → Takvim Hesapları → Hesap Ekle → Diğer → Abone Olunan Takvim Ekle, adresi yapıştırın.</li>
            <li>Telefon bu sunucuya ulaşamazken (örneğin VPN kapalıyken) takvim yenilenmez, eski hali görünür.</li>
            <li>Google Takvim adresi kendi sunucularından okur; bu sunucu internete açık değilse çalışmaz. Orada toplantıdaki &quot;Takvime ekle&quot;yi kullanın.</li>
            <li>Adresi bilen herkes toplantılarınızın adını, saatini ve linkini görür. Başkasının eline geçtiyse yenileyin.</li>
          </ul>
          <div className="flex flex-wrap gap-2 text-sm">
            <ConfirmButton label="Adresi yenile" confirmLabel="Evet, eskisi çalışmasın" name="Takvim" disabled={busy} onConfirm={() => void change(true)} />
            <ConfirmButton label="Kapat" confirmLabel="Evet, adresi kaldır" name="Takvim" disabled={busy} onConfirm={() => void change(false)} />
          </div>
        </>
      )}
    </section>
  );
}
