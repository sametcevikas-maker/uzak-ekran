'use client';

import { useAppStore } from '@/store';
import { Clipboard, Copy, Check, Image, FileText, Trash2, ToggleLeft, ToggleRight } from 'lucide-react';

export function ClipboardPanel() {
  const { clipboardHistory, addClipboardItem, setClipboardSynced, settings, updateSettings } = useAppStore();
  const [filter, setFilter] = useState<'all' | 'text' | 'image'>('all');

  const filteredItems = clipboardHistory.filter((item) => {
    if (filter === 'all') return true;
    return item.type === filter;
  });

  const handleCopy = async (item: any) => {
    try {
      if (item.type === 'text') {
        await navigator.clipboard.writeText(item.content);
      } else if (item.type === 'image') {
        // For images, we'd need to convert data URL to blob
        const response = await fetch(item.content);
        const blob = await response.blob();
        await navigator.clipboard.write([new (window as any).ClipboardItem({ [blob.type]: blob })]);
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
              <ClipboardItem key={item.id} item={item} onCopy={handleCopy} />
            ))}
          </div>
        )}
      </div>
    </div>
  );
}

function ClipboardItem({ item, onCopy }: { item: any; onCopy: (item: any) => void }) {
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
            item.type === 'text' ? 'bg-blue-100 text-blue-600' :
            item.type === 'image' ? 'bg-green-100 text-green-600' :
            'bg-purple-100 text-purple-600'
          }`}>
            {item.type === 'text' && <FileText className="w-5 h-5" />}
            {item.type === 'image' && <Image className="w-5 h-5" />}
            {item.type === 'files' && <FileText className="w-5 h-5" />}
          </div>

          <div className="min-w-0">
            <div className="flex items-center gap-2">
              <span className="text-xs text-muted-foreground uppercase">
                {item.type === 'text' ? 'Metin' : item.type === 'image' ? 'Görsel' : 'Dosya'}
              </span>
              {item.synced && (
                <span className="text-xs text-green-600 flex items-center gap-1">
                  <Check className="w-3 h-3" /> Senkronize
                </span>
              )}
              {!item.synced && (
                <span className="text-xs text-yellow-600">Bekliyor...</span>
              )}
            </div>

            <div className="mt-1 font-mono text-sm truncate">
              {item.type === 'text' ? item.content.substring(0, 200) : item.type === 'image' ? '[Görsel verisi]' : '[Dosya listesi]'}
            </div>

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

import { useState } from 'react';