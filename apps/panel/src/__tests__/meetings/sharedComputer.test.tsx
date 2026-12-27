import '../signaling/textEncoding';
import { act, renderHook } from '@testing-library/react';
import { DataPacket_Kind, RoomEvent, type Room } from 'livekit-client';
import { useWebRTC } from '@/components/WebRTCProvider';
import { useComputerControl, useComputerShare } from '@/hooks/useSharedComputer';
import { CONTROL_TOPIC, encodeControl, INPUT_TOPIC, parseControl, type ControlMessage } from '@/lib/computerShare';
import { keyMessage } from '@/lib/remoteInput';
import type { Computer } from '@/types';

jest.mock('livekit-client', () => ({
  AudioPresets: {},
  DataPacket_Kind: { RELIABLE: 0, LOSSY: 1 },
  RoomEvent: { DataReceived: 'data', ParticipantDisconnected: 'left', Reconnected: 'back' },
  Track: { Source: { ScreenShare: 'screen_share', ScreenShareAudio: 'screen_share_audio' } },
}));
jest.mock('@/components/WebRTCProvider', () => ({ useWebRTC: jest.fn() }));
jest.mock('@/hooks/useOpenComputer', () => ({ useConnectComputer: () => async () => true }));

class FakeRoom {
  handlers = new Map<string, Set<(...args: unknown[]) => void>>();
  said: { message: ControlMessage | null; topic: string; to?: string }[] = [];
  localParticipant = {
    identity: 'me:1',
    publishData: async (data: Uint8Array, options: { topic: string; destinationIdentities?: string[] }) => {
      this.said.push({ message: parseControl(data), topic: options.topic, to: options.destinationIdentities?.[0] });
    },
  };
  on = (event: string, f: (...args: unknown[]) => void) => this.handlers.set(event, (this.handlers.get(event) ?? new Set()).add(f));
  off = (event: string, f: (...args: unknown[]) => void) => this.handlers.get(event)?.delete(f);
  fire = (event: string, ...args: unknown[]) => act(() => this.handlers.get(event)?.forEach((f) => f(...args)));
  tell = (from: string | undefined, message: ControlMessage) => this.fire(RoomEvent.DataReceived, encodeControl(message), from && { identity: from }, DataPacket_Kind.RELIABLE, CONTROL_TOPIC);
  input = (from: string | undefined, data: ArrayBuffer) => this.fire(RoomEvent.DataReceived, new Uint8Array(data), from && { identity: from }, DataPacket_Kind.RELIABLE, INPUT_TOPIC);
}

const key = (down: boolean) => keyMessage(down, { virtualKey: 65, scanCode: 0x1e, extended: false });
let room: FakeRoom;

beforeEach(() => {
  jest.useFakeTimers();
  room = new FakeRoom();
});
afterEach(() => jest.useRealTimers());

describe('sharing a computer in a meeting', () => {
  const sent: number[][] = [];
  const setInMeeting = jest.fn();
  const share = async () => {
    sent.length = 0;
    const input = { readyState: 'open', send: (data: ArrayBuffer) => sent.push(Array.from(new Uint8Array(data))) };
    (useWebRTC as jest.Mock).mockReturnValue({
      connections: new Map([['pc', { computerId: 'pc', status: 'connecting' }]]),
      peerConnections: new Map(),
      dataChannels: new Map([['pc', new Map([['input', input]])]]),
      sendInput: jest.fn(),
      setInMeeting,
    });
    const hook = renderHook(() => useComputerShare(room as unknown as Room));
    await act(() => hook.result.current.start({ id: 'pc', name: 'Ofis' } as Computer));
    return hook;
  };

  it('follows the one person who was allowed, and nobody else', async () => {
    const { result } = await share();
    room.tell('ayse:1', { type: 'ask' });
    room.input('ayse:1', key(true));
    expect(result.current.requests).toEqual(['ayse:1']);
    expect(sent).toEqual([]);

    act(() => result.current.give('ayse:1'));
    expect(result.current.requests).toEqual([]);
    expect(room.said[room.said.length - 1]).toMatchObject({ message: { type: 'state', controller: 'ayse:1' }, to: undefined });
    room.input('can:1', key(true));
    room.input(undefined, key(true));
    expect(sent).toEqual([]);
    room.input('ayse:1', key(true));
    expect(sent).toHaveLength(1);
  });

  it('lets go of the keys when it takes control back, or the person leaves', async () => {
    const { result } = await share();
    act(() => result.current.give('ayse:1'));
    room.input('ayse:1', key(true));
    act(() => result.current.give(null));
    expect(sent.map((m) => m[0])).toEqual([0x05, 0x06]);
    room.input('ayse:1', key(true));
    expect(sent).toHaveLength(2);

    act(() => result.current.give('ayse:1'));
    room.input('ayse:1', key(true));
    room.fire(RoomEvent.ParticipantDisconnected, { identity: 'ayse:1' });
    expect(sent.map((m) => m[0])).toEqual([0x05, 0x06, 0x05, 0x06]);
    expect(result.current.control.controller).toBeNull();
  });

  it('tells whoever comes in who uses it, and frees the computer at the end', async () => {
    const { result, unmount } = await share();
    act(() => result.current.give('ayse:1'));
    room.tell('can:1', { type: 'hello' });
    expect(room.said[room.said.length - 1]).toMatchObject({ message: { type: 'state', controller: 'ayse:1' }, to: 'can:1' });
    expect(setInMeeting).toHaveBeenLastCalledWith('pc', true);
    unmount();
    expect(setInMeeting).toHaveBeenLastCalledWith('pc', false);
  });
});

describe('using a computer somebody else shares', () => {
  it('asks, and believes only whoever shares it', () => {
    const { result } = renderHook(() => useComputerControl(room as unknown as Room, 'host:1'));
    act(() => result.current.ask());
    expect(room.said[room.said.length - 1]).toMatchObject({ message: { type: 'ask' }, to: 'host:1' });
    expect(result.current).toMatchObject({ asking: true, port: null });

    room.tell('ayse:1', { type: 'state', controller: 'me:1' });
    expect(result.current.port).toBeNull();
    room.tell('host:1', { type: 'refused' });
    expect(result.current).toMatchObject({ asking: false, refused: true, port: null });

    act(() => result.current.ask());
    room.tell('host:1', { type: 'state', controller: 'me:1' });
    expect(result.current).toMatchObject({ asking: false, refused: false });
    expect(result.current.port).not.toBeNull();
    room.tell('host:1', { type: 'state', controller: null });
    expect(result.current.port).toBeNull();
  });

  it('says hello until it hears back, and goodbye when it turns away', () => {
    const { result, rerender } = renderHook(({ owner }) => useComputerControl(room as unknown as Room, owner), { initialProps: { owner: 'host:1' } });
    act(() => jest.advanceTimersByTime(2500));
    const hellos = () => room.said.filter((s) => s.message?.type === 'hello').length;
    expect(hellos()).toBe(3);
    room.tell('host:1', { type: 'state', controller: 'me:1' });
    act(() => jest.advanceTimersByTime(5000));
    expect(hellos()).toBe(3);
    expect(result.current.port).not.toBeNull();
    rerender({ owner: '' });
    expect(room.said[room.said.length - 1]).toMatchObject({ message: { type: 'leave' }, to: 'host:1' });
    expect(result.current.port).toBeNull();
  });
});
