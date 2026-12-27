'use client';

import { useCallback, useEffect, useRef, type KeyboardEvent, type MouseEvent as ReactMouseEvent, type RefObject, type WheelEvent } from 'react';
import type { PointerOutput } from '@/hooks/useTouchControl';
import { agentKey, agentMouseButton, keyMessage, pointerToVideo, type AgentKey, type InputPort } from '@/lib/remoteInput';

interface RemoteInputOptions {
  videoRef: RefObject<HTMLVideoElement>;
  /**
   * Null while this person only watches: the picture then takes no mouse and no keys. The same
   * object for as long as it is the same computer: what is held is let go when it changes.
   */
  port: InputPort | null;
  /** A click or a key press: the browser allows starting sound now. */
  onUse?: () => void;
}

/** The mouse and keyboard on a remote computer's picture. */
export function useRemoteInput({ videoRef, port, onUse }: RemoteInputOptions) {
  // Keys and buttons pressed on the remote computer, so that they can be released when
  // the browser stops seeing them: otherwise a Windows key that opens the local Start
  // menu, or Alt+Tab, leaves the key held down over there and every later key press
  // becomes a shortcut.
  const heldKeys = useRef(new Map<string, AgentKey>());
  const heldButtons = useRef(new Set<number>());

  const send = (data: ArrayBuffer) => port?.send(data) ?? false;

  const pressButton = (button: number) => {
    // MouseDown = 0x02; agent buttons: 0=left, 1=right, 2=middle
    if (send(new Uint8Array([0x02, button]).buffer)) heldButtons.current.add(button);
  };
  const releaseButton = (button: number) => {
    heldButtons.current.delete(button);
    send(new Uint8Array([0x03, button]).buffer); // MouseUp = 0x03
  };
  /** Agent expects pixels (about 100 per wheel notch). */
  const wheel = (deltaX: number, deltaY: number) => {
    const data = new ArrayBuffer(9);
    const view = new DataView(data);
    view.setUint8(0, 4); // MouseWheel = 0x04
    view.setInt32(1, Math.round(deltaX), true);
    view.setInt32(5, Math.round(deltaY), true);
    send(data);
  };

  const release = useCallback(() => {
    heldKeys.current.forEach((key) => port?.send(keyMessage(false, key)));
    heldKeys.current.clear();
    heldButtons.current.forEach((button) => port?.send(new Uint8Array([0x03, button]).buffer));
    heldButtons.current.clear();
  }, [port]);

  useEffect(() => {
    // A button released outside the video (dragging out of it) still has to come up there.
    const onWindowMouseUp = (e: MouseEvent) => {
      if (e.target === videoRef.current) return;
      const button = agentMouseButton(e.button);
      if (button === null || !heldButtons.current.delete(button)) return;
      port?.send(new Uint8Array([0x03, button]).buffer);
    };
    window.addEventListener('mouseup', onWindowMouseUp);
    window.addEventListener('blur', release);
    return () => {
      window.removeEventListener('mouseup', onWindowMouseUp);
      window.removeEventListener('blur', release);
      release();
    };
  }, [port, release, videoRef]);

  const pointerOnPicture = (e: ReactMouseEvent) => {
    const video = videoRef.current;
    // The video is letterboxed (object-fit: contain): map onto the picture, not the element.
    return video && pointerToVideo(e.clientX, e.clientY, video.getBoundingClientRect(), video.videoWidth, video.videoHeight);
  };
  /** The position right now, on the reliable channel, ahead of a press or release. */
  const movePointerNow = (e: ReactMouseEvent) => {
    const point = pointerOnPicture(e);
    if (point) port?.moveNow(point.x, point.y);
  };

  /** What the video element listens to. */
  const handlers = port
    ? {
        onMouseMove: (e: ReactMouseEvent) => {
          const point = pointerOnPicture(e);
          if (point) port.move(point.x, point.y);
        },
        onMouseDown: (e: ReactMouseEvent) => {
          // Keyboard events only reach the video while it has focus.
          videoRef.current?.focus();
          onUse?.();
          const button = agentMouseButton(e.button);
          if (button === null) return;
          // Press where the pointer is, even if no move was sent since it entered the picture.
          movePointerNow(e);
          pressButton(button);
        },
        onMouseUp: (e: ReactMouseEvent) => {
          const button = agentMouseButton(e.button);
          if (button === null) return;
          // Release where the pointer is: a drag ends at the last position, not an older one.
          movePointerNow(e);
          releaseButton(button);
        },
        onWheel: (e: WheelEvent) => {
          // Firefox may report lines or pages instead of pixels.
          const scale = e.deltaMode === 1 ? 33 : e.deltaMode === 2 ? 800 : 1;
          wheel(e.deltaX * scale, e.deltaY * scale);
        },
        onContextMenu: (e: ReactMouseEvent) => e.preventDefault(),
        onKeyDown: (e: KeyboardEvent) => {
          // Keys go to the remote computer, not to the browser (Tab, Backspace, Space, F5...).
          e.preventDefault();
          onUse?.();
          const key = agentKey(e);
          if (send(keyMessage(true, key))) heldKeys.current.set(e.code || `vk${key.virtualKey}`, key);
        },
        onKeyUp: (e: KeyboardEvent) => {
          e.preventDefault();
          const id = e.code || `vk${e.keyCode}`;
          // Release what was pressed, even if the layout changed in between.
          const key = heldKeys.current.get(id) ?? agentKey(e);
          heldKeys.current.delete(id);
          send(keyMessage(false, key));
        },
        onBlur: release,
      }
    : {};

  /** The same for fingers (useTouchControl). */
  const output: PointerOutput = {
    move: (x, y) => port?.move(x, y),
    moveNow: (x, y) => port?.moveNow(x, y),
    button: (down, button) => (down ? pressButton(button) : releaseButton(button)),
    wheel: (deltaY) => wheel(0, deltaY),
  };

  return { handlers, output, release };
}
