import React from 'react';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { SynergySettingsPanel } from '@/components/SynergySettingsPanel';
import type { SynergyConfig, HotkeyConfig } from '@/lib/synergy/types';

// Test utilities
const createMockConfig = (overrides: Partial<SynergyConfig> = {}): SynergyConfig => ({
  enabled: false,
  layout: {
    screens: [],
    currentScreenId: '',
    version: 1,
  },
  hotkey: {
    modifiers: ['ctrl', 'alt', 'shift'],
    key: 'M',
  },
  edgeThreshold: 5,
  warpEnabled: true,
  focusFollowsMouse: true,
  debounceMs: 50,
  ...overrides,
});

const defaultProps = {
  config: createMockConfig(),
  onConfigChange: jest.fn(),
  onEnable: jest.fn(),
  onDisable: jest.fn(),
  onToggle: jest.fn(),
  isEnabled: false,
};

describe('SynergySettingsPanel', () => {
  beforeEach(() => {
    jest.clearAllMocks();
  });

  describe('Rendering', () => {
    it('renders loading state when config is null', () => {
      render(<SynergySettingsPanel {...defaultProps} config={null} />);
      expect(screen.getByText('Yükleniyor...')).toBeInTheDocument();
    });

    it('renders Synergy mode toggle section', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText('Çoklu ekran (KVM)')).toBeInTheDocument();
      expect(screen.getByText(/Tek klavye ve fareyle birden çok bilgisayarı yönetin/i)).toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Kapalı' })).toBeInTheDocument();
    });

    it('renders hotkey configuration section', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText('Aç/kapat kısayolu')).toBeInTheDocument();
      expect(screen.getByText(/Yeni kısayol için tuş birleşimine basın/i)).toBeInTheDocument();
      expect(screen.getByText('Ctrl')).toBeInTheDocument();
      expect(screen.getByText('Alt')).toBeInTheDocument();
      expect(screen.getByText('Shift')).toBeInTheDocument();
      expect(screen.getByText('M')).toBeInTheDocument();
      expect(screen.getByText('Varsayılana dön')).toBeInTheDocument();
    });

    it('renders edge threshold slider', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText('Kenar eşiği')).toBeInTheDocument();
      expect(screen.getByText('5px')).toBeInTheDocument();
      expect(screen.getByText('1px (hassas)')).toBeInTheDocument();
      expect(screen.getByText('50px (bilinçli hareket gerekir)')).toBeInTheDocument();
      const slider = screen.getByRole('slider', { name: /Kenar eşiği/i });
      expect(slider).toHaveAttribute('min', '1');
      expect(slider).toHaveAttribute('max', '50');
      expect(slider).toHaveValue('5');
    });

    it('renders feature toggles', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText('Özellikler')).toBeInTheDocument();
      expect(screen.getByText('İmleci taşı')).toBeInTheDocument();
      expect(screen.getByText(/Kenara gelince imleç komşu ekrana geçer/i)).toBeInTheDocument();
      expect(screen.getByText('Klavye fareyi izler')).toBeInTheDocument();
      expect(screen.getByText(/Klavye girdisi imlecin bulunduğu ekrana gider/i)).toBeInTheDocument();

      const warpCheckbox = screen.getByRole('checkbox', { name: /İmleci taşı/i });
      const focusCheckbox = screen.getByRole('checkbox', { name: /Klavye fareyi izler/i });
      expect(warpCheckbox).toBeChecked();
      expect(focusCheckbox).toBeChecked();
    });

    it('renders edge debounce slider', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText('Kenar bekleme süresi')).toBeInTheDocument();
      expect(screen.getByText('50ms')).toBeInTheDocument();
      expect(screen.getByText('0ms (anında)')).toBeInTheDocument();
      expect(screen.getByText('200ms (çok kararlı)')).toBeInTheDocument();
      const slider = screen.getByRole('slider', { name: /Kenar bekleme süresi/i });
      expect(slider).toHaveAttribute('min', '0');
      expect(slider).toHaveAttribute('max', '200');
      expect(slider).toHaveAttribute('step', '10');
      expect(slider).toHaveValue('50');
    });

    it('renders current layout info', () => {
      const config = createMockConfig({
        layout: {
          screens: [
            { id: 'screen-1', name: 'Screen 1', dpiScale: 1.0 } as any,
            { id: 'screen-2', name: 'Screen 2', dpiScale: 1.5 } as any,
          ],
          currentScreenId: 'screen-1',
          version: 3,
        },
      });
      render(<SynergySettingsPanel {...defaultProps} config={config} />);

      expect(screen.getByText('Geçerli düzen')).toBeInTheDocument();
      expect(screen.getByText('Ekranlar:')).toBeInTheDocument();
      expect(screen.getByText('2')).toBeInTheDocument();
      expect(screen.getByText('Etkin ekran:')).toBeInTheDocument();
      expect(screen.getByText('screen-1')).toBeInTheDocument();
      expect(screen.getByText('Sürüm:')).toBeInTheDocument();
      expect(screen.getByText('3')).toBeInTheDocument();
      expect(screen.getByText('DPI ölçekleri:')).toBeInTheDocument();
      expect(screen.getByText('Screen 1: 1x, Screen 2: 1.5x')).toBeInTheDocument();
    });

    it('renders global hotkey hint', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText(/Genel kısayol:/i)).toBeInTheDocument();
      expect(screen.getByText('Ctrl + Alt + Shift + M')).toBeInTheDocument();
      expect(screen.getByText(/Çoklu ekran açıkken ajanın çalıştığı bilgisayarda her yerde çalışır/i)).toBeInTheDocument();
    });
  });

  describe('Enable/Disable Toggle', () => {
    it('shows Enabled button when disabled', () => {
      render(<SynergySettingsPanel {...defaultProps} isEnabled={false} />);
      expect(screen.getByRole('button', { name: 'Kapalı' })).toBeInTheDocument();
    });

    it('shows Disabled button when enabled', () => {
      render(<SynergySettingsPanel {...defaultProps} isEnabled={true} />);
      expect(screen.getByRole('button', { name: 'Açık' })).toBeInTheDocument();
    });

    it('calls onEnable when clicking Disabled button', () => {
      render(<SynergySettingsPanel {...defaultProps} isEnabled={false} />);
      fireEvent.click(screen.getByRole('button', { name: 'Kapalı' }));
      expect(defaultProps.onEnable).toHaveBeenCalledTimes(1);
    });

    it('calls onDisable when clicking Enabled button', () => {
      render(<SynergySettingsPanel {...defaultProps} isEnabled={true} />);
      fireEvent.click(screen.getByRole('button', { name: 'Açık' }));
      expect(defaultProps.onDisable).toHaveBeenCalledTimes(1);
    });

    it('updates button text when isEnabled prop changes', () => {
      const { rerender } = render(<SynergySettingsPanel {...defaultProps} isEnabled={false} />);
      expect(screen.getByRole('button', { name: 'Kapalı' })).toBeInTheDocument();

      rerender(<SynergySettingsPanel {...defaultProps} isEnabled={true} />);
      expect(screen.getByRole('button', { name: 'Açık' })).toBeInTheDocument();
    });
  });

  describe('Hotkey Capture', () => {
    it('enters capture mode when clicking hotkey display', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const hotkeyDisplay = screen.getByRole('button', { name: /Kısayolu ayarlamak için tıklayın/i });
      fireEvent.click(hotkeyDisplay!);

      expect(screen.getByText('Tuşlara basın...')).toBeInTheDocument();
      expect(hotkeyDisplay).toHaveAttribute('aria-label', 'Tuş birleşimine basın...');
    });

    it('captures new hotkey on key press', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const hotkeyDisplay = screen.getByRole('button', { name: /Kısayolu ayarlamak için tıklayın/i });
      fireEvent.click(hotkeyDisplay!);

      // Simulate pressing Ctrl+Alt+K
      fireEvent.keyDown(hotkeyDisplay!, {
        key: 'k',
        ctrlKey: true,
        altKey: true,
        shiftKey: false,
        metaKey: false,
      });

      expect(defaultProps.onConfigChange).toHaveBeenCalledWith({
        hotkey: {
          modifiers: ['ctrl', 'alt'],
          key: 'K',
        },
      });
      expect(screen.queryByText('Tuşlara basın...')).not.toBeInTheDocument();
    });

    it('ignores modifier-only key presses', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const hotkeyDisplay = screen.getByRole('button', { name: /Kısayolu ayarlamak için tıklayın/i });
      fireEvent.click(hotkeyDisplay!);

      // Press only Ctrl
      fireEvent.keyDown(hotkeyDisplay!, {
        key: 'Control',
        ctrlKey: true,
        altKey: false,
        shiftKey: false,
        metaKey: false,
      });

      // Should not update config
      expect(defaultProps.onConfigChange).not.toHaveBeenCalled();
      expect(screen.getByText('Tuşlara basın...')).toBeInTheDocument();
    });

    it('exits capture mode on blur', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const hotkeyDisplay = screen.getByRole('button', { name: /Kısayolu ayarlamak için tıklayın/i });
      fireEvent.click(hotkeyDisplay!);
      expect(screen.getByText('Tuşlara basın...')).toBeInTheDocument();

      fireEvent.blur(hotkeyDisplay!);
      expect(screen.queryByText('Tuşlara basın...')).not.toBeInTheDocument();
    });

    it('resets to default hotkey when clicking reset button', () => {
      const config = createMockConfig({
        hotkey: { modifiers: ['ctrl', 'shift'], key: 'K' },
      });
      render(<SynergySettingsPanel {...defaultProps} config={config} />);

      fireEvent.click(screen.getByText('Varsayılana dön'));

      expect(defaultProps.onConfigChange).toHaveBeenCalledWith({
        hotkey: {
          modifiers: ['ctrl', 'alt', 'shift'],
          key: 'M',
        },
      });
    });

    it('displays captured hotkey correctly with meta key', () => {
      const config = createMockConfig({
        hotkey: { modifiers: ['ctrl', 'meta'], key: 'Space' },
      });
      render(<SynergySettingsPanel {...defaultProps} config={config} />);

      expect(screen.getByText('Ctrl')).toBeInTheDocument();
      expect(screen.getByText('Meta')).toBeInTheDocument();
      expect(screen.getByText('Space')).toBeInTheDocument();
    });
  });

  describe('Edge Threshold Slider', () => {
    it('calls onConfigChange when slider value changes', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const slider = screen.getByLabelText(/Kenar eşiği/i);
      fireEvent.change(slider, { target: { value: '15' } });

      expect(defaultProps.onConfigChange).toHaveBeenCalledWith({ edgeThreshold: 15 });
    });

    it('respects min/max bounds', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const slider = screen.getByLabelText(/Kenar eşiği/i);
      expect(slider).toHaveAttribute('min', '1');
      expect(slider).toHaveAttribute('max', '50');
    });

    it('displays current value from config', () => {
      const config = createMockConfig({ edgeThreshold: 25 });
      render(<SynergySettingsPanel {...defaultProps} config={config} />);

      expect(screen.getByText('25px')).toBeInTheDocument();
    });
  });

  describe('Feature Toggles', () => {
    it('toggles cursor warping', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const checkbox = screen.getByRole('checkbox', { name: /İmleci taşı/i });
      expect(checkbox).toBeChecked();

      fireEvent.click(checkbox);
      expect(defaultProps.onConfigChange).toHaveBeenCalledWith({ warpEnabled: false });
    });

    it('toggles focus follows mouse', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const checkbox = screen.getByRole('checkbox', { name: /Klavye fareyi izler/i });
      expect(checkbox).toBeChecked();

      fireEvent.click(checkbox);
      expect(defaultProps.onConfigChange).toHaveBeenCalledWith({ focusFollowsMouse: false });
    });

    it('reflects config values in checkboxes', () => {
      const config = createMockConfig({
        warpEnabled: false,
        focusFollowsMouse: false,
      });
      render(<SynergySettingsPanel {...defaultProps} config={config} />);

      expect(screen.getByRole('checkbox', { name: /İmleci taşı/i })).not.toBeChecked();
      expect(screen.getByRole('checkbox', { name: /Klavye fareyi izler/i })).not.toBeChecked();
    });
  });

  describe('Edge Debounce Slider', () => {
    it('calls onConfigChange when slider value changes', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const slider = screen.getByLabelText(/Kenar bekleme süresi/i);
      fireEvent.change(slider, { target: { value: '100' } });

      expect(defaultProps.onConfigChange).toHaveBeenCalledWith({ debounceMs: 100 });
    });

    it('respects min/max/step bounds', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const slider = screen.getByLabelText(/Kenar bekleme süresi/i);
      expect(slider).toHaveAttribute('min', '0');
      expect(slider).toHaveAttribute('max', '200');
      expect(slider).toHaveAttribute('step', '10');
    });

    it('displays current value from config', () => {
      const config = createMockConfig({ debounceMs: 150 });
      render(<SynergySettingsPanel {...defaultProps} config={config} />);

      expect(screen.getByText('150ms')).toBeInTheDocument();
    });
  });

  describe('Config Synchronization', () => {
    it('updates UI when config prop changes', () => {
      const { rerender } = render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText('5px')).toBeInTheDocument();
      expect(screen.getByText('50ms')).toBeInTheDocument();

      const newConfig = createMockConfig({
        edgeThreshold: 20,
        debounceMs: 100,
        warpEnabled: false,
      });
      rerender(<SynergySettingsPanel {...defaultProps} config={newConfig} />);

      expect(screen.getByText('20px')).toBeInTheDocument();
      expect(screen.getByText('100ms')).toBeInTheDocument();
      expect(screen.getByRole('checkbox', { name: /İmleci taşı/i })).not.toBeChecked();
    });

    it('updates hotkey display when config changes', () => {
      const { rerender } = render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText('Ctrl + Alt + Shift + M')).toBeInTheDocument();

      const newConfig = createMockConfig({
        hotkey: { modifiers: ['ctrl', 'alt'], key: 'K' },
      });
      rerender(<SynergySettingsPanel {...defaultProps} config={newConfig} />);

      expect(screen.getByText('Ctrl + Alt + K')).toBeInTheDocument();
    });
  });

  describe('Accessibility', () => {
    it('has proper ARIA labels on hotkey capture button', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const hotkeyDisplay = screen.getByRole('button', { name: /Kısayolu ayarlamak için tıklayın/i });
      expect(hotkeyDisplay).toHaveAttribute('aria-label', 'Kısayolu ayarlamak için tıklayın');
    });

    it('updates ARIA label when in capture mode', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const hotkeyDisplay = screen.getByRole('button', { name: /Kısayolu ayarlamak için tıklayın/i });
      fireEvent.click(hotkeyDisplay!);
      expect(hotkeyDisplay).toHaveAttribute('aria-label', 'Tuş birleşimine basın...');
    });

    it('has proper labels on sliders', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByRole('slider', { name: /Kenar eşiği/i })).toBeInTheDocument();
      expect(screen.getByRole('slider', { name: /Kenar bekleme süresi/i })).toBeInTheDocument();
    });

    it('has proper labels on checkboxes', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByRole('checkbox', { name: /İmleci taşı/i })).toBeInTheDocument();
      expect(screen.getByRole('checkbox', { name: /Klavye fareyi izler/i })).toBeInTheDocument();
    });
  });
});
