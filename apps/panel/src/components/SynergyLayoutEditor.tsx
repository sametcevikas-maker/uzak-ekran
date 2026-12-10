'use client';

import React, { useState, useRef, useEffect, useCallback } from 'react';
import { DndContext, closestCenter, KeyboardSensor, PointerSensor, useSensor, useSensors, DragEndEvent, DragOverEvent } from '@dnd-kit/core';
import { arrayMove, SortableContext, sortableKeyboardCoordinates, verticalListSortingStrategy, useSortable } from '@dnd-kit/sortable';
import { CSS } from '@dnd-kit/utilities';
import type { Screen, ScreenLayout, ScreenPosition, RectInt32 } from '@/lib/synergy/types';

interface SynergyLayoutEditorProps {
  layout: ScreenLayout | null;
  currentScreenId: string | null;
  onLayoutChange: (layout: ScreenLayout) => void;
  onScreenSelect: (screenId: string) => void;
  onAddScreen: () => void;
  onRemoveScreen: (screenId: string) => void;
  isEditing: boolean;
}

interface SortableScreenProps {
  screen: Screen;
  isCurrent: boolean;
  onSelect: () => void;
  onRemove: () => void;
  index: number;
}

function SortableScreen({ screen, isCurrent, onSelect, onRemove, index }: SortableScreenProps) {
  const {
    attributes,
    listeners,
    setNodeRef,
    transform,
    transition,
    isDragging,
  } = useSortable({ id: screen.id });

  const handleCardClick = (e: React.MouseEvent) => {
    // Don't select if clicking on drag handle or remove button
    if ((e.target as HTMLElement).closest('[aria-label="Drag to reorder"]') ||
        (e.target as HTMLElement).closest('[aria-label="Remove screen"]') ||
        (e.target as HTMLElement).closest('button')) {
      return;
    }
    onSelect();
  };

  const style = {
    transform: CSS.Transform.toString(transform),
    transition,
    opacity: isDragging ? 0.5 : 1,
  };

  const position = screen.position;
  const connections = [
    { dir: 'left', label: '←', target: position.leftOf },
    { dir: 'right', label: '→', target: position.rightOf },
    { dir: 'top', label: '↑', target: position.above },
    { dir: 'bottom', label: '↓', target: position.below },
  ].filter((c) => c.target);

  return (
    <div
      ref={setNodeRef}
      style={style}
      onClick={handleCardClick}
      className={`group relative p-4 bg-white dark:bg-gray-800 rounded-lg border-2 transition-all duration-200 cursor-pointer ${
        isCurrent
          ? 'border-blue-500 shadow-lg shadow-blue-500/20'
          : 'border-gray-200 dark:border-gray-700 hover:border-gray-300 dark:hover:border-gray-600'
      }`}
    >
      <div className="flex items-start justify-between">
        <div className="flex items-center gap-3">
          <div
            {...attributes}
            {...listeners}
            className="cursor-grab active:cursor-grabbing p-1 hover:bg-gray-100 dark:hover:bg-gray-700 rounded"
            aria-label="Drag to reorder"
          >
            <svg className="w-5 h-5 text-gray-400" fill="none" stroke="currentColor" viewBox="0 0 24 24">
              <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M4 8h16M4 16h16" />
            </svg>
          </div>
          <div className="flex flex-col">
            <div className="flex items-center gap-2">
              <span className="font-medium text-gray-900 dark:text-white">{screen.name}</span>
              {screen.isPrimary && (
                <span className="text-xs px-1.5 py-0.5 bg-blue-100 dark:bg-blue-900 text-blue-700 dark:text-blue-300 rounded">
                  Primary
                </span>
              )}
              {isCurrent && (
                <span className="text-xs px-1.5 py-0.5 bg-green-100 dark:bg-green-900 text-green-700 dark:text-green-300 rounded">
                  Active
                </span>
              )}
            </div>
            <div className="text-xs text-gray-500 dark:text-gray-400 flex items-center gap-4">
              <span>{screen.physicalBounds.width}×{screen.physicalBounds.height}</span>
              <span>@{screen.dpiScale}x</span>
              <span>{screen.computerId}</span>
            </div>
          </div>
        </div>
        <div className="flex items-center gap-2">
          {connections.map((conn) => (
            <button
              key={conn.dir}
              onClick={(e) => { e.stopPropagation(); }}
              className="p-1.5 text-xs text-gray-600 dark:text-gray-400 hover:text-blue-600 dark:hover:text-blue-400 hover:bg-blue-50 dark:hover:bg-blue-900/20 rounded transition-colors"
              title={`${conn.label} ${conn.target}`}
            >
              {conn.label}
            </button>
          ))}
          <button
            onClick={(e) => { e.stopPropagation(); onRemove(); }}
            className="p-1.5 text-gray-400 hover:text-red-500 hover:bg-red-50 dark:hover:bg-red-900/20 rounded transition-colors"
            aria-label="Remove screen"
          >
            <svg className="w-4 h-4" fill="none" stroke="currentColor" viewBox="0 0 24 24">
              <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M6 18L18 6M6 6l12 12" />
            </svg>
          </button>
        </div>
      </div>

      {/* Connection visualization */}
      {connections.length > 0 && (
        <div className="mt-3 pt-3 border-t border-gray-100 dark:border-gray-700">
          <div className="flex flex-wrap gap-2">
            {connections.map((conn) => (
              <span
                key={conn.dir}
                className="inline-flex items-center gap-1 px-2 py-1 text-xs bg-gray-50 dark:bg-gray-700 rounded-full"
              >
                <span className="font-mono">{conn.label}</span>
                <span className="text-gray-600 dark:text-gray-400">{conn.target}</span>
              </span>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}

export function SynergyLayoutEditor({
  layout,
  currentScreenId,
  onLayoutChange,
  onScreenSelect,
  onAddScreen,
  onRemoveScreen,
  isEditing,
}: SynergyLayoutEditorProps) {
  const [screens, setScreens] = useState<Screen[]>(layout?.screens ?? []);
  const [selectedScreenId, setSelectedScreenId] = useState<string | null>(currentScreenId);

  // Sync with props
  useEffect(() => {
    if (layout) {
      setScreens(layout.screens);
      setSelectedScreenId(layout.currentScreenId);
    }
  }, [layout]);

  const sensors = useSensors(
    useSensor(PointerSensor, {
      activationConstraint: {
        distance: 8,
      },
    }),
    useSensor(KeyboardSensor, {
      coordinateGetter: sortableKeyboardCoordinates,
    })
  );

  const handleDragEnd = useCallback((event: DragEndEvent) => {
    const { active, over } = event;
    if (over && active.id !== over.id) {
      setScreens((items) => {
        const oldIndex = items.findIndex((s) => s.id === active.id);
        const newIndex = items.findIndex((s) => s.id === over.id);
        return arrayMove(items, oldIndex, newIndex);
      });
    }
  }, []);

  const handleDragOver = useCallback((event: DragOverEvent) => {
    // Optional: handle drag over for visual feedback
  }, []);

  const handleAddScreen = useCallback(() => {
    const newScreen: Screen = {
      id: `screen-${Date.now()}`,
      computerId: 'local',
      name: `Screen ${screens.length + 1}`,
      bounds: {
        x: screens.length * 1920,
        y: 0,
        width: 1920,
        height: 1080,
        left: screens.length * 1920,
        top: 0,
        right: (screens.length + 1) * 1920,
        bottom: 1080,
      },
      physicalBounds: {
        x: 0,
        y: 0,
        width: 1920,
        height: 1080,
        left: 0,
        top: 0,
        right: 1920,
        bottom: 1080,
      },
      position: {},
      dpiScale: 1.0,
      isPrimary: screens.length === 0,
    };

    const newScreens = [...screens, newScreen];
    setScreens(newScreens);
    onLayoutChange({
      screens: newScreens,
      currentScreenId: currentScreenId ?? newScreen.id,
      version: (layout?.version ?? 0) + 1,
    });
    onAddScreen();
  }, [screens, currentScreenId, layout, onLayoutChange, onAddScreen]);

  const handleRemoveScreen = useCallback((screenId: string) => {
    if (screens.length <= 1) return; // Prevent removing last screen

    const newScreens = screens.filter((s) => s.id !== screenId);
    // Clean up references to removed screen
    const cleanedScreens = newScreens.map((s) => ({
      ...s,
      position: {
        ...s.position,
        leftOf: s.position.leftOf === screenId ? undefined : s.position.leftOf,
        rightOf: s.position.rightOf === screenId ? undefined : s.position.rightOf,
        above: s.position.above === screenId ? undefined : s.position.above,
        below: s.position.below === screenId ? undefined : s.position.below,
      },
    }));

    setScreens(cleanedScreens);
    const newCurrentId = currentScreenId === screenId ? cleanedScreens[0].id : currentScreenId;
    setSelectedScreenId(newCurrentId ?? null);
    onLayoutChange({
      screens: cleanedScreens,
      currentScreenId: newCurrentId ?? '',
      version: (layout?.version ?? 0) + 1,
    });
    onRemoveScreen(screenId);
  }, [screens, currentScreenId, layout, onLayoutChange, onRemoveScreen]);

  const handleScreenSelect = useCallback((screenId: string) => {
    setSelectedScreenId(screenId);
    onScreenSelect(screenId);
    onLayoutChange({
      ...layout!,
      currentScreenId: screenId,
      version: (layout?.version ?? 0) + 1,
    });
  }, [layout, onLayoutChange, onScreenSelect]);

  const handlePositionChange = useCallback((sourceScreenId: string, direction: keyof ScreenPosition, targetScreenId: string | undefined) => {
    setScreens((currentScreens) => {
      // Find the source screen to know what direction to clear if direction is empty
      const sourceScreen = currentScreens.find(s => s.id === sourceScreenId);
      let prevDirection = direction;
      if (!prevDirection && sourceScreen && targetScreenId) {
        const foundKey = Object.keys(sourceScreen.position).find(
          key => sourceScreen.position[key as keyof ScreenPosition] === targetScreenId
        );
        if (foundKey) {
          prevDirection = foundKey as keyof ScreenPosition;
        }
      }

      const updatedScreens = currentScreens.map((s) => {
        if (s.id === sourceScreenId) {
          // Set or clear the direction on the source screen pointing to target
          const newPosition = { ...s.position };
          if (direction && targetScreenId) {
            newPosition[direction] = targetScreenId;
          } else if (prevDirection) {
            // Clear the previous direction that pointed to target
            delete newPosition[prevDirection];
          }
          return { ...s, position: newPosition };
        }
        if (targetScreenId && s.id === targetScreenId) {
          if (direction) {
            // Set the reverse direction on the target screen pointing back to source
            const reverseDir = getReverseDirection(direction) as keyof ScreenPosition;
            if (reverseDir) {
              return { ...s, position: { ...s.position, [reverseDir]: sourceScreenId } };
            }
          } else if (prevDirection) {
            // Clearing a connection - remove reverse direction if it points to source
            const reverseDir = getReverseDirection(prevDirection) as keyof ScreenPosition;
            const targetPosition = { ...s.position };
            if (reverseDir && targetPosition[reverseDir] === sourceScreenId) {
              delete targetPosition[reverseDir];
              return { ...s, position: targetPosition };
            }
          }
        }
        return s;
      });
      onLayoutChange({
        ...layout!,
        screens: updatedScreens,
        version: (layout?.version ?? 0) + 1,
      });
      return updatedScreens;
    });
  }, [layout, onLayoutChange]);

  if (!isEditing) {
    return (
      <div className="p-4 bg-gray-50 dark:bg-gray-800/50 rounded-lg">
        <div className="text-center text-gray-500 dark:text-gray-400 py-8">
          <svg className="mx-auto h-12 w-12 text-gray-300 dark:text-gray-600" fill="none" stroke="currentColor" viewBox="0 0 24 24">
            <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={1.5} d="M9 19v-6a2 2 0 00-2-2H5a2 2 0 00-2 2v6a2 2 0 002 2h2a2 2 0 002-2zm0 0V9a2 2 0 012-2h2a2 2 0 012 2v10m-6 0a2 2 0 002 2h2a2 2 0 002-2m0 0V5a2 2 0 012-2h2a2 2 0 012 2v14a2 2 0 01-2 2h-2a2 2 0 01-2-2z" />
          </svg>
          <p className="mt-2">Enable edit mode to arrange screens</p>
        </div>
      </div>
    );
  }

  return (
    <div className="space-y-4">
      {/* Toolbar */}
      <div className="flex items-center justify-between p-4 bg-white dark:bg-gray-800 rounded-lg border border-gray-200 dark:border-gray-700">
        <div className="flex items-center gap-4">
          <h3 className="text-lg font-semibold text-gray-900 dark:text-white">Screen Layout</h3>
          <span className="text-sm text-gray-500 dark:text-gray-400">
            {screens.length} screen{screens.length !== 1 ? 's' : ''}
          </span>
        </div>
        <button
          onClick={handleAddScreen}
          className="px-3 py-1.5 text-sm font-medium text-white bg-blue-600 hover:bg-blue-700 rounded-lg transition-colors flex items-center gap-1.5"
        >
          <svg className="w-4 h-4" fill="none" stroke="currentColor" viewBox="0 0 24 24">
            <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M12 4v16m8-8H4" />
          </svg>
          Add Screen
        </button>
      </div>

      {/* Canvas */}
      <DndContext
        sensors={sensors}
        collisionDetection={closestCenter}
        onDragEnd={handleDragEnd}
        onDragOver={handleDragOver}
      >
        <SortableContext items={screens.map((s) => s.id)} strategy={verticalListSortingStrategy}>
          <div className="grid gap-4" style={{ gridTemplateColumns: 'repeat(auto-fill, minmax(300px, 1fr))' }}>
            {screens.map((screen, index) => (
              <SortableScreen
                key={screen.id}
                screen={screen}
                isCurrent={screen.id === selectedScreenId}
                onSelect={() => handleScreenSelect(screen.id)}
                onRemove={() => handleRemoveScreen(screen.id)}
                index={index}
              />
            ))}
          </div>
        </SortableContext>
      </DndContext>

      {/* Connection Matrix */}
      {screens.length > 1 && (
        <div className="p-4 bg-white dark:bg-gray-800 rounded-lg border border-gray-200 dark:border-gray-700">
          <h4 className="text-sm font-medium text-gray-900 dark:text-white mb-3">Screen Connections</h4>
          <div className="overflow-x-auto">
            <table className="w-full text-sm">
              <thead>
                <tr className="text-left text-gray-500 dark:text-gray-400">
                  <th className="p-2 w-32">Screen</th>
                  {screens.map((s) => (
                    <th key={s.id} className="p-2 text-center max-w-[100px] truncate">
                      {s.name}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {screens.map((source) => (
                  <tr key={source.id} className="border-t border-gray-100 dark:border-gray-700">
                    <td className="p-2 font-medium text-gray-900 dark:text-white">{source.name}</td>
                    {screens.map((target) => (
                      <td key={target.id} className="p-2 text-center">
                        {source.id !== target.id ? (
                          <select
                            value={getConnectionDirection(source, target) ?? ''}
                            onChange={(e) => handlePositionChange(source.id, e.target.value as keyof ScreenPosition, e.target.value ? target.id : target.id)}
                            className="w-full px-2 py-1 text-xs bg-gray-50 dark:bg-gray-700 border border-gray-200 dark:border-gray-600 rounded text-gray-900 dark:text-white"
                          >
                            <option value="">—</option>
                            <option value="leftOf">← Left of</option>
                            <option value="rightOf">→ Right of</option>
                            <option value="above">↑ Above</option>
                            <option value="below">↓ Below</option>
                          </select>
                        ) : (
                          <span className="text-gray-300 dark:text-gray-600">—</span>
                        )}
                      </td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {/* Current Layout JSON (for debugging) */}
      <details className="p-4 bg-gray-50 dark:bg-gray-800/50 rounded-lg border border-gray-200 dark:border-gray-700">
        <summary className="text-sm font-medium text-gray-700 dark:text-gray-300 cursor-pointer">
          Layout JSON
        </summary>
        <pre className="mt-2 text-xs text-gray-600 dark:text-gray-400 overflow-auto max-h-64">
          {JSON.stringify({ screens, currentScreenId: selectedScreenId, version: layout?.version ?? 1 }, null, 2)}
        </pre>
      </details>
    </div>
  );
}

function getConnectionDirection(source: Screen, target: Screen): string | null {
  const pos = source.position;
  if (pos.leftOf === target.id) return 'leftOf';
  if (pos.rightOf === target.id) return 'rightOf';
  if (pos.above === target.id) return 'above';
  if (pos.below === target.id) return 'below';
  return null;
}

function getReverseDirection(dir: string): string {
  switch (dir) {
    case 'leftOf': return 'rightOf';
    case 'rightOf': return 'leftOf';
    case 'above': return 'below';
    case 'below': return 'above';
    default: return '';
  }
}