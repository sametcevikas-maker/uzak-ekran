/**
 * The remote computer's screens, on the "input" data channel (agent: DisplayMessages.cs).
 * The picture is always one of them; an agent older than this says nothing about them.
 */

/** Agent to panel: the screens, as JSON. */
export const DISPLAY_LIST = 0x32;
/** Panel to agent: the id of the screen to show. */
export const SELECT_DISPLAY = 0x33;

export interface RemoteDisplay {
  id: string;
  /** The monitor's own name, such as "DELL U2720Q"; may be empty. */
  name: string;
  /** Its place on the remote desktop, in pixels. Left of or above the main screen is negative. */
  x: number;
  y: number;
  width: number;
  height: number;
  primary: boolean;
  /** A laptop's own screen. */
  builtIn: boolean;
}

export interface DisplayList {
  /** The id of the screen in the picture. */
  shown: string;
  displays: RemoteDisplay[];
}

const isNumber = (value: unknown): value is number => typeof value === 'number' && Number.isFinite(value);

/** Reads what follows the DISPLAY_LIST byte. Null when it is not a list of screens. */
export function parseDisplayList(payload: Uint8Array): DisplayList | null {
  let list: unknown;
  try {
    list = JSON.parse(new TextDecoder().decode(payload));
  } catch {
    return null;
  }
  const { shown, displays } = (list ?? {}) as { shown?: unknown; displays?: unknown };
  if (!Array.isArray(displays)) return null;

  return {
    shown: typeof shown === 'string' ? shown : '',
    displays: displays.flatMap((display): RemoteDisplay[] => {
      const { id, name, x, y, width, height, primary, builtIn } = (display ?? {}) as Record<string, unknown>;
      if (typeof id !== 'string' || !id || !isNumber(x) || !isNumber(y)) return [];
      if (!isNumber(width) || !isNumber(height) || width <= 0 || height <= 0) return [];
      return [{ id, name: typeof name === 'string' ? name : '', x, y, width, height, primary: primary === true, builtIn: builtIn === true }];
    }),
  };
}

export function selectDisplayMessage(id: string): ArrayBuffer {
  const bytes = new TextEncoder().encode(id);
  const message = new Uint8Array(bytes.length + 1);
  message[0] = SELECT_DISPLAY;
  message.set(bytes, 1);
  return message.buffer;
}

/** What to call a screen beside its number. */
export function displayTitle(display: RemoteDisplay): string {
  if (display.builtIn) return 'Dizüstü ekranı';
  return display.name || 'Ekran';
}

/** Where each screen goes in a drawing of the remote desktop, in percent of the drawing. */
export function arrangeDisplays(displays: RemoteDisplay[]) {
  const left = Math.min(...displays.map((d) => d.x));
  const top = Math.min(...displays.map((d) => d.y));
  const width = Math.max(...displays.map((d) => d.x + d.width)) - left;
  const height = Math.max(...displays.map((d) => d.y + d.height)) - top;
  return {
    /** Width divided by height of the whole desktop. */
    aspect: width / height,
    boxes: displays.map((d) => ({
      id: d.id,
      left: ((d.x - left) / width) * 100,
      top: ((d.y - top) / height) * 100,
      width: (d.width / width) * 100,
      height: (d.height / height) * 100,
    })),
  };
}
