// Mapping from browser input events to the agent's input data channel protocol.

/** Where mouse and keyboard messages go. Positions are pixels of the picture that is shown here. */
export interface InputPort {
  /** False when nothing can be sent now. */
  send(data: ArrayBuffer): boolean;
  /** The pointer passes here; may be dropped in favor of a later position. */
  move(x: number, y: number): void;
  /** The pointer is here, ahead of a button that must land there. */
  moveNow(x: number, y: number): void;
}

/** Agent mouse buttons (UzakEkran.Agent.Core MouseButton). */
export const AgentMouseButton = { Left: 0, Right: 1, Middle: 2, XButton1: 3, XButton2: 4 } as const;

/**
 * Browser MouseEvent.button (0 left, 1 middle, 2 right, 3 back, 4 forward) to the
 * agent's button number, or null for a button the agent does not know.
 */
export function agentMouseButton(browserButton: number): number | null {
  switch (browserButton) {
    case 0:
      return AgentMouseButton.Left;
    case 1:
      return AgentMouseButton.Middle;
    case 2:
      return AgentMouseButton.Right;
    case 3:
      return AgentMouseButton.XButton1;
    case 4:
      return AgentMouseButton.XButton2;
    default:
      return null;
  }
}

/**
 * Whether the key needs the extended (E0) flag: the right-hand Ctrl/Alt and the
 * numeric keypad's Enter. The agent adds it itself for arrows, Insert, Delete, Home,
 * End, Page Up/Down and the other keys that only exist as extended keys.
 */
export function isExtendedKey(e: { location: number; key: string }): boolean {
  const DOM_KEY_LOCATION_RIGHT = 2;
  const DOM_KEY_LOCATION_NUMPAD = 3;
  return e.location === DOM_KEY_LOCATION_RIGHT || (e.location === DOM_KEY_LOCATION_NUMPAD && e.key === 'Enter');
}

/**
 * PC/AT (set 1) scan codes by KeyboardEvent.code, the physical key. Sending these
 * instead of keyCode makes the remote computer's own keyboard layout decide the
 * character, the way RDP does, so a Turkish Q keyboard types Turkish letters there too.
 * Extended keys (E0 prefix) carry the flag the agent needs for SendInput.
 */
const SCAN_CODES: Record<string, [number, boolean]> = {
  Escape: [0x01, false],
  Digit1: [0x02, false], Digit2: [0x03, false], Digit3: [0x04, false], Digit4: [0x05, false],
  Digit5: [0x06, false], Digit6: [0x07, false], Digit7: [0x08, false], Digit8: [0x09, false],
  Digit9: [0x0a, false], Digit0: [0x0b, false],
  Minus: [0x0c, false], Equal: [0x0d, false], Backspace: [0x0e, false], Tab: [0x0f, false],
  KeyQ: [0x10, false], KeyW: [0x11, false], KeyE: [0x12, false], KeyR: [0x13, false],
  KeyT: [0x14, false], KeyY: [0x15, false], KeyU: [0x16, false], KeyI: [0x17, false],
  KeyO: [0x18, false], KeyP: [0x19, false],
  BracketLeft: [0x1a, false], BracketRight: [0x1b, false], Enter: [0x1c, false],
  ControlLeft: [0x1d, false],
  KeyA: [0x1e, false], KeyS: [0x1f, false], KeyD: [0x20, false], KeyF: [0x21, false],
  KeyG: [0x22, false], KeyH: [0x23, false], KeyJ: [0x24, false], KeyK: [0x25, false],
  KeyL: [0x26, false],
  Semicolon: [0x27, false], Quote: [0x28, false], Backquote: [0x29, false],
  ShiftLeft: [0x2a, false], Backslash: [0x2b, false],
  KeyZ: [0x2c, false], KeyX: [0x2d, false], KeyC: [0x2e, false], KeyV: [0x2f, false],
  KeyB: [0x30, false], KeyN: [0x31, false], KeyM: [0x32, false],
  Comma: [0x33, false], Period: [0x34, false], Slash: [0x35, false], ShiftRight: [0x36, false],
  NumpadMultiply: [0x37, false], AltLeft: [0x38, false], Space: [0x39, false], CapsLock: [0x3a, false],
  F1: [0x3b, false], F2: [0x3c, false], F3: [0x3d, false], F4: [0x3e, false], F5: [0x3f, false],
  F6: [0x40, false], F7: [0x41, false], F8: [0x42, false], F9: [0x43, false], F10: [0x44, false],
  NumLock: [0x45, true], ScrollLock: [0x46, false],
  Numpad7: [0x47, false], Numpad8: [0x48, false], Numpad9: [0x49, false], NumpadSubtract: [0x4a, false],
  Numpad4: [0x4b, false], Numpad5: [0x4c, false], Numpad6: [0x4d, false], NumpadAdd: [0x4e, false],
  Numpad1: [0x4f, false], Numpad2: [0x50, false], Numpad3: [0x51, false],
  Numpad0: [0x52, false], NumpadDecimal: [0x53, false],
  // The extra key left of Z on ISO keyboards ("<" on Turkish Q).
  IntlBackslash: [0x56, false],
  F11: [0x57, false], F12: [0x58, false],
  NumpadEnter: [0x1c, true], ControlRight: [0x1d, true], NumpadDivide: [0x35, true],
  PrintScreen: [0x37, true], AltRight: [0x38, true],
  Home: [0x47, true], ArrowUp: [0x48, true], PageUp: [0x49, true],
  ArrowLeft: [0x4b, true], ArrowRight: [0x4d, true],
  End: [0x4f, true], ArrowDown: [0x50, true], PageDown: [0x51, true],
  Insert: [0x52, true], Delete: [0x53, true],
  MetaLeft: [0x5b, true], MetaRight: [0x5c, true], OSLeft: [0x5b, true], OSRight: [0x5c, true],
  ContextMenu: [0x5d, true],
  AudioVolumeMute: [0x20, true], AudioVolumeDown: [0x2e, true], AudioVolumeUp: [0x30, true],
  MediaPlayPause: [0x22, true], MediaStop: [0x24, true],
  MediaTrackNext: [0x19, true], MediaTrackPrevious: [0x10, true],
};

/** A key as the agent's KeyDown/KeyUp messages carry it. */
export interface AgentKey {
  virtualKey: number;
  /** 0 lets the agent derive it from virtualKey with its own layout. */
  scanCode: number;
  extended: boolean;
}

/**
 * The agent key for a keyboard event: the physical key's scan code when it is known,
 * otherwise the virtual key alone (Pause, F13-F24 and other rare keys).
 */
export function agentKey(e: { code: string; keyCode: number; location: number; key: string }): AgentKey {
  const known = SCAN_CODES[e.code];
  if (known) {
    return { virtualKey: e.keyCode || 0, scanCode: known[0], extended: known[1] };
  }
  return { virtualKey: e.keyCode || 0, scanCode: 0, extended: isExtendedKey(e) };
}

/** The KeyDown (0x05) or KeyUp (0x06) message for the input data channel. */
export function keyMessage(down: boolean, key: AgentKey): ArrayBuffer {
  const data = new ArrayBuffer(6);
  const view = new DataView(data);
  view.setUint8(0, down ? 0x05 : 0x06);
  view.setUint16(1, key.virtualKey, true);
  view.setUint16(3, key.scanCode, true);
  view.setUint8(5, key.extended ? 1 : 0);
  return data;
}

/**
 * Where the picture is inside a video element that scales it with
 * object-fit: contain, leaving black bars on two sides.
 */
export function videoContentRect(
  element: { left: number; top: number; width: number; height: number },
  videoWidth: number,
  videoHeight: number,
): { left: number; top: number; width: number; height: number } {
  if (videoWidth <= 0 || videoHeight <= 0 || element.width <= 0 || element.height <= 0) {
    return { left: element.left, top: element.top, width: element.width, height: element.height };
  }
  // Fill the limiting side exactly, so that its edges are not lost to rounding.
  const fitsWidth = element.width * videoHeight <= element.height * videoWidth;
  const width = fitsWidth ? element.width : (videoWidth * element.height) / videoHeight;
  const height = fitsWidth ? (videoHeight * element.width) / videoWidth : element.height;
  return {
    left: element.left + (element.width - width) / 2,
    top: element.top + (element.height - height) / 2,
    width,
    height,
  };
}

/**
 * A pointer position in video pixels (what the agent expects), or null when the
 * pointer is outside the picture, over a black bar. Positions on the picture's edge
 * are clamped to its last pixel.
 */
export function pointerToVideo(
  clientX: number,
  clientY: number,
  element: { left: number; top: number; width: number; height: number },
  videoWidth: number,
  videoHeight: number,
): { x: number; y: number } | null {
  if (videoWidth <= 0 || videoHeight <= 0) return null;
  const content = videoContentRect(element, videoWidth, videoHeight);
  if (content.width <= 0 || content.height <= 0) return null;
  const rx = (clientX - content.left) / content.width;
  const ry = (clientY - content.top) / content.height;
  // Half a CSS pixel of slack for fractional layout at the picture's edges.
  const slackX = 0.5 / content.width;
  const slackY = 0.5 / content.height;
  if (rx < -slackX || ry < -slackY || rx > 1 + slackX || ry > 1 + slackY) return null;
  const clamp = (v: number, max: number) => Math.max(0, Math.min(max, v));
  return {
    x: clamp(Math.floor(rx * videoWidth), videoWidth - 1),
    y: clamp(Math.floor(ry * videoHeight), videoHeight - 1),
  };
}
