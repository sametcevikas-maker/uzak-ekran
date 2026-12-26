'use client';

import { Dialog, PLAIN, PRIMARY } from '@/components/chat/parts';
import { placeCall } from '@/lib/calls';
import { useAppStore } from '@/store';
import { useChatStore } from '@/store/chat';

/** Before a call from a page that the browser gives no microphone: nobody would hear this person. */
export function DeafCall() {
  const call = useAppStore((s) => s.deafCall);
  const setDeafCall = useAppStore((s) => s.setDeafCall);
  const secureUrl = useChatStore((s) => s.overview?.secureUrl ?? '');
  if (!call) return null;

  return (
    <Dialog title="Bu adreste sizi duyamazlar" onClose={() => setDeafCall(null)}>
      <p>
        Panel şifresiz (http) bir adresten açık. Tarayıcılar mikrofonu ve kamerayı yalnız https adresinde açar.{' '}
        {secureUrl ? 'Aramak için güvenli adresi açın; orada bir kez giriş yapmanız gerekir.' : 'Bu sunucunun https adresi henüz ayarlanmamış; yöneticinize söyleyin.'}
      </p>
      <div className="mt-4 flex flex-wrap justify-end gap-2">
        <button type="button" onClick={() => void placeCall(call.chatId, call.video, true)} className={PLAIN}>
          Yalnız dinle
        </button>
        {secureUrl && (
          <a href={secureUrl} className={PRIMARY}>
            Güvenli adresi aç
          </a>
        )}
      </div>
    </Dialog>
  );
}
