'use client';

import { useRef, useState } from 'react';
import { CalendarDays, CalendarPlus, List, Loader2, Video } from 'lucide-react';
import { CalendarView } from '@/components/meeting/CalendarView';
import { CopyInvitation, MeetingRow, type RowActions } from '@/components/meeting/MeetingRow';
import { INPUT, messageOf, PLAIN, PRIMARY, Problem } from '@/components/meeting/parts';
import { PlanForm } from '@/components/meeting/PlanForm';
import { loadMeetings } from '@/hooks/useMeetingList';
import { describeRepeat } from '@/lib/calendar';
import { formatMeetingTime, groupMeetings, parseMeetingCode, startMeeting, type Meeting } from '@/lib/meetings';
import { useAppStore } from '@/store';

function Section({ title, meetings, ...rest }: { title: string; meetings: Meeting[] } & RowActions) {
  if (meetings.length === 0) return null;
  return (
    <section>
      <h3 className="mb-2 text-lg font-semibold">{title}</h3>
      <ul className="divide-y divide-border rounded-xl border border-border bg-card">
        {meetings.map((m) => (
          <li key={m.id}>
            <MeetingRow meeting={m} {...rest} />
          </li>
        ))}
      </ul>
    </section>
  );
}

/** The meetings page: start one, plan one, join one, and what there was. */
export function MeetingsPanel() {
  const list = useAppStore((s) => s.meetingList);
  const listError = useAppStore((s) => s.meetingListError);
  const setMeetingId = useAppStore((s) => s.setMeetingId);
  const { name, calendar } = useAppStore((s) => s.meetingPrefs);
  const setPrefs = useAppStore((s) => s.setMeetingPrefs);
  /** The form that is open: for a new meeting, or to change one. */
  const [form, setForm] = useState<{ meeting?: Meeting; at?: Date } | null>(null);
  const [planned, setPlanned] = useState<Meeting | null>(null);
  const top = useRef<HTMLDivElement>(null);
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  const startNow = async () => {
    setBusy(true);
    setError('');
    try {
      const meeting = await startMeeting(name ? `${name} ile toplantı` : '');
      setMeetingId(meeting.id);
      void loadMeetings();
    } catch (err) {
      setError(messageOf(err));
    }
    setBusy(false);
  };

  const joinByCode = (e: React.FormEvent) => {
    e.preventDefault();
    const id = parseMeetingCode(code);
    if (!id) return setError('Kod "abc-defg-hij" biçiminde olmalı; toplantının linkini de yapıştırabilirsiniz.');
    setError('');
    setCode('');
    setMeetingId(id);
  };

  const now = Date.now();
  const { live, coming, past } = groupMeetings(list?.meetings ?? [], now);
  const openForm = (what: { meeting?: Meeting; at?: Date }) => {
    setForm(what);
    setPlanned(null);
    top.current?.scrollIntoView({ block: 'start' });
  };
  const rows: RowActions = {
    now,
    onChanged: () => {
      setError('');
      void loadMeetings();
    },
    onError: setError,
    onEdit: (meeting) => openForm({ meeting }),
  };

  return (
    <div ref={top} className={`mx-auto space-y-6 ${calendar ? 'max-w-6xl' : 'max-w-4xl'}`}>
      <div>
        <h2 className="text-2xl font-bold">Toplantılar</h2>
        <p className="text-muted-foreground">Görüntülü ve sesli görüşme, ekran paylaşımı, yazışma.</p>
      </div>

      {!list && !listError && <Loader2 className="h-6 w-6 animate-spin" aria-label="Yükleniyor" />}
      {listError && <Problem text={listError} />}
      {list && !list.available && (
        <p className="rounded-xl border border-border bg-card p-4 text-muted-foreground">
          Bu sunucuda toplantı kurulu değil. Kurulumu kullanım kılavuzunun &quot;Toplantılar&quot; bölümünde anlatılıyor.
        </p>
      )}

      {list?.available && (
        <>
          {!list.mediaUp && <Problem text="Toplantı sunucusu yanıt vermiyor; şu an toplantıya katılınamaz." />}
          <div className="flex flex-wrap items-center gap-3">
            {list.canCreate && (
              <>
                <button type="button" onClick={() => void startNow()} disabled={busy} className={PRIMARY}>
                  {busy ? <Loader2 className="h-4 w-4 animate-spin" /> : <Video className="h-4 w-4" />}
                  Hemen başlat
                </button>
                <button
                  type="button"
                  onClick={() => openForm({})}
                  disabled={!!form && !form.meeting}
                  className={PLAIN.replace('px-3 py-1.5', 'px-4 py-2')}
                >
                  <CalendarPlus className="h-4 w-4" />
                  Planla
                </button>
              </>
            )}
            <form onSubmit={joinByCode} className="flex min-w-0 flex-1 basis-64 gap-2">
              <input
                value={code}
                onChange={(e) => setCode(e.target.value)}
                placeholder="Kod ya da link"
                aria-label="Toplantı kodu ya da linki"
                autoCapitalize="none"
                autoComplete="off"
                spellCheck={false}
                className={INPUT}
              />
              <button type="submit" disabled={!code.trim()} className={PLAIN}>
                Katıl
              </button>
            </form>
          </div>
          {error && <Problem text={error} />}

          {form && (
            <PlanForm
              key={form.meeting?.id ?? form.at?.getTime() ?? 'new'}
              {...form}
              onCancel={() => setForm(null)}
              onPlanned={(meeting) => {
                setForm(null);
                setPlanned(meeting);
                void loadMeetings();
              }}
            />
          )}
          {planned && (
            <div role="status" className="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-green-600/40 bg-green-600/10 p-4">
              <p>
                <span className="font-medium">{planned.title}</span> planlandı: {[formatMeetingTime(planned.startsAt!), describeRepeat(planned.plan)].filter(Boolean).join(' · ')}.
              </p>
              <CopyInvitation meeting={planned} />
            </div>
          )}

          <div role="group" aria-label="Görünüm" className="inline-flex rounded-lg border border-border p-1 text-sm">
            {[
              { label: 'Liste', on: !calendar, Icon: List },
              { label: 'Takvim', on: !!calendar, Icon: CalendarDays },
            ].map(({ label, on, Icon }) => (
              <button
                key={label}
                type="button"
                aria-pressed={on}
                onClick={() => setPrefs({ calendar: label === 'Takvim' })}
                className={`inline-flex items-center gap-2 rounded-md px-3 py-1.5 ${on ? 'bg-primary text-primary-foreground' : 'hover:bg-accent'}`}
              >
                <Icon className="h-4 w-4" />
                {label}
              </button>
            ))}
          </div>

          {calendar ? (
            <CalendarView canPlan={list.canCreate} onPlan={(at) => openForm({ at })} {...rows} />
          ) : (
            <>
              <Section title="Şu an süren" meetings={live} {...rows} />
              <Section title="Planlanan" meetings={coming} {...rows} />
              <Section title="Önceki" meetings={past} {...rows} />
              {list.meetings.length === 0 && <p className="text-muted-foreground">Henüz toplantı yok.</p>}
            </>
          )}
        </>
      )}
    </div>
  );
}
