'use client';

import { useAppStore } from '@/store';
import { AccountsSection } from '@/components/AccountsSection';
import { User, Shield, Palette } from 'lucide-react';

const THEME_LABELS = { light: 'Açık', dark: 'Karanlık', system: 'Sistem' } as const;

export function SettingsPanel() {
  const { settings, updateSettings, auth } = useAppStore();

  return (
    <div className="max-w-3xl mx-auto space-y-8">
      <div>
        <h2 className="text-2xl font-bold mb-2">Ayarlar</h2>
        <p className="text-muted-foreground">Görünüm ve özellik ayarları hemen uygulanır ve bu tarayıcıda saklanır.</p>
      </div>

      {/* Profile: the account is defined on the server. */}
      <section className="bg-card border border-border rounded-xl p-6 space-y-6">
        <h3 className="flex items-center gap-2 text-lg font-semibold">
          <User className="w-5 h-5" />
          Profil
        </h3>
        <dl className="grid gap-4 sm:grid-cols-2">
          <div className="min-w-0">
            <dt className="text-sm font-medium mb-1">Ad</dt>
            <dd className="text-muted-foreground truncate">{auth.user?.name || '-'}</dd>
          </div>
          <div className="min-w-0">
            <dt className="text-sm font-medium mb-1">E-posta</dt>
            <dd className="text-muted-foreground truncate">{auth.user?.email || '-'}</dd>
          </div>
        </dl>
      </section>

      <AccountsSection />

      {/* Appearance */}
      <section className="bg-card border border-border rounded-xl p-6 space-y-6">
        <h3 className="flex items-center gap-2 text-lg font-semibold">
          <Palette className="w-5 h-5" />
          Görünüm
        </h3>
        <div>
          <span className="block text-sm font-medium mb-2">Tema</span>
          <div className="flex flex-wrap gap-4">
            {(['light', 'dark', 'system'] as const).map((theme) => (
              <label key={theme} className="flex items-center gap-2 cursor-pointer">
                <input
                  type="radio"
                  name="theme"
                  checked={settings.theme === theme}
                  onChange={() => updateSettings({ theme })}
                  className="sr-only peer"
                />
                <div className={`px-4 py-2 rounded-lg border transition-colors ${
                  settings.theme === theme
                    ? 'border-primary bg-primary/10'
                    : 'border-border hover:bg-accent'
                }`}>
                  {THEME_LABELS[theme]}
                </div>
              </label>
            ))}
          </div>
        </div>
      </section>

      {/* Features */}
      <section className="bg-card border border-border rounded-xl p-6 space-y-6">
        <h3 className="flex items-center gap-2 text-lg font-semibold">
          <Shield className="w-5 h-5" />
          Özellikler
        </h3>
        <label className="flex items-center gap-3 cursor-pointer">
          <input
            type="checkbox"
            checked={settings.clipboardSync}
            onChange={(e) => updateSettings({ clipboardSync: e.target.checked })}
            className="rounded border-input"
          />
          <span>Ortak panoyu senkronize et</span>
        </label>
      </section>
    </div>
  );
}
