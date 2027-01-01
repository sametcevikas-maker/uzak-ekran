'use client';

import { Download } from 'lucide-react';
import { useAgentRelease } from '@/hooks/useAgentRelease';
import { formatBytes } from '@/lib/utils';

/** Downloads the agent for a new computer. Nothing while there is no release to give. */
export function AgentDownload() {
  const { version, downloadUrl, downloadSize } = useAgentRelease();
  if (!downloadUrl) return null;
  return (
    <div className="space-y-2">
      <a href={downloadUrl} className="inline-flex items-center gap-2 rounded-lg border border-border px-4 py-2 text-sm font-medium hover:bg-accent">
        <Download className="h-4 w-4" />
        Kurulum paketini indir
      </a>
      <p className="text-sm text-muted-foreground">
        Windows, sürüm {version}
        {downloadSize > 0 && `, ${formatBytes(downloadSize)}`}. Yeni bilgisayarda indirin, dosyaya sağ tıklayıp “Tümünü ayıkla” deyin
        ve çıkan klasörde PowerShell açıp kurulum komutunu yapıştırın. Program henüz imzalı değil; Windows uyarı verirse “Ek bilgi” →
        “Yine de çalıştır”a basın.
      </p>
    </div>
  );
}
