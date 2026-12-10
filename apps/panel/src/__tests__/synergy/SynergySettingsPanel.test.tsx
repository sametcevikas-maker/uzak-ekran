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
      expect(screen.getByText('Loading...')).toBeInTheDocument();
    });

    it('renders Synergy mode toggle section', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText('Synergy Mode')).toBeInTheDocument();
      expect(screen.getByText(/Control multiple computers with one keyboard and mouse/i)).toBeInTheDocument();
      expect(screen.getByRole('button', { name: /Disabled/i })).toBeInTheDocument();
    });

    it('renders hotkey configuration section', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText('Toggle Hotkey')).toBeInTheDocument();
      expect(screen.getByText(/Press the key combination to set a new hotkey/i)).toBeInTheDocument();
      expect(screen.getByText('Ctrl')).toBeInTheDocument();
      expect(screen.getByText('Alt')).toBeInTheDocument();
      expect(screen.getByText('Shift')).toBeInTheDocument();
      expect(screen.getByText('M')).toBeInTheDocument();
      expect(screen.getByText('Reset to default')).toBeInTheDocument();
    });

    it('renders edge threshold slider', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText('Edge Threshold')).toBeInTheDocument();
      expect(screen.getByText('5px')).toBeInTheDocument();
      expect(screen.getByText('1px (sensitive)')).toBeInTheDocument();
      expect(screen.getByText('50px (requires deliberate movement)')).toBeInTheDocument();
      const slider = screen.getByRole('slider', { name: /Edge Threshold/i });
      expect(slider).toHaveAttribute('min', '1');
      expect(slider).toHaveAttribute('max', '50');
      expect(slider).toHaveValue('5');
    });

    it('renders feature toggles', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText('Features')).toBeInTheDocument();
      expect(screen.getByText('Cursor Warping')).toBeInTheDocument();
      expect(screen.getByText(/Automatically move cursor to adjacent screen when hitting edge/i)).toBeInTheDocument();
      expect(screen.getByText('Focus Follows Mouse')).toBeInTheDocument();
      expect(screen.getByText(/Keyboard input follows cursor to the active screen/i)).toBeInTheDocument();

      const warpCheckbox = screen.getByRole('checkbox', { name: /Cursor Warping/i });
      const focusCheckbox = screen.getByRole('checkbox', { name: /Focus Follows Mouse/i });
      expect(warpCheckbox).toBeChecked();
      expect(focusCheckbox).toBeChecked();
    });

    it('renders edge debounce slider', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText('Edge Debounce')).toBeInTheDocument();
      expect(screen.getByText('50ms')).toBeInTheDocument();
      expect(screen.getByText('0ms (instant)')).toBeInTheDocument();
      expect(screen.getByText('200ms (very stable)')).toBeInTheDocument();
      const slider = screen.getByRole('slider', { name: /Edge Debounce/i });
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

      expect(screen.getByText('Current Layout')).toBeInTheDocument();
      expect(screen.getByText('Screens:')).toBeInTheDocument();
      expect(screen.getByText('2')).toBeInTheDocument();
      expect(screen.getByText('Active Screen:')).toBeInTheDocument();
      expect(screen.getByText('screen-1')).toBeInTheDocument();
      expect(screen.getByText('Version:')).toBeInTheDocument();
      expect(screen.getByText('3')).toBeInTheDocument();
      expect(screen.getByText('DPI Scales:')).toBeInTheDocument();
      expect(screen.getByText('Screen 1: 1x, Screen 2: 1.5x')).toBeInTheDocument();
    });

    it('renders global hotkey hint', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByText(/Global Hotkey:/i)).toBeInTheDocument();
      expect(screen.getByText('Ctrl + Alt + Shift + M')).toBeInTheDocument();
      expect(screen.getByText(/Works system-wide when Synergy is enabled/i)).toBeInTheDocument();
    });
  });

  describe('Enable/Disable Toggle', () => {
    it('shows Enabled button when disabled', () => {
      render(<SynergySettingsPanel {...defaultProps} isEnabled={false} />);
      expect(screen.getByRole('button', { name: /Disabled/i })).toBeInTheDocument();
    });

    it('shows Disabled button when enabled', () => {
      render(<SynergySettingsPanel {...defaultProps} isEnabled={true} />);
      expect(screen.getByRole('button', { name: /Enabled/i })).toBeInTheDocument();
    });

    it('calls onEnable when clicking Disabled button', () => {
      render(<SynergySettingsPanel {...defaultProps} isEnabled={false} />);
      fireEvent.click(screen.getByRole('button', { name: /Disabled/i }));
      expect(defaultProps.onEnable).toHaveBeenCalledTimes(1);
    });

    it('calls onDisable when clicking Enabled button', () => {
      render(<SynergySettingsPanel {...defaultProps} isEnabled={true} />);
      fireEvent.click(screen.getByRole('button', { name: /Enabled/i }));
      expect(defaultProps.onDisable).toHaveBeenCalledTimes(1);
    });

    it('updates button text when isEnabled prop changes', () => {
      const { rerender } = render(<SynergySettingsPanel {...defaultProps} isEnabled={false} />);
      expect(screen.getByRole('button', { name: /Disabled/i })).toBeInTheDocument();

      rerender(<SynergySettingsPanel {...defaultProps} isEnabled={true} />);
      expect(screen.getByRole('button', { name: /Enabled/i })).toBeInTheDocument();
    });
  });

  describe('Hotkey Capture', () => {
    it('enters capture mode when clicking hotkey display', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const hotkeyDisplay = screen.getByRole('button', { name: /Click to set hotkey/i });
      fireEvent.click(hotkeyDisplay!);

      expect(screen.getByText('Press keys...')).toBeInTheDocument();
      expect(hotkeyDisplay).toHaveAttribute('aria-label', 'Press key combination...');
    });

    it('captures new hotkey on key press', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const hotkeyDisplay = screen.getByRole('button', { name: /Click to set hotkey/i });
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
      expect(screen.queryByText('Press keys...')).not.toBeInTheDocument();
    });

    it('ignores modifier-only key presses', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const hotkeyDisplay = screen.getByRole('button', { name: /Click to set hotkey/i });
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
      expect(screen.getByText('Press keys...')).toBeInTheDocument();
    });

    it('exits capture mode on blur', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const hotkeyDisplay = screen.getByRole('button', { name: /Click to set hotkey/i });
      fireEvent.click(hotkeyDisplay!);
      expect(screen.getByText('Press keys...')).toBeInTheDocument();

      fireEvent.blur(hotkeyDisplay!);
      expect(screen.queryByText('Press keys...')).not.toBeInTheDocument();
    });

    it('resets to default hotkey when clicking reset button', () => {
      const config = createMockConfig({
        hotkey: { modifiers: ['ctrl', 'shift'], key: 'K' },
      });
      render(<SynergySettingsPanel {...defaultProps} config={config} />);

      fireEvent.click(screen.getByText('Reset to default'));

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

      const slider = screen.getByLabelText(/Edge Threshold/i);
      fireEvent.change(slider, { target: { value: '15' } });

      expect(defaultProps.onConfigChange).toHaveBeenCalledWith({ edgeThreshold: 15 });
    });

    it('respects min/max bounds', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const slider = screen.getByLabelText(/Edge Threshold/i);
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

      const checkbox = screen.getByRole('checkbox', { name: /Cursor Warping/i });
      expect(checkbox).toBeChecked();

      fireEvent.click(checkbox);
      expect(defaultProps.onConfigChange).toHaveBeenCalledWith({ warpEnabled: false });
    });

    it('toggles focus follows mouse', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const checkbox = screen.getByRole('checkbox', { name: /Focus Follows Mouse/i });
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

      expect(screen.getByRole('checkbox', { name: /Cursor Warping/i })).not.toBeChecked();
      expect(screen.getByRole('checkbox', { name: /Focus Follows Mouse/i })).not.toBeChecked();
    });
  });

  describe('Edge Debounce Slider', () => {
    it('calls onConfigChange when slider value changes', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const slider = screen.getByLabelText(/Edge Debounce/i);
      fireEvent.change(slider, { target: { value: '100' } });

      expect(defaultProps.onConfigChange).toHaveBeenCalledWith({ debounceMs: 100 });
    });

    it('respects min/max/step bounds', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const slider = screen.getByLabelText(/Edge Debounce/i);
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
      expect(screen.getByRole('checkbox', { name: /Cursor Warping/i })).not.toBeChecked();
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

      const hotkeyDisplay = screen.getByRole('button', { name: /Click to set hotkey/i });
      expect(hotkeyDisplay).toHaveAttribute('aria-label', 'Click to set hotkey');
    });

    it('updates ARIA label when in capture mode', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      const hotkeyDisplay = screen.getByRole('button', { name: /Click to set hotkey/i });
      fireEvent.click(hotkeyDisplay!);
      expect(hotkeyDisplay).toHaveAttribute('aria-label', 'Press key combination...');
    });

    it('has proper labels on sliders', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByRole('slider', { name: /Edge Threshold/i })).toBeInTheDocument();
      expect(screen.getByRole('slider', { name: /Edge Debounce/i })).toBeInTheDocument();
    });

    it('has proper labels on checkboxes', () => {
      render(<SynergySettingsPanel {...defaultProps} />);

      expect(screen.getByRole('checkbox', { name: /Cursor Warping/i })).toBeInTheDocument();
      expect(screen.getByRole('checkbox', { name: /Focus Follows Mouse/i })).toBeInTheDocument();
    });
  });
});
