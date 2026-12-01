'use client';

import { useEffect, useState } from 'react';
import { useAppStore } from '@/store';
import { useSocket } from './SocketProvider';
import { Copy, Check, X, Loader2, Info, AlertTriangle, Download } from 'lucide-react';

export function InviteModal() {
  const { addNotification } = useAppStore();
  const { emit, on, off } = useSocket();
  const [open, setOpen] = useState(false);
  const [step, setStep] = useState<'generate' | 'show'>('generate');
  const [code, setCode] = useState('');
  const [expiresAt, setExpiresAt] = useState('');
  const [loading, setLoading] = useState(false);
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    const handleOpen = () => {
      setOpen(true);
      setStep('generate');
      setCode('');
      setExpiresAt('');
      setCopied(false);
    };

    window.addEventListener('open-invite-modal', handleOpen);
    return () => window.removeEventListener('open-invite-modal', handleOpen);
  }, []);

  useEffect(() => {
    if (!open) return;

    const handleInviteCreated = (data: { code: string; expiresAt: string }) => {
      setCode(data.code);
      setExpiresAt(data.expiresAt);
      setStep('show');
      setLoading(false);
    };

    const handleError = (error: { message: string }) => {
      addNotification({
        type: 'error',
        title: 'Hata',
        message: error.message,
      });
      setLoading(false);
    };

    on('invite:created', handleInviteCreated);
    on('error', handleError);

    return () => {
      off('invite:created', handleInviteCreated);
      off('error', handleError);
    };
  }, [open, on, off, addNotification]);

  const handleGenerate = async () => {
    setLoading(true);
    emit('invite:create', { ttlMinutes: 15 });
  };

  const handleCopy = async () => {
    const command = `uzek-agent register --code ${code}`;
    await navigator.clipboard.writeText(command);
    setCopied(true);
    setTimeout(() => setCopied(false), 2000);
  };

  if (!open) return null;

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/50">
      <div className="w-full max-w-md bg-card border border-border rounded-xl shadow-2xl p-6 animate-slide-up">
        <div className="flex items-center justify-between mb-6">
          <h2 className="text-xl font-semibold">Yeni Bilgisayar Ekle</h2>
          <button
            onClick={() => setOpen(false)}
            className="p-2 rounded-lg hover:bg-accent transition-colors"
          >
            <X className="w-5 h-5" />
          </button>
        </div>

        {step === 'generate' ? (
          <div className="text-center py-8">
            <Loader2 className="w-12 h-12 mx-auto animate-spin text-primary mb-4" />
            <p className="text-muted-foreground">Davet kodu oluşturuluyor...</p>
          </div>
        ) : (
          <div className="space-y-6">
            <div className="bg-muted/50 border border-border rounded-lg p-4">
              <div className="flex items-center justify-between mb-2">
                <span className="text-sm font-medium text-muted-foreground">Davet Kodu</span>
                <button
                  onClick={handleCopy}
                  className="px-3 py-1.5 text-sm bg-primary text-primary-foreground rounded-lg hover:bg-primary/90 transition-colors flex items-center gap-1"
                >
                  {copied ? <Check className="w-4 h-4" /> : <Copy className="w-4 h-4" />}
                  {copied ? 'Kopyalandı' : 'Kopyala'}
                </button>
              </div>
              <div className="font-mono text-lg tracking-wider break-all bg-background px-3 py-2 rounded border border-input">
                {code}
              </div>
              <p className="text-xs text-muted-foreground mt-2">
                Bu kod <strong>{new Date(expiresAt).toLocaleTimeString()}</strong> kadar geçerlidir ve tek kullanımlıktır.
              </p>
            </div>

            <div className="bg-yellow-50 border border-yellow-200 rounded-lg p-4">
              <div className="flex items-start gap-3">
                <AlertTriangle className="w-5 h-5 text-yellow-600 flex-shrink-0 mt-0.5" />
                <div className="text-sm text-yellow-800 space-y-2">
                  <p><strong>Kurulum için:</strong></p>
                  <ol className="list-decimal list-inside space-y-1">
                    <li>Yeni bilgisayarda <strong>PowerShell (Yönetici)</strong> açın</li>
                    <li>Aşağıdaki komutu kopyalayıp yapıştırın</li>
                    <li>Bilgisayar panelde görünecektir</li>
                  </ol>
                </div>
              </div>
            </div>

            <div className="bg-muted/50 border border-border rounded-lg p-4 font-mono text-sm">
              {`uzek-agent register --code ${code}`}
            </div>

            <div className="pt-4 border-t border-border">
              <p className="text-sm text-muted-foreground mb-3">
                Windows için tek dosyalı agent indirmek ister misiniz?
              </p>
              <button
                className="w-full px-4 py-2.5 border border-border rounded-lg hover:bg-accent transition-colors flex items-center justify-center gap-2"
              >
                <Download className="w-4 h-4" />
                Agent İndir (.exe)
              </button>
            </div>
          </div>
        )}

        <style jsx>{`
          @keyframes slide-up {
            from {
              opacity: 0;
              transform: translateY(20px);
            }
            to {
              opacity: 1;
              transform: translateY(0);
            }
          }
          .animate-slide-up {
            animation: slide-up 0.2s ease-out;
          }
        `}</style>
      </div>
    </div>
  );
}