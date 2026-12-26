'use client';

import { useEffect, useState } from 'react';
import { Download, ExternalLink, File as FileIcon, FileAudio, FileVideo, ImageIcon, X } from 'lucide-react';
import { fileUrl, type ChatFile } from '@/lib/chat';
import { formatBytes } from '@/lib/utils';
import { useAppStore } from '@/store';
import { problemOf } from '@/store/chat';

const failed = (file: ChatFile, error: unknown) => useAppStore.getState().addNotification({ type: 'error', title: 'Dosya açılamadı', message: `${file.name}: ${problemOf(error)}` });

async function save(file: ChatFile) {
  try {
    const a = document.createElement('a');
    a.href = `${await fileUrl(file)}?download=1`;
    a.download = '';
    a.click();
  } catch (error) {
    failed(file, error);
  }
}

/** Opens a video or a sound in a tab of its own. */
async function show(file: ChatFile) {
  // Now, not after asking for the address: browsers block a tab that comes later.
  const tab = window.open('', '_blank');
  try {
    const url = await fileUrl(file);
    if (tab) {
      tab.opener = null;
      tab.location.href = url;
    }
  } catch (error) {
    tab?.close();
    failed(file, error);
  }
}

export function FileCard({ file }: { file: ChatFile }) {
  const [broken, setBroken] = useState(false);
  if (file.type.startsWith('image/') && !broken) return <PictureCard file={file} onBroken={() => setBroken(true)} />;
  const Icon = file.type.startsWith('image/') ? ImageIcon : file.type.startsWith('video/') ? FileVideo : file.type.startsWith('audio/') ? FileAudio : FileIcon;
  const playable = /^(video|audio)\//.test(file.type);
  return (
    <div className="flex w-72 max-w-full items-center gap-3 rounded-lg border border-border bg-card p-2 text-card-foreground">
      <Icon className="h-8 w-8 shrink-0 text-muted-foreground" />
      <div className="min-w-0 flex-1">
        <p className="truncate text-sm" title={file.name}>
          {file.name}
        </p>
        <p className="text-xs text-muted-foreground">{formatBytes(file.size)}</p>
      </div>
      {playable && (
        <button type="button" onClick={() => void show(file)} className="rounded-lg p-2 hover:bg-accent" aria-label={`${file.name}: aç`} title="Yeni sekmede aç">
          <ExternalLink className="h-5 w-5" />
        </button>
      )}
      <button type="button" onClick={() => void save(file)} className="rounded-lg p-2 hover:bg-accent" aria-label={`${file.name}: indir`} title="İndir">
        <Download className="h-5 w-5" />
      </button>
    </div>
  );
}

/** A picture, small; larger when it is clicked. */
function PictureCard({ file, onBroken }: { file: ChatFile; onBroken: () => void }) {
  const [url, setUrl] = useState('');
  const [large, setLarge] = useState(false);

  useEffect(() => {
    let gone = false;
    fileUrl(file).then(
      (found) => {
        if (!gone) setUrl(found);
      },
      () => {
        if (!gone) onBroken();
      },
    );
    return () => {
      gone = true;
    };
    // The file of a message never changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [file.id]);

  return (
    <>
      {/* The same size before and after loading, so that nothing jumps. */}
      <button type="button" onClick={() => setLarge(true)} disabled={!url} className="block h-44 w-60 max-w-full overflow-hidden rounded-lg border border-border bg-muted" aria-label={`${file.name}: büyüt`}>
        {/* eslint-disable-next-line @next/next/no-img-element */}
        {url && <img src={url} alt={file.name} onError={onBroken} className="h-full w-full object-cover" />}
      </button>
      {large && <LargePicture file={file} url={url} onClose={() => setLarge(false)} />}
    </>
  );
}

function LargePicture({ file, url, onClose }: { file: ChatFile; url: string; onClose: () => void }) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [onClose]);
  return (
    <div role="dialog" aria-modal="true" aria-label={file.name} className="dark fixed inset-0 z-50 flex flex-col bg-black/90 text-white">
      <div className="flex shrink-0 items-center gap-2 p-2">
        <p className="min-w-0 flex-1 truncate px-2">{file.name}</p>
        <button type="button" onClick={() => void save(file)} className="rounded-lg p-2 hover:bg-white/20" aria-label="İndir">
          <Download className="h-6 w-6" />
        </button>
        <button type="button" onClick={onClose} className="rounded-lg p-2 hover:bg-white/20" aria-label="Kapat">
          <X className="h-6 w-6" />
        </button>
      </div>
      <div className="flex min-h-0 flex-1 items-center justify-center p-2" onClick={onClose}>
        {/* eslint-disable-next-line @next/next/no-img-element */}
        <img src={url} alt={file.name} className="max-h-full max-w-full object-contain" />
      </div>
    </div>
  );
}
