'use client';

import { useAppStore } from '@/store';
import { Save, User, Shield, Palette, Globe, Bell, HardDrive, Cpu, Network } from 'lucide-react';

const THEME_LABELS = { light: 'Açık', dark: 'Karanlık', system: 'Sistem' } as const;

export function SettingsPanel() {
  const { settings, updateSettings, auth, setAuth } = useAppStore();
  const [saving, setSaving] = useState(false);

  const handleSave = async () => {
    setSaving(true);
    await new Promise((resolve) => setTimeout(resolve, 500));
    setSaving(false);
  };

  return (
    <div className="max-w-3xl mx-auto space-y-8">
      <div>
        <h2 className="text-2xl font-bold mb-2">Ayarlar</h2>
        <p className="text-muted-foreground">UzakEkran Panel ayarlarını yönetin</p>
      </div>

      {/* Profile */}
      <section className="bg-card border border-border rounded-xl p-6 space-y-6">
        <h3 className="flex items-center gap-2 text-lg font-semibold">
          <User className="w-5 h-5" />
          Profil
        </h3>
        <div className="grid gap-4 sm:grid-cols-2">
          <div>
            <label className="block text-sm font-medium mb-1">Ad</label>
            <input
              defaultValue={auth.user?.name || ''}
              className="w-full px-4 py-2 border border-input rounded-lg bg-background focus:outline-none focus:ring-2 focus:ring-ring"
            />
          </div>
          <div>
            <label className="block text-sm font-medium mb-1">E-posta</label>
            <input
              defaultValue={auth.user?.email || ''}
              type="email"
              className="w-full px-4 py-2 border border-input rounded-lg bg-background focus:outline-none focus:ring-2 focus:ring-ring"
            />
          </div>
        </div>
        <div>
          <label className="block text-sm font-medium mb-1">İki Faktörlü Doğrulama</label>
          <div className="flex items-center justify-between">
            <span>{auth.user?.twoFactorEnabled ? 'Etkin' : 'Devre dışı'}</span>
            <button className="px-4 py-2 border border-border rounded-lg hover:bg-accent transition-colors">
              {auth.user?.twoFactorEnabled ? 'Kapat' : 'Aç'}
            </button>
          </div>
        </div>
      </section>

      {/* Appearance */}
      <section className="bg-card border border-border rounded-xl p-6 space-y-6">
        <h3 className="flex items-center gap-2 text-lg font-semibold">
          <Palette className="w-5 h-5" />
          Görünüm
        </h3>
        <div className="space-y-4">
          <div>
            <label className="block text-sm font-medium mb-2">Tema</label>
            <div className="flex gap-4">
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

          <div>
            <label className="block text-sm font-medium mb-2">Dil</label>
            <select
              value={settings.language}
              onChange={(e) => updateSettings({ language: e.target.value as any })}
              className="w-full max-w-xs px-4 py-2 border border-input rounded-lg bg-background focus:outline-none focus:ring-2 focus:ring-ring"
            >
              <option value="tr">Türkçe</option>
              <option value="en">English</option>
            </select>
          </div>
        </div>
      </section>

      {/* Connection */}
      <section className="bg-card border border-border rounded-xl p-6 space-y-6">
        <h3 className="flex items-center gap-2 text-lg font-semibold">
          <Network className="w-5 h-5" />
          Bağlantı
        </h3>
        <div className="space-y-4">
          <label className="flex items-center gap-3 cursor-pointer">
            <input
              type="checkbox"
              checked={settings.autoConnect}
              onChange={(e) => updateSettings({ autoConnect: e.target.checked })}
              className="rounded border-input"
            />
            <span>Otomatik bağlan (son bağlı bilgisayara)</span>
          </label>

          <label className="flex items-center gap-3 cursor-pointer">
            <input
              type="checkbox"
              checked={settings.hardwareAcceleration}
              onChange={(e) => updateSettings({ hardwareAcceleration: e.target.checked })}
              className="rounded border-input"
            />
            <span>Donanım hızlandırma (GPU encode/decode)</span>
          </label>

          <div>
            <label className="block text-sm font-medium mb-2">Tercih Edilen Codec</label>
            <select
              value={settings.preferredCodec}
              onChange={(e) => updateSettings({ preferredCodec: e.target.value as any })}
              className="w-full max-w-xs px-4 py-2 border border-input rounded-lg bg-background focus:outline-none focus:ring-2 focus:ring-ring"
            >
              <option value="h264">H.264 (En geniş destek)</option>
              <option value="vp9">VP9 (Daha iyi sıkıştırma)</option>
              <option value="av1">AV1 (En iyi kalite/bant genişliği)</option>
            </select>
          </div>

          <div>
            <label className="block text-sm font-medium mb-2">
              Bant Genişliği Sınırı: {settings.bandwidthLimit === 0 ? 'Sınırsız' : `${settings.bandwidthLimit} Mbps`}
            </label>
            <input
              type="range"
              min={0}
              max={100}
              step={5}
              value={settings.bandwidthLimit}
              onChange={(e) => updateSettings({ bandwidthLimit: parseInt(e.target.value) })}
              className="w-full"
            />
          </div>
        </div>
      </section>

      {/* Features */}
      <section className="bg-card border border-border rounded-xl p-6 space-y-6">
        <h3 className="flex items-center gap-2 text-lg font-semibold">
          <Shield className="w-5 h-5" />
          Özellikler
        </h3>
        <div className="space-y-4">
          <label className="flex items-center gap-3 cursor-pointer">
            <input
              type="checkbox"
              checked={settings.clipboardSync}
              onChange={(e) => updateSettings({ clipboardSync: e.target.checked })}
              className="rounded border-input"
            />
            <span>Ortak panoyu senkronize et</span>
          </label>

          <label className="flex items-center gap-3 cursor-pointer">
            <input
              type="checkbox"
              checked={settings.fileTransferNotifications}
              onChange={(e) => updateSettings({ fileTransferNotifications: e.target.checked })}
              className="rounded border-input"
            />
            <span>Dosya transferi bildirimleri</span>
          </label>

          <div>
            <label className="block text-sm font-medium mb-2">
              Ekran görüntüsü kalitesi: {settings.screenshotQuality}%
            </label>
            <input
              type="range"
              min={50}
              max={100}
              step={5}
              value={settings.screenshotQuality}
              onChange={(e) => updateSettings({ screenshotQuality: parseInt(e.target.value) })}
              className="w-full"
            />
          </div>
        </div>
      </section>

      {/* Notifications */}
      <section className="bg-card border border-border rounded-xl p-6 space-y-6">
        <h3 className="flex items-center gap-2 text-lg font-semibold">
          <Bell className="w-5 h-5" />
          Bildirimler
        </h3>
        <p className="text-muted-foreground text-sm">Bildirim ayarları yakında eklenecek.</p>
      </section>

      {/* Save Button */}
      <div className="flex justify-end pt-4 border-t border-border">
        <button
          onClick={handleSave}
          disabled={saving}
          className="px-6 py-2.5 bg-primary text-primary-foreground rounded-lg font-medium hover:bg-primary/90 transition-colors disabled:opacity-50 flex items-center gap-2"
        >
          {saving ? <Loader2 className="w-4 h-4 animate-spin" /> : <Save className="w-4 h-4" />}
          {saving ? 'Kaydediliyor...' : 'Kaydet'}
        </button>
      </div>
    </div>
  );
}

import { useState } from 'react';
import { Loader2 } from 'lucide-react';