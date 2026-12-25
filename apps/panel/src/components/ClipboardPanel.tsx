'use client';

import { useState } from 'react';
import { useAppStore } from '@/store';
import type { ClipboardItem as ClipboardEntry } from '@/types';
import { useWebRTC } from './WebRTCProvider';
import { Clipboard, Copy, Check, Image, FileText, Files, Lock, Send, Download } from 'lucide-react';

export function ClipboardPanel() {
  const { clipboardHistory, settings, updateSettings, computers } = useAppStore();
  const { connections, sendLocalClipboard } = useWebRTC();
  const [filter, setFilter] = useState<'all' | 'text' | 'image'>('all');
  const [sending, setSending] = useState(false);

  const connectedIds = Array.from(connections.values())
    .filter((c) => c.status === 'connected')
    .map((c) => c.computerId);

  const handleSendLocal = async () => {
    setSending(true);
    try {
      for (const id of connectedIds) {
        await sendLocalClipboard(id);
      }
    } finally {
      setSending(false);
    }
  };

  const filteredItems = clipboardHistory.filter((item) => {
    if (filter === 'all') return true;
    return item.type === filter;
  });

  const handleCopy = async (item: ClipboardEntry) => {
    try {
      const parts: Record<string, Blob> = {};
      if (item.type === 'text') {
        parts['text/plain'] = new Blob([item.content], { type: 'text/plain' });
        if (item.html) parts['text/html'] = new Blob([item.html], { type: 'text/html' });
      }
      const imageUrl = item.type === 'image' ? item.content : item.imageUrl;
      if (imageUrl) {
        parts['image/png'] = await (await fetch(imageUrl)).blob();
      }
      if (typeof ClipboardItem !== 'undefined' && navigator.clipboard.write) {
        await navigator.clipboard.write([new ClipboardItem(parts)]);
      } else if (item.type === 'text') {
        await navigator.clipboard.writeText(item.content);
      }
    } catch (error) {
      console.error('Failed to copy to clipboard:', error);
    }
  };

  const handleToggleSync = () => {
    updateSettings({ clipboardSync: !settings.clipboardSync });
  };

  return (
    <div className="h-full flex flex-col">
      <div className="flex flex-col sm:flex-row sm:items-center sm:justify-between gap-4 mb-6">
        <div>
          <h2 className="text-2xl font-bold">Ortak Pano</h2>
          <p className="text-muted-foreground">
            Bilgisayarlarınız arası panoyu senkronize edin
          </p>
        </div>

        <label className="flex items-center gap-2 cursor-pointer">
          <input
            type="checkbox"
            checked={settings.clipboardSync}
            onChange={handleToggleSync}
            className="sr-only peer"
          />
          <div className={`relative w-11 h-6 rounded-full transition-colors ${
            settings.clipboardSync ? 'bg-primary' : 'bg-muted'
          }`}>
            <div className={`absolute top-0.5 left-0.5 w-5 h-5 rounded-full bg-white shadow transition-transform ${
              settings.clipboardSync ? 'translate-x-full' : 'translate-x-0'
            }`}>
              {settings.clipboardSync ? <Check className="w-4 h-4 text-primary" /> : null}
            </div>
          </div>
          <span className="text-sm">{settings.clipboardSync ? 'Aktif' : 'Pasif'}</span>
        </label>
      </div>

      <div className="flex flex-wrap items-center gap-3 mb-4">
        <button
          onClick={handleSendLocal}
          disabled={connectedIds.length === 0 || sending}
          className="flex items-center gap-2 px-4 py-2 rounded-lg bg-primary text-primary-foreground text-sm font-medium disabled:opacity-50"
        >
          <Send className="w-4 h-4" />
          {sending ? 'Gönderiliyor...' : 'Bu cihazın panosunu gönder'}
        </button>
        <span className="text-xs text-muted-foreground">
          {connectedIds.length === 0
            ? 'Bağlı bilgisayar yok.'
            : `${connectedIds
                .map((id) => computers.find((c) => c.id === id)?.name ?? id.substring(0, 8))
                .join(', ')} bilgisayarına gönderilir. Metin, biçimli metin ve görsel desteklenir.`}
        </span>
      </div>

      {/* Filter Tabs */}
      <div className="flex gap-2 mb-4 border-b border-border">
        {(['all', 'text', 'image'] as const).map((f) => (
          <button
            key={f}
            onClick={() => setFilter(f)}
            className={`px-4 py-2 text-sm font-medium border-b-2 transition-colors ${
              filter === f
                ? 'border-primary text-primary'
                : 'border-transparent text-muted-foreground hover:text-foreground'
            }`}
          >
            {f === 'all' && <span className="flex items-center gap-1"><Clipboard className="w-4 h-4" /> Hepsi</span>}
            {f === 'text' && <span className="flex items-center gap-1"><FileText className="w-4 h-4" /> Metin</span>}
            {f === 'image' && <span className="flex items-center gap-1"><Image className="w-4 h-4" /> Görsel</span>}
          </button>
        ))}
      </div>

      {/* Clipboard Items */}
      <div className="flex-1 overflow-auto">
        {filteredItems.length === 0 ? (
          <div className="flex h-full items-center justify-center">
            <div className="text-center">
              <Clipboard className="w-16 h-16 mx-auto text-muted-foreground/50 mb-4" />
              <h3 className="text-lg font-medium mb-1">Pano geçmişi boş</h3>
              <p className="text-muted-foreground">
                {settings.clipboardSync
                  ? 'Bağlı bilgisayarlarınızdan birinde kopyalama yapın.'
                  : 'Pano senkronizasyonunu açın ve bir bilgisayarda kopyalama yapın.'}
              </p>
            </div>
          </div>
        ) : (
          <div className="space-y-2">
            {filteredItems.map((item) => (
              <ClipboardRow key={item.id} item={item} onCopy={handleCopy} />
            ))}
          </div>
        )}
      </div>
    </div>
  );
}

function ClipboardRow({ item, onCopy }: { item: ClipboardEntry; onCopy: (item: ClipboardEntry) => void }) {
  const [revealed, setRevealed] = useState(false);
  const [copied, setCopied] = useState(false);

  const handleCopy = async () => {
    await onCopy(item);
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  };

  return (
    <div className="bg-card border border-border rounded-lg p-4 hover:border-primary/50 transition-colors">
      <div className="flex items-start justify-between gap-4">
        <div className="flex items-start gap-3 flex-1 min-w-0">
          <div className={`w-10 h-10 rounded-lg flex items-center justify-center flex-shrink-0 ${
            item.type === 'text' ? 'bg-blue-100 text-blue-600 dark:bg-blue-900/40 dark:text-blue-300' :
            item.type === 'image' ? 'bg-green-100 text-green-600 dark:bg-green-900/40 dark:text-green-300' :
            'bg-purple-100 text-purple-600 dark:bg-purple-900/40 dark:text-purple-300'
          }`}>
            {item.type === 'text' && <FileText className="w-5 h-5" />}
            {item.type === 'image' && <Image className="w-5 h-5" />}
            {item.type === 'files' && <Files className="w-5 h-5" />}
          </div>

          <div className="min-w-0">
            <div className="flex items-center gap-2">
              <span className="text-xs text-muted-foreground uppercase">
                {item.type === 'text' ? 'Metin' : item.type === 'image' ? 'Görsel' : 'Dosya'}
              </span>
              {item.secret && (
                <span className="text-xs text-amber-600 dark:text-amber-300 flex items-center gap-1" title="Kaynak uygulama (ör. parola yöneticisi) gizli olarak işaretledi; geçmişe kaydedilmez">
                  <Lock className="w-3 h-3" /> Gizli
                </span>
              )}
              {item.html && <span className="text-xs text-muted-foreground">Biçimli</span>}
              {item.synced && (
                <span className="text-xs text-green-600 dark:text-green-400 flex items-center gap-1">
                  <Check className="w-3 h-3" /> Senkronize
                </span>
              )}
              {!item.synced && (
                <span className="text-xs text-yellow-600 dark:text-yellow-300">Bekliyor...</span>
              )}
            </div>

            {item.secret && !revealed ? (
              <button className="mt-1 font-mono text-sm text-muted-foreground" onClick={() => setRevealed(true)}>
                •••••••• (göstermek için tıklayın)
              </button>
            ) : item.type === 'image' ? (
              // eslint-disable-next-line @next/next/no-img-element
              <img src={item.content} alt="Pano görseli" className="mt-2 max-h-40 rounded border border-border" />
            ) : (
              <>
                {item.type === 'files' && item.files ? (
                  <RemoteFileList computerId={item.sourceComputerId} files={item.files} />
                ) : (
                  <div className="mt-1 font-mono text-sm truncate">
                    {item.type === 'text' ? item.content.substring(0, 200) : '[Dosya listesi]'}
                  </div>
                )}
                {item.imageUrl && (
                  // eslint-disable-next-line @next/next/no-img-element
                  <img src={item.imageUrl} alt="Pano görseli" className="mt-2 max-h-40 rounded border border-border" />
                )}
              </>
            )}

            <div className="mt-2 flex items-center gap-4 text-xs text-muted-foreground">
              <span>{new Date(item.timestamp).toLocaleString()}</span>
              <span>Kaynak: {item.sourceComputerId.substring(0, 8)}...</span>
            </div>
          </div>
        </div>

        <button
          onClick={handleCopy}
          className="p-2 rounded-lg hover:bg-accent transition-colors flex-shrink-0"
          disabled={copied}
        >
          {copied ? <Check className="w-5 h-5 text-green-500" /> : <Copy className="w-5 h-5" />}
        </button>
      </div>
    </div>
  );
}


/** Files copied on a computer: each downloads over the file channel (BLAKE3 verified). */
function RemoteFileList({ computerId, files }: { computerId: string; files: { name: string; path: string }[] }) {
  const { connections, downloadRemoteFile } = useWebRTC();
  const connected = connections.get(computerId)?.status === 'connected';
  const shown = files.slice(0, 20);

  return (
    <div className="mt-1 space-y-1">
      {shown.map((f) => (
        <div key={f.path} className="flex items-center gap-2 text-sm">
          <span className="font-mono truncate" title={f.path}>{f.name}</span>
          <button
            onClick={() => downloadRemoteFile(computerId, f.path, f.name)}
            disabled={!connected}
            className="p-1 rounded hover:bg-accent disabled:opacity-40 flex-shrink-0"
            title={connected ? 'İndir' : 'Bilgisayar bağlı değil'}
          >
            <Download className="w-4 h-4" />
          </button>
        </div>
      ))}
      {files.length > shown.length && (
        <div className="text-xs text-muted-foreground">ve {files.length - shown.length} dosya daha</div>
      )}
      {files.length > 1 && (
        <button
          onClick={() => files.forEach((f) => downloadRemoteFile(computerId, f.path, f.name))}
          disabled={!connected}
          className="text-xs text-primary hover:underline disabled:opacity-40"
        >
          Tümünü indir ({files.length})
        </button>
      )}
    </div>
  );
}
