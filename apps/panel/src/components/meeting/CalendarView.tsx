'use client';

import { useEffect, useRef, useState } from 'react';
import { ChevronLeft, ChevronRight, Loader2, Repeat, Smartphone, X } from 'lucide-react';
import { CalendarFeed } from '@/components/meeting/CalendarFeed';
import { MeetingRow, type RowActions } from '@/components/meeting/MeetingRow';
import { messageOf, PLAIN, Problem } from '@/components/meeting/parts';
import { COMPACT_QUERY, useMediaQuery } from '@/hooks/useMediaQuery';
import { addDays, DAY_NAMES, fetchCalendar, hourAndMinute, isoDay, layOutDay, weekStart, weekTitle, type Block, type Occurrence } from '@/lib/calendar';
import { useAppStore } from '@/store';

/** How high an hour is, in pixels. */
const HOUR = 48;
/** The hour at the top of the grid at first. */
const MORNING = 7.5;

const isLive = ({ meeting, startsAt, endsAt }: Occurrence, now: number) => meeting.people > 0 && !meeting.endedAt && startsAt.getTime() - 15 * 60_000 < now && now < endsAt.getTime();

/** A week of meetings: a grid of hours, or on a phone a list of days. */
export function CalendarView({ canPlan, onPlan, ...actions }: { canPlan: boolean; onPlan: (at: Date) => void } & RowActions) {
  const { now, onChanged } = actions;
  const compact = useMediaQuery(COMPACT_QUERY);
  const list = useAppStore((s) => s.meetingList); // a new one every few seconds
  const [monday, setMonday] = useState(() => weekStart(new Date()));
  const [week, setWeek] = useState<{ monday: Date; all: Occurrence[] } | null>(null);
  const [error, setError] = useState('');
  const [open, setOpen] = useState<Occurrence | null>(null);
  const [connecting, setConnecting] = useState(false);

  useEffect(() => {
    let gone = false;
    fetchCalendar(monday, addDays(monday, 7)).then(
      (all) => {
        if (gone) return;
        setWeek({ monday, all });
        setError('');
        // What is open may have changed, or be gone.
        setOpen((o) => o && (all.find((x) => x.meeting.id === o.meeting.id && x.startsAt.getTime() === o.startsAt.getTime()) ?? null));
      },
      (e: unknown) => {
        if (!gone) setError(messageOf(e));
      },
    );
    return () => {
      gone = true;
    };
  }, [monday, list]);

  const shown = week?.monday === monday ? week.all : null;
  const days = Array.from({ length: 7 }, (_, i) => addDays(monday, i));
  const thisWeek = weekStart(new Date(now)).getTime() === monday.getTime();
  const step = (weeks: number) => {
    setMonday(addDays(monday, 7 * weeks));
    setOpen(null);
  };

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center gap-2">
        <button type="button" onClick={() => step(-1)} className={PLAIN.replace('px-3', 'px-2')} aria-label="Önceki hafta">
          <ChevronLeft className="h-5 w-5" />
        </button>
        <button type="button" onClick={() => setMonday(weekStart(new Date()))} disabled={thisWeek} className={PLAIN}>
          Bu hafta
        </button>
        <button type="button" onClick={() => step(1)} className={PLAIN.replace('px-3', 'px-2')} aria-label="Sonraki hafta">
          <ChevronRight className="h-5 w-5" />
        </button>
        <h3 className="mr-auto font-semibold" aria-live="polite">
          {weekTitle(monday)}
        </h3>
        {!shown && !error && <Loader2 className="h-5 w-5 animate-spin text-muted-foreground" aria-label="Yükleniyor" />}
        <button type="button" onClick={() => setConnecting(!connecting)} aria-expanded={connecting} className={PLAIN}>
          <Smartphone className="h-4 w-4" /> Telefon takvimi
        </button>
      </div>
      {connecting && <CalendarFeed />}
      {error && <Problem text={error} />}
      {compact ? (
        <Agenda days={days} all={shown} now={now} onOpen={setOpen} />
      ) : (
        <Grid days={days} all={shown ?? []} now={now} onOpen={setOpen} onPlan={canPlan ? onPlan : undefined} />
      )}
      {open && (
        <Details onClose={() => setOpen(null)}>
          <MeetingRow
            meeting={open.meeting}
            occurrence={open}
            {...actions}
            onChanged={() => {
              setOpen(null);
              onChanged();
            }}
            onEdit={(meeting) => {
              setOpen(null);
              actions.onEdit(meeting);
            }}
          />
        </Details>
      )}
    </div>
  );
}

function Details({ onClose, children }: { onClose: () => void; children: React.ReactNode }) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);
  return (
    <div className="fixed inset-0 z-40 flex items-center justify-center bg-black/60 p-4" onClick={onClose}>
      <div role="dialog" aria-modal="true" aria-label="Toplantı" className="max-h-full w-full max-w-lg overflow-y-auto rounded-xl border border-border bg-card shadow-2xl" onClick={(e) => e.stopPropagation()}>
        <div className="flex justify-end px-2 pt-2">
          <button type="button" onClick={onClose} className="flex h-10 w-10 items-center justify-center rounded-lg hover:bg-accent" aria-label="Kapat" autoFocus>
            <X className="h-5 w-5" />
          </button>
        </div>
        {children}
      </div>
    </div>
  );
}

/** How one looks: it is on now, over, or to come. */
function look(o: Occurrence, now: number): string {
  if (isLive(o, now)) return 'border-green-600 bg-green-600/20 hover:bg-green-600/30';
  if (o.endsAt.getTime() <= now || o.meeting.endedAt) return 'border-muted-foreground/50 bg-muted text-muted-foreground hover:bg-muted/70';
  return 'border-primary bg-primary/20 hover:bg-primary/30';
}

const nameFor = (o: Occurrence) => `${o.meeting.title}, ${DAY_NAMES[isoDay(o.startsAt) - 1]} ${hourAndMinute(o.startsAt)}`;

function Grid({ days, all, now, onOpen, onPlan }: { days: Date[]; all: Occurrence[]; now: number; onOpen: (o: Occurrence) => void; onPlan?: (at: Date) => void }) {
  const box = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (box.current) box.current.scrollTop = MORNING * HOUR;
  }, []);
  const today = new Date(now);
  const columns = 'grid grid-cols-[3.5rem_repeat(7,minmax(0,1fr))]';

  return (
    <div ref={box} className="relative h-[calc(100dvh-20rem)] min-h-96 overflow-y-auto rounded-xl border border-border bg-card">
      <div className={`${columns} sticky top-0 z-20 border-b border-border bg-card`}>
        <span />
        {days.map((day, i) => {
          const isToday = day.toDateString() === today.toDateString();
          return (
            <span key={i} className="border-l border-border py-2 text-center text-sm" aria-current={isToday ? 'date' : undefined}>
              <span className="text-muted-foreground">{DAY_NAMES[i]}</span>{' '}
              <span className={isToday ? 'rounded-full bg-primary px-2 py-0.5 font-semibold text-primary-foreground' : 'font-semibold'}>{day.getDate()}</span>
            </span>
          );
        })}
      </div>
      <div className={`${columns} relative`} style={{ height: 24 * HOUR }}>
        <div aria-hidden="true">
          {Array.from({ length: 23 }, (_, i) => (
            <span key={i} className="absolute left-0 w-12 -translate-y-1/2 text-right text-xs tabular-nums text-muted-foreground" style={{ top: (i + 1) * HOUR }}>
              {String(i + 1).padStart(2, '0')}:00
            </span>
          ))}
        </div>
        {days.map((day, i) => (
          <div
            key={i}
            data-day={i + 1}
            className={`relative border-l border-border ${onPlan ? 'cursor-pointer' : ''}`}
            style={{ backgroundImage: `repeating-linear-gradient(to bottom, hsl(var(--border)) 0 1px, transparent 1px ${HOUR}px)` }}
            title={onPlan && 'Boş bir saate tıklayıp toplantı planlayın'}
            onClick={
              onPlan &&
              ((e) => {
                const half = Math.floor(((e.clientY - e.currentTarget.getBoundingClientRect().top) / HOUR) * 2);
                onPlan(new Date(day.getFullYear(), day.getMonth(), day.getDate(), 0, half * 30));
              })
            }
          >
            {layOutDay(all, day).map((block) => (
              <Event key={`${block.occurrence.meeting.id} ${block.top}`} block={block} now={now} onOpen={onOpen} />
            ))}
            {day.toDateString() === today.toDateString() && (
              <span className="pointer-events-none absolute inset-x-0 z-10 h-0.5 bg-red-500" style={{ top: (today.getHours() + today.getMinutes() / 60) * HOUR }} aria-hidden="true" />
            )}
          </div>
        ))}
      </div>
    </div>
  );
}

function Event({ block: { occurrence, top, height, lane, lanes }, now, onOpen }: { block: Block; now: number; onOpen: (o: Occurrence) => void }) {
  const { meeting, startsAt } = occurrence;
  return (
    <button
      type="button"
      aria-label={nameFor(occurrence)}
      title={nameFor(occurrence)}
      onClick={(e) => {
        e.stopPropagation();
        onOpen(occurrence);
      }}
      className={`absolute flex flex-col overflow-hidden rounded-md border-l-4 px-1.5 text-left text-xs leading-4 ${height < 1 ? 'justify-center' : 'pt-1'} ${look(occurrence, now)}`}
      style={{ top: top * HOUR + 1, height: height * HOUR - 2, left: `calc(${(100 * lane) / lanes}% + 2px)`, width: `calc(${100 / lanes}% - 4px)` }}
    >
      <span className={`font-medium ${height < 1 ? 'block truncate' : 'line-clamp-2 shrink-0'}`}>{meeting.title}</span>
      {height >= 0.75 && (
        <span className="flex items-center gap-1 opacity-80">
          {hourAndMinute(startsAt)}
          {meeting.plan?.repeat && <Repeat className="h-3 w-3 shrink-0" aria-hidden="true" />}
        </span>
      )}
    </button>
  );
}

function Agenda({ days, all, now, onOpen }: { days: Date[]; all: Occurrence[] | null; now: number; onOpen: (o: Occurrence) => void }) {
  const today = new Date(now).toDateString();
  const filled = days.map((day) => ({ day, blocks: layOutDay(all ?? [], day) })).filter(({ day, blocks }) => blocks.length > 0 || day.toDateString() === today);
  return (
    <div className="space-y-4">
      {filled.map(({ day, blocks }) => (
        <section key={day.getTime()}>
          <h4 className="mb-1 font-medium">
            {day.toLocaleDateString('tr-TR', { weekday: 'long', day: 'numeric', month: 'long' })}
            {day.toDateString() === today && <span className="text-primary"> · bugün</span>}
          </h4>
          {blocks.length === 0 && <p className="text-sm text-muted-foreground">Toplantı yok.</p>}
          <ul className="space-y-2">
            {blocks.map(({ occurrence }) => (
              <li key={`${occurrence.meeting.id} ${occurrence.startsAt.getTime()}`}>
                <button type="button" onClick={() => onOpen(occurrence)} className={`flex w-full gap-3 rounded-lg border-l-4 p-3 text-left ${look(occurrence, now)}`} aria-label={nameFor(occurrence)}>
                  <span className="shrink-0 tabular-nums">
                    {hourAndMinute(occurrence.startsAt)}
                    <span className="block text-sm opacity-70">{hourAndMinute(occurrence.endsAt)}</span>
                  </span>
                  <span className="min-w-0">
                    <span className="block break-words font-medium">{occurrence.meeting.title}</span>
                    <span className="flex items-center gap-1.5 text-sm opacity-80">
                      {occurrence.meeting.hostName}
                      {occurrence.meeting.plan?.repeat && <Repeat className="h-3.5 w-3.5" aria-hidden="true" />}
                    </span>
                  </span>
                </button>
              </li>
            ))}
          </ul>
        </section>
      ))}
      {all?.length === 0 && filled.length === 0 && <p className="text-muted-foreground">Bu hafta toplantı yok.</p>}
    </div>
  );
}
