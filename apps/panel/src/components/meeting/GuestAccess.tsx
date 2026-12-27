'use client';

import { useState } from 'react';
import { Check, Copy, UserPlus } from 'lucide-react';
import { ConfirmButton } from '@/components/EnrollmentPanel';
import { PLAIN, Problem } from '@/components/meeting/parts';
import { useGuests, type GuestList } from '@/hooks/useGuests';
import { describeRepeat } from '@/lib/calendar';
import { copyText } from '@/lib/enrollment';
import { guestInvitation, guestLink } from '@/lib/guests';
import type { Meeting } from '@/lib/meetings';

/** The link for people without an account: opens it, copies it, and says who lets them in. */
export function GuestAccess({ list, title, secureUrl, meeting }: { list: GuestList; title: string; secureUrl: string; meeting?: Meeting }) {
  const { guests, error, busy } = list;
  const [copied, setCopied] = useState<'' | 'done' | 'failed'>('');
  if (!guests) return error ? <Problem text={error} /> : null;

  const link = guestLink(guests.link, secureUrl);
  const copy = async () => {
    setCopied((await copyText(guestInvitation(title, link, meeting, describeRepeat(meeting?.plan ?? null)))) ? 'done' : 'failed');
    setTimeout(() => setCopied(''), 4000);
  };

  return (
    <div className="space-y-3 text-sm">
      {!guests.link ? (
        <>
          <p className="text-muted-foreground">Hesabı olmayan kişiler bu linkle tarayıcıdan katılır, program kurmaz. Kayıtları, bilgisayarlarınızı ve onlar gelmeden önce yazılanları görmezler.</p>
          <button type="button" onClick={() => void list.open(true)} disabled={busy} className={PLAIN}>
            <UserPlus className="h-4 w-4" />
            Misafir linkini aç
          </button>
        </>
      ) : (
        <>
          <p className="select-all break-all rounded-lg bg-muted px-3 py-2">{link}</p>
          <div className="flex flex-wrap items-center gap-2">
            <button type="button" onClick={() => void copy()} className={PLAIN}>
              {copied === 'done' ? <Check className="h-4 w-4" /> : <Copy className="h-4 w-4" />}
              {copied === 'done' ? 'Kopyalandı' : 'Misafir davetini kopyala'}
            </button>
            <ConfirmButton label="Linki kapat" confirmLabel="Evet, link bir daha açılmasın" name="Misafir linki" disabled={busy} onConfirm={() => void list.open(false)} />
          </div>
          {copied === 'failed' && <p>Kopyalanamadı; yukarıdaki linki seçip kopyalayın.</p>}
          <label className="flex cursor-pointer items-start gap-3">
            <input type="checkbox" checked={guests.waits} disabled={busy} onChange={(e) => void list.open(true, e.target.checked)} className="mt-0.5 h-4 w-4 shrink-0 accent-primary" />
            <span>
              Misafirleri ben içeri alayım
              <span className="block text-muted-foreground">{guests.waits ? 'Her misafir kapıda sizin onayınızı bekler.' : 'Hesabı olan biri içerideyken, linki eline geçen herkes doğrudan girer.'}</span>
            </span>
          </label>
        </>
      )}
      {error && <Problem text={error} />}
    </div>
  );
}

/** The same in the list of meetings, for before the meeting. */
export function GuestAccessOf({ meeting, secureUrl }: { meeting: Meeting; secureUrl: string }) {
  return <GuestAccess list={useGuests(meeting.id)} title={meeting.title} secureUrl={secureUrl} meeting={meeting} />;
}
