import React from 'react';
import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { DndContext } from '@dnd-kit/core';
import { SynergyLayoutEditor } from '@/components/SynergyLayoutEditor';
import type { ScreenLayout, Screen } from '@/lib/synergy/types';

// Test utilities
const createMockLayout = (screens: Screen[] = [], currentScreenId = 'screen-1'): ScreenLayout => ({
  screens,
  currentScreenId,
  version: 1,
});

const createScreen = (overrides: Partial<Screen> = {}): Screen => ({
  id: `screen-${Date.now()}-${Math.random()}`,
  computerId: 'local',
  name: 'Test Screen',
  bounds: { x: 0, y: 0, width: 1920, height: 1080, left: 0, top: 0, right: 1920, bottom: 1080 },
  physicalBounds: { x: 0, y: 0, width: 1920, height: 1080, left: 0, top: 0, right: 1920, bottom: 1080 },
  position: {},
  dpiScale: 1.0,
  isPrimary: true,
  ...overrides,
});

const defaultProps = {
  layout: createMockLayout(),
  currentScreenId: 'screen-1',
  onLayoutChange: jest.fn(),
  onScreenSelect: jest.fn(),
  onAddScreen: jest.fn(),
  onRemoveScreen: jest.fn(),
  isEditing: true,
};

describe('SynergyLayoutEditor', () => {
  beforeEach(() => {
    jest.clearAllMocks();
  });

  describe('Rendering', () => {
    it('renders edit mode UI when isEditing is true', () => {
      const layout = createMockLayout([createScreen({ id: 'screen-1', name: 'Screen 1' })], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      expect(screen.getByText('Screen Layout')).toBeInTheDocument();
      expect(screen.getByText('1 screen')).toBeInTheDocument();
      expect(screen.getByRole('button', { name: /Add Screen/i })).toBeInTheDocument();
    });

    it('renders read-only view when isEditing is false', () => {
      const layout = createMockLayout([createScreen({ id: 'screen-1' })], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" isEditing={false} />);

      expect(screen.getByText(/Enable edit mode to arrange screens/i)).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /Add Screen/i })).not.toBeInTheDocument();
    });

    it('displays screen cards with correct info', () => {
      const screen1 = createScreen({ id: 'screen-1', name: 'Primary Screen', isPrimary: true });
      const screen2 = createScreen({ id: 'screen-2', name: 'Secondary Screen', isPrimary: false });
      const layout = createMockLayout([screen1, screen2], 'screen-1');

      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      // Use getAllByText since there are multiple occurrences (card + matrix)
      const primaryTexts = screen.getAllByText('Primary Screen');
      expect(primaryTexts.length).toBeGreaterThanOrEqual(1);
      const secondaryTexts = screen.getAllByText('Secondary Screen');
      expect(secondaryTexts.length).toBeGreaterThanOrEqual(1);

      // Check for Primary badge
      expect(screen.getByText('Primary')).toBeInTheDocument();
      // Check for resolution (use getAllByText since it appears twice)
      const resolutions = screen.getAllByText('1920×1080');
      expect(resolutions.length).toBeGreaterThanOrEqual(1);
    });

    it('shows connection matrix when multiple screens exist', () => {
      const screen1 = createScreen({ id: 'screen-1', name: 'Screen A' });
      const screen2 = createScreen({ id: 'screen-2', name: 'Screen B' });
      const layout = createMockLayout([screen1, screen2], 'screen-1');

      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      expect(screen.getByText('Screen Connections')).toBeInTheDocument();
      // Use getAllByText since screen names appear in cards and matrix
      const screenATexts = screen.getAllByText('Screen A');
      expect(screenATexts.length).toBeGreaterThanOrEqual(1);
      const screenBTexts = screen.getAllByText('Screen B');
      expect(screenBTexts.length).toBeGreaterThanOrEqual(1);
    });

    it('displays layout JSON in details element', () => {
      const layout = createMockLayout([createScreen({ id: 'screen-1' })], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      const details = screen.getByText('Layout JSON').closest('details');
      expect(details).toBeInTheDocument();
      fireEvent.click(screen.getByText('Layout JSON'));
      expect(screen.getByText(/screen-1/)).toBeInTheDocument();
    });
  });

  describe('Adding Screens', () => {
    it('calls onAddScreen and onLayoutChange when adding a screen', () => {
      const layout = createMockLayout([createScreen({ id: 'screen-1' })], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      fireEvent.click(screen.getByRole('button', { name: /Add Screen/i }));

      expect(defaultProps.onAddScreen).toHaveBeenCalledTimes(1);
      expect(defaultProps.onLayoutChange).toHaveBeenCalledWith(
        expect.objectContaining({
          screens: expect.arrayContaining([
            expect.objectContaining({ id: 'screen-1' }),
            expect.objectContaining({ name: 'Screen 2' }),
          ]),
          version: 2,
        })
      );
    });

    it('positions new screen to the right of existing screens', () => {
      const screen1 = createScreen({ id: 'screen-1', bounds: { x: 0, y: 0, width: 1920, height: 1080, left: 0, top: 0, right: 1920, bottom: 1080 } });
      const layout = createMockLayout([screen1], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      fireEvent.click(screen.getByRole('button', { name: /Add Screen/i }));

      expect(defaultProps.onLayoutChange).toHaveBeenCalledWith(
        expect.objectContaining({
          screens: expect.arrayContaining([
            expect.objectContaining({ bounds: expect.objectContaining({ x: 1920 }) }),
          ]),
        })
      );
    });
  });

  describe('Removing Screens', () => {
    it('does not allow removing the last screen', () => {
      const layout = createMockLayout([createScreen({ id: 'screen-1' })], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      // Should not have remove button for single screen or should not call onRemoveScreen
      const removeButtons = screen.getAllByRole('button', { name: /Remove screen/i });
      if (removeButtons.length > 0) {
        fireEvent.click(removeButtons[0]);
        expect(defaultProps.onRemoveScreen).not.toHaveBeenCalled();
      }
    });

    it('calls onRemoveScreen and onLayoutChange when removing a screen', () => {
      const screen1 = createScreen({ id: 'screen-1' });
      const screen2 = createScreen({ id: 'screen-2' });
      const layout = createMockLayout([screen1, screen2], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      const removeButtons = screen.getAllByRole('button', { name: /Remove screen/i });
      expect(removeButtons).toHaveLength(2);
      fireEvent.click(removeButtons[1]); // Remove second screen

      expect(defaultProps.onRemoveScreen).toHaveBeenCalledWith('screen-2');
      expect(defaultProps.onLayoutChange).toHaveBeenCalledWith(
        expect.objectContaining({
          screens: expect.arrayContaining([
            expect.objectContaining({ id: 'screen-1' }),
          ]),
          version: 2,
        })
      );
    });

    it('cleans up references to removed screen in position objects', () => {
      const screen1 = createScreen({ id: 'screen-1', position: { rightOf: 'screen-2' } });
      const screen2 = createScreen({ id: 'screen-2', position: { leftOf: 'screen-1' } });
      const layout = createMockLayout([screen1, screen2], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      const removeButtons = screen.getAllByRole('button', { name: /Remove screen/i });
      fireEvent.click(removeButtons[1]); // Remove screen-2

      expect(defaultProps.onLayoutChange).toHaveBeenCalledWith(
        expect.objectContaining({
          screens: expect.arrayContaining([
            expect.objectContaining({
              position: expect.objectContaining({ rightOf: undefined }),
            }),
          ]),
        })
      );
    });

    it('updates currentScreenId if removed screen was active', () => {
      const screen1 = createScreen({ id: 'screen-1' });
      const screen2 = createScreen({ id: 'screen-2' });
      const layout = createMockLayout([screen1, screen2], 'screen-2'); // screen-2 is active
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-2" />);

      const removeButtons = screen.getAllByRole('button', { name: /Remove screen/i });
      fireEvent.click(removeButtons[1]); // Remove active screen-2

      expect(defaultProps.onLayoutChange).toHaveBeenCalledWith(
        expect.objectContaining({
          currentScreenId: 'screen-1',
        })
      );
    });
  });

  describe('Screen Selection', () => {
    it('calls onScreenSelect and onLayoutChange when selecting a screen', () => {
      const screen1 = createScreen({ id: 'screen-1', name: 'Screen 1' });
      const screen2 = createScreen({ id: 'screen-2', name: 'Screen 2' });
      const layout = createMockLayout([screen1, screen2], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      // Click on the second screen card (the card container, not drag handle or remove button)
      // The card is the div with border classes that contains the screen name
      const screen2Cards = screen.getAllByText('Screen 2');
      const screen2Card = screen2Cards[0].closest('div[class*="border"]');
      fireEvent.click(screen2Card!);

      expect(defaultProps.onScreenSelect).toHaveBeenCalledWith('screen-2');
      expect(defaultProps.onLayoutChange).toHaveBeenCalledWith(
        expect.objectContaining({
          currentScreenId: 'screen-2',
          version: 2,
        })
      );
    });

    it('highlights currently selected screen', () => {
      const screen1 = createScreen({ id: 'screen-1', name: 'Screen 1' });
      const screen2 = createScreen({ id: 'screen-2', name: 'Screen 2' });
      const layout = createMockLayout([screen1, screen2], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      const screen1Cards = screen.getAllByText('Screen 1');
      const screen2Cards = screen.getAllByText('Screen 2');

      // First occurrence is the card, second is in matrix
      const screen1Card = screen1Cards[0].closest('div[class*="border"]');
      const screen2Card = screen2Cards[0].closest('div[class*="border"]');

      expect(screen1Card).toHaveClass('border-blue-500');
      expect(screen2Card).not.toHaveClass('border-blue-500');
    });
  });

  describe('Connection Matrix', () => {
    it('renders dropdowns for each screen pair', () => {
      const screen1 = createScreen({ id: 'screen-1', name: 'Screen A' });
      const screen2 = createScreen({ id: 'screen-2', name: 'Screen B' });
      const layout = createMockLayout([screen1, screen2], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      const selects = screen.getAllByRole('combobox');
      expect(selects).toHaveLength(2); // Two cells (A->B and B->A)
    });

    it('updates position when connection direction changes', () => {
      const screen1 = createScreen({ id: 'screen-1', name: 'Screen A' });
      const screen2 = createScreen({ id: 'screen-2', name: 'Screen B' });
      const layout = createMockLayout([screen1, screen2], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      const selects = screen.getAllByRole('combobox');
      const selectAtoB = selects[0]; // Screen A -> Screen B

      fireEvent.change(selectAtoB, { target: { value: 'rightOf' } });

      expect(defaultProps.onLayoutChange).toHaveBeenCalledWith(
        expect.objectContaining({
          screens: expect.arrayContaining([
            expect.objectContaining({
              id: 'screen-1',
              position: expect.objectContaining({ rightOf: 'screen-2' }),
            }),
          ]),
        })
      );
    });

    it('sets reverse direction on target screen (matches component behavior)', () => {
      const screen1 = createScreen({ id: 'screen-1', name: 'Screen A' });
      const screen2 = createScreen({ id: 'screen-2', name: 'Screen B' });
      const layout = createMockLayout([screen1, screen2], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      const selects = screen.getAllByRole('combobox');
      // Component's getReverseDirection('rightOf') returns 'leftOf'
      fireEvent.change(selects[0], { target: { value: 'rightOf' } }); // A right of B

      // The component sets reverse direction - check both screens updated
      expect(defaultProps.onLayoutChange).toHaveBeenCalledWith(
        expect.objectContaining({
          screens: expect.arrayContaining([
            expect.objectContaining({
              id: 'screen-1',
              position: expect.objectContaining({ rightOf: 'screen-2' }),
            }),
            expect.objectContaining({
              id: 'screen-2',
              position: expect.objectContaining({ leftOf: 'screen-1' }),
            }),
          ]),
        })
      );
    });

    it('clears connection when selecting empty option', () => {
      const screen1 = createScreen({ id: 'screen-1', name: 'Screen A', position: { rightOf: 'screen-2' } });
      const screen2 = createScreen({ id: 'screen-2', name: 'Screen B', position: { leftOf: 'screen-1' } });
      const layout = createMockLayout([screen1, screen2], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      const selects = screen.getAllByRole('combobox');
      fireEvent.change(selects[0], { target: { value: '' } });

      const layoutChangeCall = defaultProps.onLayoutChange.mock.calls[0][0];
      expect(layoutChangeCall.screens).toEqual(
        expect.arrayContaining([
          expect.objectContaining({ id: 'screen-1', position: expect.not.objectContaining({ rightOf: expect.anything() }) }),
          expect.objectContaining({ id: 'screen-2', position: expect.not.objectContaining({ leftOf: expect.anything() }) }),
        ])
      );
    });
  });

  describe('Drag and Drop Reordering', () => {
    it('renders multiple screens without error', () => {
      // Note: Full dnd-kit testing requires more setup
      // This tests that the component renders without error
      const screen1 = createScreen({ id: 'screen-1', name: 'Screen 1' });
      const screen2 = createScreen({ id: 'screen-2', name: 'Screen 2' });
      const screen3 = createScreen({ id: 'screen-3', name: 'Screen 3' });
      const layout = createMockLayout([screen1, screen2, screen3], 'screen-1');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-1" />);

      // The drag and drop is handled by dnd-kit internally
      // We test that the component renders without error
      const screen1Texts = screen.getAllByText('Screen 1');
      const screen2Texts = screen.getAllByText('Screen 2');
      const screen3Texts = screen.getAllByText('Screen 3');
      expect(screen1Texts.length).toBeGreaterThanOrEqual(1);
      expect(screen2Texts.length).toBeGreaterThanOrEqual(1);
      expect(screen3Texts.length).toBeGreaterThanOrEqual(1);
    });
  });

  describe('Props Synchronization', () => {
    it('syncs with layout prop changes', () => {
      const screen1 = createScreen({ id: 'screen-1', name: 'Screen 1' });
      const initialLayout = createMockLayout([screen1], 'screen-1');
      const { rerender } = render(<SynergyLayoutEditor {...defaultProps} layout={initialLayout} currentScreenId="screen-1" />);

      const screen1Texts = screen.getAllByText('Screen 1');
      expect(screen1Texts.length).toBeGreaterThanOrEqual(1);

      // Update layout with new screen
      const screen2 = createScreen({ id: 'screen-2', name: 'Screen 2' });
      const updatedLayout = createMockLayout([screen1, screen2], 'screen-2');
      rerender(<SynergyLayoutEditor {...defaultProps} layout={updatedLayout} currentScreenId="screen-2" />);

      const screen2Texts = screen.getAllByText('Screen 2');
      expect(screen2Texts.length).toBeGreaterThanOrEqual(1);
      expect(screen.getByText('2 screens')).toBeInTheDocument();
    });
  });

  describe('Edge Cases', () => {
    it('handles empty layout gracefully', () => {
      const layout = createMockLayout([], '');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="" />);

      expect(screen.getByText('0 screens')).toBeInTheDocument();
      expect(screen.getByRole('button', { name: /Add Screen/i })).toBeInTheDocument();
    });

    it('handles layout with screens but no currentScreenId', () => {
      const screen1 = createScreen({ id: 'screen-1', name: 'Test Screen' });
      const layout = createMockLayout([screen1], '');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="" />);

      const screenTexts = screen.getAllByText('Test Screen');
      expect(screenTexts.length).toBeGreaterThanOrEqual(1);
    });

    it('shows Active badge for current screen', () => {
      const screen1 = createScreen({ id: 'screen-1', name: 'Screen 1' });
      const screen2 = createScreen({ id: 'screen-2', name: 'Screen 2' });
      const layout = createMockLayout([screen1, screen2], 'screen-2');
      render(<SynergyLayoutEditor {...defaultProps} layout={layout} currentScreenId="screen-2" />);

      expect(screen.getByText('Active')).toBeInTheDocument();
      // Active badge should be on screen-2
      const activeBadge = screen.getByText('Active');
      expect(activeBadge.closest('div')?.textContent).toContain('Screen 2');
    });
  });
});
