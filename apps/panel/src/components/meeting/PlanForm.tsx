'use client';

import { useEffect, useState } from 'react';
import { CalendarPlus, Loader2 } from 'lucide-react';
import { INPUT, messageOf, PLAIN, PRIMARY, Problem } from '@/components/meeting/parts';
import { changeMeeting, DAY_NAMES, daysHere, daysOf, formatMinutes, isoDay, planMeeting, repeatChoice, REPEATS, type RepeatChoice } from '@/lib/calendar';
import { fetchMeeting, fetchPeople, formatFullTime, nextHalfHour, toTimeField, type Meeting, type Person } from '@/lib/meetings';

const LENGTHS = [15, 30, 45, 60, 90, 120, 180, 240, 480];

/** Plans a meeting: a name, when, and who sees it in their own list. `meeting`: changes that one. */
export function PlanForm({ meeting, at, onPlanned, onCancel }: { meeting?: Meeting; at?: Date; onPlanned: (meeting: Meeting) => void; onCancel: () => void }) {
  const plan = meeting?.plan ?? null;
  const [before] = useState(() => (meeting ? toTimeField(new Date(plan?.firstAt ?? meeting.startsAt ?? '')) : ''));
  const [title, setTitle] = useState(meeting?.title ?? '');
  const [when, setWhen] = useState(() => before || toTimeField(at ?? nextHalfHour(new Date())));
  const [minutes, setMinutes] = useState(plan?.minutes ?? 60);
  const [repeat, setRepeat] = useState<RepeatChoice>(() => repeatChoice(plan));
  // Until days are chosen, it is the day of the first one.
  const [days, setDays] = useState<number[] | null>(() => (plan?.repeat === 'weekly' ? daysHere(plan) : null));
  const [until, setUntil] = useState(plan?.until ?? '');
  const [people, setPeople] = useState<Person[] | null>(null);
  const [invited, setInvited] = useState<string[] | null>(meeting ? null : []);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const id = meeting?.id;
  useEffect(() => {
    let gone = false;
    const fail = (err: unknown) => {
      if (!gone) setError(messageOf(err));
    };
    fetchPeople().then((found) => {
      if (!gone) setPeople(found);
    }, fail);
    if (id) {
      fetchMeeting(id).then((found) => {
        if (!gone) setInvited(found.invited);
      }, fail);
    }
    return () => {
      gone = true;
    };
  }, [id]);

  const startsAt = when ? new Date(when) : null;
  const valid = startsAt && !Number.isNaN(startsAt.getTime()) ? startsAt : null;
  const chosen = days ?? (valid ? [isoDay(valid)] : []);
  const { repeat: kind, every } = REPEATS[repeat];

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!valid) return setError('Toplantının gününü ve saatini seçin.');
    const now = new Date();
    // The minute that is running still counts: the field has no seconds. One that
    // repeats may have begun long ago, and keep that when something else changes.
    if (valid.getTime() <= now.getTime() - 60_000 && when !== before && !(meeting && kind)) return setError(`${formatFullTime(valid)} geçmişte kaldı. Şu an ${formatFullTime(now)}.`);
    if (meeting && !title.trim()) return setError('Toplantının adını yazın.');
    if (kind === 'weekly' && chosen.length === 0) return setError('Haftanın hangi günleri olacağını seçin.');
    if (kind && until && until < when.slice(0, 10)) return setError('Son gün, ilk toplantıdan önce olamaz.');
    if (!invited) return; // not known yet
    const input = { title, startsAt: valid, minutes, repeat: kind, every, days: daysOf(repeat, chosen), until: kind ? until : '', invited };
    setBusy(true);
    setError('');
    try {
      onPlanned(await (meeting ? changeMeeting(meeting.id, input) : planMeeting(input)));
    } catch (err) {
      setError(messageOf(err));
      setBusy(false);
    }
  };

  return (
    <form onSubmit={submit} className="space-y-4 rounded-xl border border-border bg-card p-4 sm:p-6" noValidate>
      <h3 className="text-lg font-semibold">{meeting ? 'Toplantıyı düzenle' : 'Toplantı planla'}</h3>
      <div className="grid gap-4 sm:grid-cols-2">
        <label className="block sm:col-span-2">
          <span className="mb-1 block text-sm font-medium">Adı</span>
          <input value={title} onChange={(e) => setTitle(e.target.value)} maxLength={120} placeholder="Haftalık toplantı" className={INPUT} />
        </label>
        <label className="block">
          <span className="mb-1 block text-sm font-medium">{kind ? 'İlk toplantı' : 'Ne zaman'}</span>
          <input type="datetime-local" value={when} min={meeting ? undefined : toTimeField(new Date())} onChange={(e) => setWhen(e.target.value)} required className={INPUT} />
        </label>
        <label className="block">
          <span className="mb-1 block text-sm font-medium">Süresi</span>
          <select value={minutes} onChange={(e) => setMinutes(Number(e.target.value))} className={INPUT}>
            {(LENGTHS.includes(minutes) ? LENGTHS : [...LENGTHS, minutes])
              .slice()
              .sort((a, b) => a - b)
              .map((m) => (
                <option key={m} value={m}>
                  {formatMinutes(m)}
                </option>
              ))}
          </select>
        </label>
        <label className="block">
          <span className="mb-1 block text-sm font-medium">Tekrar</span>
          <select value={repeat} onChange={(e) => setRepeat(e.target.value as RepeatChoice)} className={INPUT}>
            {Object.entries(REPEATS).map(([value, { label }]) => (
              <option key={value} value={value}>
                {label}
              </option>
            ))}
          </select>
        </label>
        {kind && (
          <label className="block">
            <span className="mb-1 block text-sm font-medium">Son gün (boşsa sürer)</span>
            <input type="date" value={until} min={when.slice(0, 10)} onChange={(e) => setUntil(e.target.value)} className={INPUT} />
          </label>
        )}
        {(repeat === 'weekly' || repeat === 'biweekly') && (
          <fieldset className="sm:col-span-2">
            <legend className="mb-1 text-sm font-medium">Günler</legend>
            <div className="flex flex-wrap gap-2">
              {DAY_NAMES.map((name, i) => {
                const on = chosen.includes(i + 1);
                return (
                  <button
                    key={name}
                    type="button"
                    aria-pressed={on}
                    onClick={() => setDays(on ? chosen.filter((d) => d !== i + 1) : [...chosen, i + 1])}
                    className={`h-11 min-w-11 rounded-lg border px-2 text-sm ${on ? 'border-primary bg-primary text-primary-foreground' : 'border-border hover:bg-accent'}`}
                  >
                    {name}
                  </button>
                );
              })}
            </div>
          </fieldset>
        )}
      </div>
      {people && people.length > 0 && invited && (
        <fieldset>
          <legend className="mb-1 text-sm font-medium">Kimler katılacak</legend>
          <p className="mb-2 text-sm text-muted-foreground">Seçtiğiniz kişiler toplantıyı kendi panellerinde görür. Daveti sonra kopyalayıp da gönderebilirsiniz; hesabı olmayanlar için planladıktan sonra &quot;Misafir linki&quot;ni açın.</p>
          <div className="grid max-h-60 gap-1 overflow-y-auto sm:grid-cols-2">
            {people.map((p) => (
              <label key={p.id} className="flex cursor-pointer items-center gap-3 rounded-lg px-2 py-1.5 hover:bg-accent">
                <input
                  type="checkbox"
                  checked={invited.includes(p.id)}
                  onChange={(e) => setInvited(e.target.checked ? [...invited, p.id] : invited.filter((other) => other !== p.id))}
                  className="h-4 w-4 accent-primary"
                />
                <span className="min-w-0">
                  <span className="block truncate">{p.name}</span>
                  <span className="block truncate text-sm text-muted-foreground">{p.email}</span>
                </span>
              </label>
            ))}
          </div>
        </fieldset>
      )}
      {error && <Problem text={error} />}
      <div className="flex gap-2">
        <button type="submit" disabled={busy || !invited} className={PRIMARY}>
          {busy ? <Loader2 className="h-4 w-4 animate-spin" /> : <CalendarPlus className="h-4 w-4" />}
          {meeting ? 'Kaydet' : 'Planla'}
        </button>
        <button type="button" onClick={onCancel} className={PLAIN}>
          Vazgeç
        </button>
      </div>
    </form>
  );
}
