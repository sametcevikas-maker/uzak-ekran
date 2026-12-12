// Mapping from browser input events to the agent's input data channel protocol.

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
