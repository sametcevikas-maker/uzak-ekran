'use client';

import React, { useState, useEffect } from 'react';
import type { SynergyConfig, HotkeyConfig } from '@/lib/synergy/types';

interface SynergySettingsPanelProps {
  config: SynergyConfig | null;
  onConfigChange: (config: Partial<SynergyConfig>) => void;
  onEnable: () => void;
  onDisable: () => void;
  onToggle: () => void;
  isEnabled: boolean;
}

export function SynergySettingsPanel({
  config,
  onConfigChange,
  onEnable,
  onDisable,
  onToggle,
  isEnabled,
}: SynergySettingsPanelProps) {
  const [hotkeyModifiers, setHotkeyModifiers] = useState<string[]>(config?.hotkey.modifiers ?? ['ctrl', 'alt', 'shift']);
  const [hotkeyKey, setHotkeyKey] = useState<string>(config?.hotkey.key ?? 'M');
  const [captureHotkey, setCaptureHotkey] = useState(false);

  // Sync with config
  useEffect(() => {
    if (config) {
      setHotkeyModifiers(config.hotkey.modifiers);
      setHotkeyKey(config.hotkey.key);
    }
  }, [config]);

  const handleHotkeyChange = (modifiers: string[], key: string) => {
    onConfigChange({
      hotkey: {
        modifiers,
        key,
      },
    });
  };

  const handleKeyDown = (e: React.KeyboardEvent) => {
    if (!captureHotkey) return;

    e.preventDefault();
    const modifiers: string[] = [];
    if (e.ctrlKey) modifiers.push('ctrl');
    if (e.altKey) modifiers.push('alt');
    if (e.shiftKey) modifiers.push('shift');
    if (e.metaKey) modifiers.push('meta');

    let key = e.key.toUpperCase();
    if (key === 'CONTROL' || key === 'ALT' || key === 'SHIFT' || key === 'META') {
      return; // Don't allow modifier-only hotkeys
    }

    setHotkeyModifiers(modifiers);
    setHotkeyKey(key);
    setCaptureHotkey(false);
    handleHotkeyChange(modifiers, key);
  };

  const handleBlur = () => {
    setCaptureHotkey(false);
  };

  if (!config) {
    return (
      <div className="p-4 text-center text-gray-500 dark:text-gray-400">
        Yükleniyor...
      </div>
    );
  }

  return (
    <div className="space-y-6">
      {/* Enable/Disable Toggle */}
      <div className="p-4 bg-white dark:bg-gray-800 rounded-lg border border-gray-200 dark:border-gray-700">
        <div className="flex items-center justify-between">
          <div>
            <h3 className="text-lg font-semibold text-gray-900 dark:text-white">Çoklu ekran (KVM)</h3>
            <p className="text-sm text-gray-500 dark:text-gray-400 mt-1">
              Tek klavye ve fareyle birden çok bilgisayarı yönetin
            </p>
          </div>
          <button
            onClick={isEnabled ? onDisable : onEnable}
            className={`px-4 py-2 rounded-lg font-medium transition-colors ${
              isEnabled
                ? 'bg-green-600 text-white hover:bg-green-700'
                : 'bg-gray-200 text-gray-700 dark:bg-gray-700 dark:text-gray-300 hover:bg-gray-300 dark:hover:bg-gray-600'
            }`}
          >
            {isEnabled ? 'Açık' : 'Kapalı'}
          </button>
        </div>
      </div>

      {/* Hotkey Configuration */}
      <div className="p-4 bg-white dark:bg-gray-800 rounded-lg border border-gray-200 dark:border-gray-700">
        <h3 className="text-lg font-semibold text-gray-900 dark:text-white mb-4">Aç/kapat kısayolu</h3>
        <p className="text-sm text-gray-500 dark:text-gray-400 mb-4">
          Press the key combination to set a new hotkey. Default: Ctrl+Alt+Shift+M
        </p>
        <div className="flex items-center gap-4">
          <div
            onClick={() => setCaptureHotkey(true)}
            onKeyDown={handleKeyDown}
            onBlur={handleBlur}
            tabIndex={0}
            className={`flex items-center gap-2 px-4 py-2 bg-gray-50 dark:bg-gray-700 border rounded-lg transition-colors ${
              captureHotkey
                ? 'border-blue-500 ring-2 ring-blue-500/20'
                : 'border-gray-200 dark:border-gray-600 hover:border-gray-300 dark:hover:border-gray-500'
            }`}
            role="button"
            aria-label={captureHotkey ? 'Tuş birleşimine basın...' : 'Kısayolu ayarlamak için tıklayın'}
          >
            {hotkeyModifiers.map((mod) => (
              <kbd key={mod} className="px-2 py-0.5 text-xs font-medium bg-white dark:bg-gray-600 border border-gray-200 dark:border-gray-500 rounded">
                {mod === 'ctrl' ? 'Ctrl' : mod === 'alt' ? 'Alt' : mod === 'shift' ? 'Shift' : 'Meta'}
              </kbd>
            ))}
            <span className="text-gray-400">+</span>
            <kbd className="px-2 py-0.5 text-xs font-medium bg-white dark:bg-gray-600 border border-gray-200 dark:border-gray-500 rounded">
              {hotkeyKey}
            </kbd>
            {captureHotkey && (
              <span className="text-xs text-blue-600 dark:text-blue-400 animate-pulse">Tuşlara basın...</span>
            )}
          </div>
          <button
            onClick={() => {
              setHotkeyModifiers(['ctrl', 'alt', 'shift']);
              setHotkeyKey('M');
              handleHotkeyChange(['ctrl', 'alt', 'shift'], 'M');
            }}
            className="text-sm text-gray-500 dark:text-gray-400 hover:text-gray-700 dark:hover:text-gray-200"
          >
            Reset to default
          </button>
        </div>
      </div>

      {/* Edge Threshold */}
      <div className="p-4 bg-white dark:bg-gray-800 rounded-lg border border-gray-200 dark:border-gray-700">
        <div className="flex items-center justify-between mb-2">
          <div>
            <h3 id="edge-threshold-label" className="text-lg font-semibold text-gray-900 dark:text-white">Kenar eşiği</h3>
            <p className="text-sm text-gray-500 dark:text-gray-400">
              Distance from screen edge (in pixels) to trigger screen switch
            </p>
          </div>
          <span className="text-sm font-mono text-gray-900 dark:text-white bg-gray-100 dark:bg-gray-700 px-2 py-0.5 rounded">
            {config.edgeThreshold}px
          </span>
        </div>
        <input
          type="range"
          min="1"
          max="50"
          value={config.edgeThreshold}
          onChange={(e) => onConfigChange({ edgeThreshold: parseInt(e.target.value, 10) })}
          aria-labelledby="edge-threshold-label"
          className="w-full h-2 bg-gray-200 dark:bg-gray-700 rounded-lg appearance-none cursor-pointer accent-blue-600"
        />
        <div className="flex justify-between text-xs text-gray-500 dark:text-gray-400 mt-1">
          <span>1px (hassas)</span>
          <span>50px (bilinçli hareket gerekir)</span>
        </div>
      </div>

      {/* Feature Toggles */}
      <div className="p-4 bg-white dark:bg-gray-800 rounded-lg border border-gray-200 dark:border-gray-700">
        <h3 className="text-lg font-semibold text-gray-900 dark:text-white mb-4">Özellikler</h3>
        <div className="space-y-4">
          <label className="flex items-center justify-between">
            <div>
              <span className="font-medium text-gray-900 dark:text-white">İmleci taşı</span>
              <p className="text-sm text-gray-500 dark:text-gray-400">
                Kenara gelince imleç komşu ekrana geçer
              </p>
            </div>
            <input
              type="checkbox"
              checked={config.warpEnabled}
              onChange={(e) => onConfigChange({ warpEnabled: e.target.checked })}
              className="w-11 h-6 bg-gray-200 dark:bg-gray-700 border-gray-300 dark:border-gray-600 rounded-full appearance-none cursor-pointer checked:bg-blue-600 checked:border-blue-600 transition-colors"
            />
          </label>

          <label className="flex items-center justify-between">
            <div>
              <span className="font-medium text-gray-900 dark:text-white">Klavye fareyi izler</span>
              <p className="text-sm text-gray-500 dark:text-gray-400">
                Klavye girdisi imlecin bulunduğu ekrana gider
              </p>
            </div>
            <input
              type="checkbox"
              checked={config.focusFollowsMouse}
              onChange={(e) => onConfigChange({ focusFollowsMouse: e.target.checked })}
              className="w-11 h-6 bg-gray-200 dark:bg-gray-700 border-gray-300 dark:border-gray-600 rounded-full appearance-none cursor-pointer checked:bg-blue-600 checked:border-blue-600 transition-colors"
            />
          </label>
        </div>
      </div>

      {/* Debounce Setting */}
      <div className="p-4 bg-white dark:bg-gray-800 rounded-lg border border-gray-200 dark:border-gray-700">
        <div className="flex items-center justify-between mb-2">
          <div>
            <h3 id="edge-debounce-label" className="text-lg font-semibold text-gray-900 dark:text-white">Kenar bekleme süresi</h3>
            <p className="text-sm text-gray-500 dark:text-gray-400">
              Minimum time between edge detections to prevent flickering
            </p>
          </div>
          <span className="text-sm font-mono text-gray-900 dark:text-white bg-gray-100 dark:bg-gray-700 px-2 py-0.5 rounded">
            {config.debounceMs}ms
          </span>
        </div>
        <input
          type="range"
          min="0"
          max="200"
          step="10"
          value={config.debounceMs}
          onChange={(e) => onConfigChange({ debounceMs: parseInt(e.target.value, 10) })}
          aria-labelledby="edge-debounce-label"
          className="w-full h-2 bg-gray-200 dark:bg-gray-700 rounded-lg appearance-none cursor-pointer accent-blue-600"
        />
        <div className="flex justify-between text-xs text-gray-500 dark:text-gray-400 mt-1">
          <span>0ms (anında)</span>
          <span>200ms (çok kararlı)</span>
        </div>
      </div>

      {/* Current Layout Info */}
      <div className="p-4 bg-white dark:bg-gray-800 rounded-lg border border-gray-200 dark:border-gray-700">
        <h3 className="text-lg font-semibold text-gray-900 dark:text-white mb-3">Geçerli düzen</h3>
        <div className="grid grid-cols-2 gap-4 text-sm">
          <div>
            <span className="text-gray-500 dark:text-gray-400">Ekranlar:</span>
            <span className="ml-2 font-mono text-gray-900 dark:text-white">{config.layout.screens.length}</span>
          </div>
          <div>
            <span className="text-gray-500 dark:text-gray-400">Etkin ekran:</span>
            <span className="ml-2 font-mono text-gray-900 dark:text-white">{config.layout.currentScreenId || 'Yok'}</span>
          </div>
          <div>
            <span className="text-gray-500 dark:text-gray-400">Sürüm:</span>
            <span className="ml-2 font-mono text-gray-900 dark:text-white">{config.layout.version}</span>
          </div>
          <div>
            <span className="text-gray-500 dark:text-gray-400">DPI ölçekleri:</span>
            <span className="ml-2 font-mono text-gray-900 dark:text-white">
              {config.layout.screens.map((s) => `${s.name}: ${s.dpiScale}x`).join(', ')}
            </span>
          </div>
        </div>
      </div>

      {/* Keyboard hint for global hotkey */}
      <div className="p-4 bg-blue-50 dark:bg-blue-900/20 border border-blue-200 dark:border-blue-800 rounded-lg">
        <div className="flex items-center gap-2 text-blue-800 dark:text-blue-200">
          <svg className="w-5 h-5 flex-shrink-0" fill="none" stroke="currentColor" viewBox="0 0 24 24">
            <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M13 16h-1v-4h-1m1-4h.01M21 12a9 9 0 11-18 0 9 9 0 0118 0z" />
          </svg>
          <div>
            <p className="font-medium">Genel kısayol: <kbd className="px-1.5 py-0.5 bg-white/50 dark:bg-white/10 rounded">{hotkeyModifiers.map(m => m === 'ctrl' ? 'Ctrl' : m === 'alt' ? 'Alt' : m === 'shift' ? 'Shift' : 'Meta').join(' + ')} + {hotkeyKey}</kbd></p>
            <p className="text-sm opacity-80">Çoklu ekran açıkken ajanın çalıştığı bilgisayarda her yerde çalışır</p>
          </div>
        </div>
      </div>
    </div>
  );
}