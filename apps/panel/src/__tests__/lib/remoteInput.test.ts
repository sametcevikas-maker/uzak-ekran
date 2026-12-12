import { agentKey, agentMouseButton, isExtendedKey, keyMessage, pointerToVideo, videoContentRect, AgentMouseButton } from '@/lib/remoteInput';

describe('agentMouseButton', () => {
  it('maps browser buttons to agent buttons', () => {
    expect(agentMouseButton(0)).toBe(AgentMouseButton.Left);
    // The browser numbers the middle button 1 and the right button 2; the agent the other way round.
    expect(agentMouseButton(1)).toBe(AgentMouseButton.Middle);
    expect(agentMouseButton(2)).toBe(AgentMouseButton.Right);
    expect(agentMouseButton(3)).toBe(AgentMouseButton.XButton1);
    expect(agentMouseButton(4)).toBe(AgentMouseButton.XButton2);
  });

  it('ignores unknown buttons', () => {
    expect(agentMouseButton(5)).toBeNull();
    expect(agentMouseButton(-1)).toBeNull();
  });
});

describe('isExtendedKey', () => {
  it('marks right-hand modifiers and keypad Enter', () => {
    expect(isExtendedKey({ location: 2, key: 'Control' })).toBe(true);
    expect(isExtendedKey({ location: 2, key: 'Alt' })).toBe(true);
    expect(isExtendedKey({ location: 3, key: 'Enter' })).toBe(true);
  });

  it('leaves other keys alone', () => {
    expect(isExtendedKey({ location: 1, key: 'Control' })).toBe(false);
    expect(isExtendedKey({ location: 0, key: 'Enter' })).toBe(false);
    expect(isExtendedKey({ location: 3, key: '5' })).toBe(false);
  });
});

describe('agentKey', () => {
  const key = (code: string, keyCode: number, location = 0, k = '') => agentKey({ code, keyCode, location, key: k });

  it('sends the physical key scan code', () => {
    expect(key('KeyQ', 81)).toEqual({ virtualKey: 81, scanCode: 0x10, extended: false });
    expect(key('Semicolon', 186)).toEqual({ virtualKey: 186, scanCode: 0x27, extended: false });
    // The key left of Z on ISO keyboards ("<" on Turkish Q).
    expect(key('IntlBackslash', 226)).toEqual({ virtualKey: 226, scanCode: 0x56, extended: false });
  });

  it('marks E0 keys extended', () => {
    expect(key('ArrowLeft', 37)).toEqual({ virtualKey: 37, scanCode: 0x4b, extended: true });
    expect(key('AltRight', 18, 2, 'AltGraph')).toEqual({ virtualKey: 18, scanCode: 0x38, extended: true });
    expect(key('NumpadEnter', 13, 3, 'Enter')).toEqual({ virtualKey: 13, scanCode: 0x1c, extended: true });
    expect(key('MetaLeft', 91, 1, 'Meta')).toEqual({ virtualKey: 91, scanCode: 0x5b, extended: true });
    expect(key('Enter', 13)).toEqual({ virtualKey: 13, scanCode: 0x1c, extended: false });
  });

  it('falls back to the virtual key for unknown codes', () => {
    expect(key('Pause', 19)).toEqual({ virtualKey: 19, scanCode: 0, extended: false });
    expect(key('', 0)).toEqual({ virtualKey: 0, scanCode: 0, extended: false });
  });
});

describe('keyMessage', () => {
  it('encodes the agent KeyDown/KeyUp layout', () => {
    const view = new DataView(keyMessage(true, { virtualKey: 0x41, scanCode: 0x1e, extended: false }));
    expect(view.byteLength).toBe(6);
    expect(view.getUint8(0)).toBe(0x05);
    expect(view.getUint16(1, true)).toBe(0x41);
    expect(view.getUint16(3, true)).toBe(0x1e);
    expect(view.getUint8(5)).toBe(0);
    const up = new DataView(keyMessage(false, { virtualKey: 0x25, scanCode: 0x4b, extended: true }));
    expect(up.getUint8(0)).toBe(0x06);
    expect(up.getUint8(5)).toBe(1);
  });
});

describe('pointerToVideo', () => {
  // A 1920x1080 picture in a 1000x800 element at (100, 50): scaled to 1000x562.5,
  // with 118.75 px bars above and below.
  const element = { left: 100, top: 50, width: 1000, height: 800 };

  it('maps onto the letterboxed picture', () => {
    expect(videoContentRect(element, 1920, 1080)).toEqual({ left: 100, top: 168.75, width: 1000, height: 562.5 });
    expect(pointerToVideo(100, 168.75, element, 1920, 1080)).toEqual({ x: 0, y: 0 });
    expect(pointerToVideo(600, 450, element, 1920, 1080)).toEqual({ x: 960, y: 540 });
    expect(pointerToVideo(1100, 731.25, element, 1920, 1080)).toEqual({ x: 1919, y: 1079 });
  });

  it('handles pillarboxing too', () => {
    const wide = { left: 0, top: 0, width: 2000, height: 540 };
    expect(videoContentRect(wide, 1920, 1080)).toEqual({ left: 520, top: 0, width: 960, height: 540 });
    expect(pointerToVideo(520 + 480, 270, wide, 1920, 1080)).toEqual({ x: 960, y: 540 });
  });

  it('ignores the black bars and an unknown video size', () => {
    expect(pointerToVideo(600, 100, element, 1920, 1080)).toBeNull();
    expect(pointerToVideo(600, 760, element, 1920, 1080)).toBeNull();
    expect(pointerToVideo(600, 450, element, 0, 0)).toBeNull();
  });
});
