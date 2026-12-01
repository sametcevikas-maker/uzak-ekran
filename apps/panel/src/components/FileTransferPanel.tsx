'use client';

import { useAppStore } from '@/store';
import { Upload, Download, X, Loader2, Trash2, Pause, Play, RotateCcw } from 'lucide-react';
import { formatBytes } from '@/lib/utils';

export function FileTransferPanel() {
  const { fileTransfers, removeFileTransfer, updateFileTransfer } = useAppStore();

  const activeTransfers = fileTransfers.filter((t) => t.status === 'transferring');
  const completedTransfers = fileTransfers.filter((t) => t.status === 'completed');
  const failedTransfers = fileTransfers.filter((t) => t.status === 'failed');

  if (fileTransfers.length === 0) {
    return (
      <div className="flex h-full items-center justify-center">
        <div className="text-center">
          <Upload className="w-16 h-16 mx-auto text-muted-foreground/50 mb-4" />
          <h3 className="text-lg font-medium mb-1">Henüz dosya transferi yok</h3>
          <p className="text-muted-foreground">Bilgisayarınızın dosyalarını sürükleyip bırakarak transfer başlatın.</p>
        </div>
      </div>
    );
  }

  return (
    <div className="h-full overflow-auto space-y-6">
      <div className="flex items-center justify-between">
        <h2 className="text-2xl font-bold">Dosya Transferleri</h2>
        <div className="flex items-center gap-4 text-sm text-muted-foreground">
          <span>{activeTransfers.length} aktif</span>
          <span>{completedTransfers.length} tamamlandı</span>
          <span>{failedTransfers.length} başarısız</span>
        </div>
      </div>

      {activeTransfers.length > 0 && (
        <section className="space-y-3">
          <h3 className="font-medium text-lg">Aktif Transferler</h3>
          {activeTransfers.map((transfer) => (
            <TransferItem
              key={transfer.id}
              transfer={transfer}
              onCancel={() => updateFileTransfer(transfer.id, { status: 'cancelled' })}
              onPause={() => updateFileTransfer(transfer.id, { status: 'pending' })}
              onResume={() => updateFileTransfer(transfer.id, { status: 'transferring' })}
            />
          ))}
        </section>
      )}

      {completedTransfers.length > 0 && (
        <section className="space-y-3">
          <h3 className="font-medium text-lg">Tamamlananlar</h3>
          {completedTransfers.slice(0, 10).map((transfer) => (
            <TransferItem
              key={transfer.id}
              transfer={transfer}
              onRemove={() => removeFileTransfer(transfer.id)}
            />
          ))}
        </section>
      )}

      {failedTransfers.length > 0 && (
        <section className="space-y-3">
          <h3 className="font-medium text-lg">Başarısız</h3>
          {failedTransfers.map((transfer) => (
            <TransferItem
              key={transfer.id}
              transfer={transfer}
              onRemove={() => removeFileTransfer(transfer.id)}
              onRetry={() => updateFileTransfer(transfer.id, { status: 'pending', error: undefined })}
            />
          ))}
        </section>
      )}
    </div>
  );
}

function TransferItem({
  transfer,
  onCancel,
  onPause,
  onResume,
  onRemove,
  onRetry,
}: {
  transfer: any;
  onCancel?: () => void;
  onPause?: () => void;
  onResume?: () => void;
  onRemove?: () => void;
  onRetry?: () => void;
}) {
  const isActive = transfer.status === 'transferring';
  const isPending = transfer.status === 'pending';
  const isFailed = transfer.status === 'failed';

  return (
    <div className="bg-card border border-border rounded-lg p-4 animate-slide-in">
      <div className="flex items-center gap-4">
        <div className={`w-10 h-10 rounded-lg flex items-center justify-center ${
          transfer.direction === 'upload' ? 'bg-blue-100 text-blue-600' : 'bg-green-100 text-green-600'
        }`}>
          {transfer.direction === 'upload' ? <Upload className="w-5 h-5" /> : <Download className="w-5 h-5" />}
        </div>

        <div className="flex-1 min-w-0">
          <div className="flex items-center justify-between">
            <h4 className="font-medium truncate">{transfer.fileName}</h4>
            <span className="text-sm font-mono text-foreground">{formatBytes(transfer.progress * transfer.fileSize / 100)} / {formatBytes(transfer.fileSize)}</span>
          </div>

          <div className="mt-2 h-2 bg-muted rounded-full overflow-hidden">
            <div
              className={`h-full transition-all ${
                isFailed ? 'bg-red-500' : transfer.direction === 'upload' ? 'bg-blue-500' : 'bg-green-500'
              }`}
              style={{ width: `${transfer.progress}%` }}
            />
          </div>

          <div className="flex items-center justify-between mt-1 text-xs text-muted-foreground">
            <span>{transfer.speed > 0 ? formatBytes(transfer.speed) + '/s' : 'Bekleniyor...'}</span>
            <span>{transfer.progress.toFixed(1)}%</span>
          </div>

          {transfer.error && (
            <p className="mt-1 text-xs text-red-500">{transfer.error}</p>
          )}
        </div>

        <div className="flex items-center gap-2">
          {isActive && onPause && (
            <button onClick={onPause} className="p-2 rounded-lg hover:bg-accent transition-colors" title="Duraklat">
              <Pause className="w-4 h-4" />
            </button>
          )}
          {isPending && onResume && (
            <button onClick={onResume} className="p-2 rounded-lg hover:bg-accent transition-colors" title="Devam et">
              <Play className="w-4 h-4" />
            </button>
          )}
          {(isActive || isPending) && onCancel && (
            <button onClick={onCancel} className="p-2 rounded-lg hover:bg-accent transition-colors text-destructive" title="İptal">
              <X className="w-4 h-4" />
            </button>
          )}
          {isFailed && onRetry && (
            <button onClick={onRetry} className="p-2 rounded-lg hover:bg-accent transition-colors text-primary" title="Tekrar dene">
              <RotateCcw className="w-4 h-4" />
            </button>
          )}
          {(!isActive && !isPending) && onRemove && (
            <button onClick={onRemove} className="p-2 rounded-lg hover:bg-accent transition-colors text-muted-foreground" title="Kaldır">
              <Trash2 className="w-4 h-4" />
            </button>
          )}
        </div>
      </div>
    </div>
  );
}

