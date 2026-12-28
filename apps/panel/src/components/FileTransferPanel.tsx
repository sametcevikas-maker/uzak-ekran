'use client';

import { useEffect, useRef, useState, type DragEvent } from 'react';
import { useAppStore } from '@/store';
import type { FileTransfer } from '@/types';
import type { DirectoryEntry, DirectoryListing } from '@/lib/filetransfer/protocol';
import { useWebRTC } from './WebRTCProvider';
import { TOUCH_QUERY, useMediaQuery } from '@/hooks/useMediaQuery';
import {
  Upload,
  Download,
  X,
  Trash2,
  Pause,
  Play,
  RotateCcw,
  Folder,
  File as FileIcon,
  HardDrive,
  ArrowUp,
  RefreshCw,
  Loader2,
} from 'lucide-react';
import { formatBytes } from '@/lib/utils';

export function FileTransferPanel() {
  const { fileTransfers, removeFileTransfer, computers, transferTargetId, setTransferTargetId } = useAppStore();
  const { connections, uploadFiles, pauseTransfer, resumeTransfer, cancelTransfer, acceptIncomingFile, declineIncomingFile } = useWebRTC();

  const connected = Array.from(connections.values()).filter((c) => c.status === 'connected');
  // The computer asked for, once it is connected; until then the first connected one.
  const target = (connected.find((c) => c.computerId === transferTargetId) ?? connected[0])?.computerId ?? '';
  const wanted = connections.get(transferTargetId);

  const nameOf = (id: string) => {
    const c = computers.find((x) => x.id === id);
    return c ? c.name || c.hostname : id.slice(0, 8);
  };

  const offered = fileTransfers.filter((t) => t.status === 'offered');
  const active = fileTransfers.filter((t) => t.status === 'transferring' || t.status === 'pending' || t.status === 'paused');
  const completed = fileTransfers.filter((t) => t.status === 'completed');
  const failed = fileTransfers.filter((t) => t.status === 'failed' || t.status === 'cancelled');

  return (
    <div className="h-full overflow-auto space-y-6">
      <div className="flex items-center justify-between gap-4 flex-wrap">
        <h2 className="text-2xl font-bold">Dosya Transferleri</h2>
        <div className="flex items-center gap-4 text-sm text-muted-foreground">
          <span>{active.length} aktif</span>
          <span>{completed.length} tamamlandı</span>
          <span>{failed.length} başarısız</span>
        </div>
      </div>

      {wanted && wanted.status !== 'connected' && (
        <p className={`text-sm ${wanted.error ? 'text-red-600 dark:text-red-400' : 'text-muted-foreground'}`} role="status">
          {nameOf(transferTargetId)}: {wanted.error ?? 'bağlanılıyor...'}
        </p>
      )}

      {connected.length === 0 ? (
        <div className="bg-card border border-dashed border-border rounded-lg p-6 text-center text-muted-foreground">
          Dosya göndermek veya bilgisayarda gezinmek için önce bir bilgisayara bağlanın.
        </div>
      ) : (
        <>
          <div className="flex items-center gap-2 text-sm">
            <span className="text-muted-foreground">Bilgisayar:</span>
            <select
              value={target}
              onChange={(e) => setTransferTargetId(e.target.value)}
              className="bg-card border border-border rounded-md px-2 py-1"
            >
              {connected.map((c) => (
                <option key={c.computerId} value={c.computerId}>{nameOf(c.computerId)}</option>
              ))}
            </select>
          </div>
          {target && (
            <div className="grid gap-4 lg:grid-cols-2">
              <DropZone onFiles={(files) => uploadFiles(target, files)} targetName={nameOf(target)} />
              <RemoteBrowser computerId={target} />
            </div>
          )}
        </>
      )}

      {fileTransfers.length === 0 && (
        <p className="text-center text-muted-foreground text-sm">Henüz dosya transferi yok.</p>
      )}

      {offered.length > 0 && (
        <section className="space-y-3">
          <h3 className="font-medium text-lg">Gelen Dosyalar</h3>
          {offered.map((t) => (
            <div key={t.id} className="bg-card border border-primary/40 rounded-lg p-4 flex items-center gap-4">
              <Download className="w-5 h-5 text-primary flex-shrink-0" />
              <div className="flex-1 min-w-0">
                <p className="font-medium truncate">{t.fileName}</p>
                <p className="text-xs text-muted-foreground">
                  {nameOf(t.computerId)} gönderiyor · {formatBytes(t.fileSize)}
                </p>
              </div>
              <button
                onClick={() => acceptIncomingFile(t.id)}
                className="px-3 py-1.5 rounded-md bg-primary text-primary-foreground text-sm hover:opacity-90"
              >
                Kabul et
              </button>
              <button
                onClick={() => declineIncomingFile(t.id)}
                className="px-3 py-1.5 rounded-md border border-border text-sm hover:bg-accent"
              >
                Reddet
              </button>
            </div>
          ))}
        </section>
      )}

      {active.length > 0 && (
        <section className="space-y-3">
          <h3 className="font-medium text-lg">Aktif Transferler</h3>
          {active.map((t) => (
            <TransferItem
              key={t.id}
              transfer={t}
              computerName={nameOf(t.computerId)}
              onCancel={() => cancelTransfer(t.id)}
              onPause={() => pauseTransfer(t.id)}
              onResume={() => resumeTransfer(t.id)}
            />
          ))}
        </section>
      )}

      {completed.length > 0 && (
        <section className="space-y-3">
          <h3 className="font-medium text-lg">Tamamlananlar</h3>
          {completed.slice(0, 20).map((t) => (
            <TransferItem key={t.id} transfer={t} computerName={nameOf(t.computerId)} onRemove={() => removeFileTransfer(t.id)} />
          ))}
        </section>
      )}

      {failed.length > 0 && (
        <section className="space-y-3">
          <h3 className="font-medium text-lg">Başarısız / İptal</h3>
          {failed.map((t) => (
            <TransferItem key={t.id} transfer={t} computerName={nameOf(t.computerId)} onRemove={() => removeFileTransfer(t.id)} />
          ))}
        </section>
      )}
    </div>
  );
}

function DropZone({ onFiles, targetName }: { onFiles: (files: File[]) => void; targetName: string }) {
  const [over, setOver] = useState(false);
  const input = useRef<HTMLInputElement>(null);

  const onDrop = (e: DragEvent) => {
    e.preventDefault();
    setOver(false);
    // Only plain files are sent; dropped folders are skipped.
    const items = Array.from(e.dataTransfer.items ?? []);
    const files = items.length
      ? items
          .filter((i) => i.kind === 'file' && !i.webkitGetAsEntry?.()?.isDirectory)
          .map((i) => i.getAsFile())
          .filter((f): f is File => f !== null)
      : Array.from(e.dataTransfer.files);
    if (files.length) onFiles(files);
  };

  return (
    <div
      onDragOver={(e) => {
        e.preventDefault();
        setOver(true);
      }}
      onDragLeave={() => setOver(false)}
      onDrop={onDrop}
      className={`border-2 border-dashed rounded-lg p-6 flex flex-col items-center justify-center text-center gap-3 min-h-[16rem] transition-colors ${
        over ? 'border-primary bg-primary/5' : 'border-border'
      }`}
    >
      <Upload className="w-10 h-10 text-muted-foreground" />
      <div>
        <p className="font-medium">Dosyaları buraya bırakın</p>
        <p className="text-sm text-muted-foreground">
          {targetName} bilgisayarında İndirilenler\Uzak Ekran klasörüne kaydedilir. Bağlantı koparsa kaldığı yerden devam eder.
        </p>
      </div>
      <button
        onClick={() => input.current?.click()}
        className="px-3 py-1.5 rounded-md bg-primary text-primary-foreground text-sm hover:opacity-90"
      >
        Dosya seç
      </button>
      <input
        ref={input}
        type="file"
        multiple
        hidden
        onChange={(e) => {
          const files = Array.from(e.target.files ?? []);
          if (files.length) onFiles(files);
          e.target.value = '';
        }}
      />
    </div>
  );
}

/** Two taps closer than this are one double tap. */
const DOUBLE_TAP_MS = 600;

function RemoteBrowser({ computerId }: { computerId: string }) {
  const { listRemoteDirectory, downloadRemoteFile } = useWebRTC();
  const [listing, setListing] = useState<DirectoryListing | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [path, setPath] = useState('');
  const touch = useMediaQuery(TOUCH_QUERY);
  // Only the latest request is shown: an earlier one may be answered after it.
  const request = useRef(0);
  const lastTap = useRef(0);

  const open = async (p: string) => {
    const mine = ++request.current;
    setLoading(true);
    setError(null);
    try {
      const l = await listRemoteDirectory(computerId, p);
      if (mine !== request.current) return;
      setListing(l);
      setPath(l.path);
    } catch (e) {
      if (mine !== request.current) return;
      setError(e instanceof Error ? e.message : String(e));
    }
    setLoading(false);
  };

  useEffect(() => {
    setListing(null);
    setPath('');
    void open('');
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [computerId]);

  const onEntry = (e: DirectoryEntry) => (e.dir ? void open(e.path) : downloadRemoteFile(computerId, e.path, e.name));

  // A finger taps once. The second tap of a double tap is dropped: by then the
  // folder may have opened, with something else under the finger.
  const onTap = (e: DirectoryEntry) => {
    const now = Date.now();
    if (now - lastTap.current < DOUBLE_TAP_MS) return;
    lastTap.current = now;
    onEntry(e);
  };

  return (
    <div className="bg-card border border-border rounded-lg flex flex-col min-h-[16rem] max-h-[28rem]">
      <div className="flex items-center gap-2 p-2 border-b border-border">
        <button
          onClick={() => listing?.parent != null && open(listing.parent)}
          disabled={loading || listing?.parent == null}
          className="p-1.5 rounded hover:bg-accent disabled:opacity-40"
          title="Üst klasör"
        >
          <ArrowUp className="w-4 h-4" />
        </button>
        <form
          className="flex-1"
          onSubmit={(e) => {
            e.preventDefault();
            void open(path);
          }}
        >
          <input
            value={path}
            onChange={(e) => setPath(e.target.value)}
            placeholder="Sürücüler"
            className="w-full bg-transparent font-mono text-sm px-2 py-1 rounded border border-transparent focus:border-border outline-none"
          />
        </form>
        <button onClick={() => open(listing?.path ?? '')} disabled={loading} className="p-1.5 rounded hover:bg-accent" title="Yenile">
          {loading ? <Loader2 className="w-4 h-4 animate-spin" /> : <RefreshCw className="w-4 h-4" />}
        </button>
      </div>

      <div className="flex-1 overflow-auto text-sm">
        {error && <p className="p-3 text-red-500">{error}</p>}
        {!error && listing && listing.entries.length === 0 && (
          <p className="p-3 text-muted-foreground">Bu klasör boş.</p>
        )}
        {!error &&
          listing?.entries.map((e) => (
            <button
              key={e.path}
              // Enter on a button is a click too, so touch screens need no key handler.
              onClick={touch ? () => onTap(e) : undefined}
              onDoubleClick={touch ? undefined : () => onEntry(e)}
              onKeyDown={touch ? undefined : (k) => k.key === 'Enter' && onEntry(e)}
              className={`w-full flex items-center gap-2 px-3 hover:bg-accent text-left group ${touch ? 'py-3' : 'py-1.5'}`}
              title={`${e.dir ? 'Açmak' : 'İndirmek'} için ${touch ? 'dokunun' : 'çift tıklayın'}`}
            >
              {listing.path === '' ? (
                <HardDrive className="w-4 h-4 text-muted-foreground flex-shrink-0" />
              ) : e.dir ? (
                <Folder className="w-4 h-4 text-amber-500 flex-shrink-0" />
              ) : (
                <FileIcon className="w-4 h-4 text-muted-foreground flex-shrink-0" />
              )}
              <span className="truncate flex-1">{e.name}</span>
              {!e.dir && <span className="text-xs text-muted-foreground font-mono">{formatBytes(e.size)}</span>}
              {!e.dir && (
                <Download
                  className={`w-4 h-4 text-primary flex-shrink-0 ${touch ? '' : 'opacity-0 group-hover:opacity-100'}`}
                  onClick={(ev) => {
                    ev.stopPropagation();
                    downloadRemoteFile(computerId, e.path, e.name);
                  }}
                />
              )}
            </button>
          ))}
      </div>
    </div>
  );
}

function formatEta(seconds: number | null | undefined) {
  if (seconds == null || !isFinite(seconds)) return '';
  const s = Math.max(0, Math.round(seconds));
  if (s < 60) return `${s} sn kaldı`;
  if (s < 3600) return `${Math.floor(s / 60)} dk ${s % 60} sn kaldı`;
  return `${Math.floor(s / 3600)} sa ${Math.floor((s % 3600) / 60)} dk kaldı`;
}

function TransferItem({
  transfer,
  computerName,
  onCancel,
  onPause,
  onResume,
  onRemove,
  onRetry,
}: {
  transfer: FileTransfer;
  computerName: string;
  onCancel?: () => void;
  onPause?: () => void;
  onResume?: () => void;
  onRemove?: () => void;
  onRetry?: () => void;
}) {
  const isActive = transfer.status === 'transferring';
  const isPaused = transfer.status === 'paused';
  const isPending = transfer.status === 'pending';
  const isFailed = transfer.status === 'failed' || transfer.status === 'cancelled';
  const done = transfer.transferred ?? (transfer.progress * transfer.fileSize) / 100;

  let detail: string;
  if (isPaused) detail = 'Duraklatıldı';
  else if (isPending) detail = 'Karşı taraf bekleniyor...';
  else if (isActive) detail = transfer.speed > 0 ? `${formatBytes(transfer.speed)}/s · ${formatEta(transfer.eta)}` : 'Başlıyor...';
  else if (transfer.status === 'completed') detail = transfer.direction === 'upload' && transfer.remotePath ? transfer.remotePath : 'BLAKE3 ile doğrulandı';
  else detail = transfer.status === 'cancelled' ? 'İptal edildi' : 'Başarısız';

  return (
    <div className="bg-card border border-border rounded-lg p-4 animate-slide-in">
      <div className="flex items-center gap-4">
        <div className={`w-10 h-10 rounded-lg flex items-center justify-center ${
          transfer.direction === 'upload' ? 'bg-blue-100 text-blue-600 dark:bg-blue-900/40 dark:text-blue-300' : 'bg-green-100 text-green-600 dark:bg-green-900/40 dark:text-green-300'
        }`}>
          {transfer.direction === 'upload' ? <Upload className="w-5 h-5" /> : <Download className="w-5 h-5" />}
        </div>

        <div className="flex-1 min-w-0">
          <div className="flex items-center justify-between gap-2">
            <h4 className="font-medium truncate" title={transfer.remotePath}>
              {transfer.fileName}
              <span className="ml-2 text-xs text-muted-foreground font-normal">
                {transfer.direction === 'upload' ? '→' : '←'} {computerName}
              </span>
            </h4>
            <span className="text-sm font-mono text-foreground whitespace-nowrap">
              {formatBytes(done)} / {formatBytes(transfer.fileSize)}
            </span>
          </div>

          <div className="mt-2 h-2 bg-muted rounded-full overflow-hidden">
            <div
              className={`h-full transition-all ${
                isFailed ? 'bg-red-500' : isPaused ? 'bg-amber-500' : transfer.direction === 'upload' ? 'bg-blue-500' : 'bg-green-500'
              }`}
              style={{ width: `${transfer.progress}%` }}
            />
          </div>

          <div className="flex items-center justify-between mt-1 text-xs text-muted-foreground gap-2">
            <span className="truncate">{detail}</span>
            <span>{transfer.progress.toFixed(1)}%</span>
          </div>

          {transfer.error && <p className="mt-1 text-xs text-red-500">{transfer.error}</p>}
        </div>

        <div className="flex items-center gap-2">
          {isActive && onPause && (
            <button onClick={onPause} className="p-2 rounded-lg hover:bg-accent transition-colors" title="Duraklat">
              <Pause className="w-4 h-4" />
            </button>
          )}
          {isPaused && onResume && (
            <button onClick={onResume} className="p-2 rounded-lg hover:bg-accent transition-colors" title="Devam et">
              <Play className="w-4 h-4" />
            </button>
          )}
          {(isActive || isPending || isPaused) && onCancel && (
            <button onClick={onCancel} className="p-2 rounded-lg hover:bg-accent transition-colors text-destructive" title="İptal">
              <X className="w-4 h-4" />
            </button>
          )}
          {isFailed && onRetry && (
            <button onClick={onRetry} className="p-2 rounded-lg hover:bg-accent transition-colors text-primary" title="Tekrar dene">
              <RotateCcw className="w-4 h-4" />
            </button>
          )}
          {!isActive && !isPending && !isPaused && onRemove && (
            <button onClick={onRemove} className="p-2 rounded-lg hover:bg-accent transition-colors text-muted-foreground" title="Kaldır">
              <Trash2 className="w-4 h-4" />
            </button>
          )}
        </div>
      </div>
    </div>
  );
}
