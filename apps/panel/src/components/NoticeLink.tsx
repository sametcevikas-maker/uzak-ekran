'use client';

import { useEffect, useState } from 'react';
import { X } from 'lucide-react';
import { readNotice } from '@/lib/signup';

/** Opens the text on what the server does with personal data (KVKK). It informs; nobody is asked to agree to it. */
export function NoticeLink() {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button type="button" onClick={() => setOpen(true)} className="text-primary hover:underline">
        Kişisel verilerin işlenmesine ilişkin aydınlatma metni
      </button>
      {open && <NoticeDialog onClose={() => setOpen(false)} />}
    </>
  );
}

function NoticeDialog({ onClose }: { onClose: () => void }) {
  // Undefined while it loads, null when it did not.
  const [text, setText] = useState<string | null>();

  useEffect(() => {
    let gone = false;
    void readNotice().then((t) => !gone && setText(t));
    return () => {
      gone = true;
    };
  }, []);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onClose();
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/50 p-4">
      <div role="dialog" aria-modal="true" aria-label="Aydınlatma metni" className="flex max-h-full w-full max-w-2xl flex-col rounded-xl border border-border bg-card text-left shadow-xl">
        <div className="flex justify-end border-b border-border p-2">
          <button type="button" autoFocus onClick={onClose} aria-label="Kapat" className="rounded-lg p-2 hover:bg-accent">
            <X className="h-5 w-5" />
          </button>
        </div>
        <div tabIndex={0} className="select-text space-y-3 overflow-y-auto p-5 text-sm leading-relaxed text-foreground">
          {text === undefined ? 'Yükleniyor…' : text === null ? 'Metin açılamadı. Lütfen tekrar deneyin.' : blocksOf(text).map(show)}
        </div>
      </div>
    </div>
  );
}

type Block = { kind: 'title' | 'heading' | 'text'; text: string } | { kind: 'list'; items: string[] };

/** The little Markdown such a text needs: "# " and "## " headings, "- " lists, and paragraphs between empty lines. */
export function blocksOf(text: string): Block[] {
  const blocks: Block[] = [];
  let open: Block | null = null;
  for (const line of text.split(/\r?\n/).map((l) => l.trim())) {
    const [, mark, rest] = /^(##?|-)\s+(.*)$/.exec(line) ?? [];
    if (!line) {
      open = null;
    } else if (mark === '-') {
      if (open?.kind === 'list') open.items.push(rest);
      else blocks.push((open = { kind: 'list', items: [rest] }));
    } else if (mark) {
      blocks.push({ kind: mark === '#' ? 'title' : 'heading', text: rest });
      open = null;
    } else if (open?.kind === 'list') {
      open.items[open.items.length - 1] += ` ${line}`;
    } else if (open) {
      (open as { text: string }).text += ` ${line}`;
    } else {
      blocks.push((open = { kind: 'text', text: line }));
    }
  }
  return blocks;
}

function show(block: Block, key: number) {
  switch (block.kind) {
    case 'title':
      return (
        <h2 key={key} className="text-lg font-semibold">
          {block.text}
        </h2>
      );
    case 'heading':
      return (
        <h3 key={key} className="pt-2 font-semibold">
          {block.text}
        </h3>
      );
    case 'list':
      return (
        <ul key={key} className="list-disc space-y-1 pl-5">
          {block.items.map((item, i) => (
            <li key={i}>{item}</li>
          ))}
        </ul>
      );
    default:
      return <p key={key}>{block.text}</p>;
  }
}
