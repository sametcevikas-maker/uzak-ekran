import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import '@testing-library/jest-dom';
import { jest } from '@jest/globals';
import { KvmView } from '@/components/KvmView';
import { toComputer } from '@/lib/computers';
import type { Kvm, KvmPlace } from '@/lib/kvm';
import { useAppStore } from '@/store';
import { signedIn } from '../chat/rows';

const FULL_HD = [{ x: 0, y: 0, width: 1920, height: 1080, primary: true }];

let kvm: Kvm;
let saved: { on: boolean; places: KvmPlace[] }[];
let refuse: { status: number; code: string } | null;

const computer = (id: string, online = true) => toComputer({ id, name: id.toUpperCase(), hostname: id, os: 'windows', online });
const agent = (id: string, extra: Partial<Kvm['computers'][number]> = {}) => ({ id, ready: true, paused: false, linked: [], screens: FULL_HD, ...extra });

beforeEach(() => {
  kvm = { on: false, places: [], computers: [agent('ev'), agent('ofis'), agent('dell')] };
  saved = [];
  refuse = null;
  useAppStore.setState({ auth: signedIn(), computers: [computer('ev'), computer('ofis'), computer('dell', false)] });
  global.fetch = jest.fn(async (_: RequestInfo | URL, init?: RequestInit) => {
    if (init?.method === 'PUT') {
      if (refuse) return { ok: false, status: refuse.status, json: async () => ({ code: refuse!.code }) } as Response;
      const body = JSON.parse(String(init.body)) as { on: boolean; places: KvmPlace[] };
      saved.push(body);
      kvm = { ...kvm, ...body };
    }
    return { ok: true, status: 200, json: async () => JSON.parse(JSON.stringify(kvm)) } as Response;
  }) as typeof fetch;
  // jsdom has neither.
  HTMLElement.prototype.setPointerCapture = () => {};
  class FakePointerEvent extends MouseEvent {
    pointerId: number;
    constructor(type: string, init: PointerEventInit = {}) {
      super(type, init);
      this.pointerId = init.pointerId ?? 0;
    }
  }
  (window as unknown as { PointerEvent: unknown }).PointerEvent = FakePointerEvent;
});

/** EV on the left of OFIS, switched on. */
function sideBySide() {
  kvm.on = true;
  kvm.places = [{ id: 'ev', x: 0, y: 0, right: 'ofis' }, { id: 'ofis', x: 1920, y: 0, left: 'ev' }];
}

const box = (name: string) => screen.getByRole('button', { name: new RegExp(`^${name}: sürükleyin`) });

it('puts the chosen computers side by side and switches the crossing on with the second', async () => {
  render(<KvmView />);
  fireEvent.click(await screen.findByRole('button', { name: 'EV' }));
  await waitFor(() => expect(saved).toHaveLength(1));
  expect(saved[0]).toEqual({ on: false, places: [{ id: 'ev', x: 0, y: 0 }] });
  await waitFor(() => expect(screen.getByRole('button', { name: 'OFIS' })).toBeEnabled());
  fireEvent.click(screen.getByRole('button', { name: 'OFIS' }));
  await waitFor(() => expect(saved).toHaveLength(2));
  expect(saved[1]).toEqual({ on: true, places: [{ id: 'ev', x: 0, y: 0, right: 'ofis' }, { id: 'ofis', x: 1920, y: 0, left: 'ev' }] });
  expect(screen.getByRole('switch')).toBeChecked();
});

it('says what keeps the mouse from each computer', async () => {
  sideBySide();
  kvm.places[1].right = 'dell';
  kvm.places.push({ id: 'dell', x: 3840, y: 0, left: 'ofis' });
  kvm.computers = [agent('ev', { linked: ['ofis'] }), agent('ofis', { paused: true }), agent('dell', { ready: false })];
  const { rerender } = render(<KvmView key="1" />);
  expect(await screen.findByText('Hazır')).toBeInTheDocument();
  expect(screen.getByText(/durduruldu/)).toBeInTheDocument();
  expect(screen.getByText('Kapalı ya da çevrimdışı')).toBeInTheDocument();

  kvm.computers = [agent('ev'), agent('ofis', { linked: ['ev'] }), agent('dell', { ready: false })];
  act(() => useAppStore.setState({ computers: [computer('ev'), computer('ofis'), computer('dell')] }));
  rerender(<KvmView key="2" />);
  expect(await screen.findByText(/^OFIS aranıyor/)).toBeInTheDocument();
  expect(screen.getByText(/program eski/)).toBeInTheDocument();
  expect(screen.getByText('Hazır')).toBeInTheDocument();

  kvm.on = false;
  rerender(<KvmView key="3" />);
  expect(await screen.findAllByText('Geçiş kapalı')).toHaveLength(2);
});

it('moves a computer with the mouse and with the arrow keys', async () => {
  sideBySide();
  render(<KvmView />);
  const ofis = await screen.findByRole('button', { name: /^OFIS: sürükleyin/ });
  fireEvent.pointerDown(ofis, { button: 0, pointerId: 1, clientX: 300, clientY: 100 });
  fireEvent.pointerMove(ofis, { pointerId: 1, clientX: 100, clientY: 260 });
  fireEvent.pointerUp(ofis, { pointerId: 1, clientX: 100, clientY: 260 });
  await waitFor(() => expect(saved).toHaveLength(1));
  expect(saved[0].places[0]).toMatchObject({ id: 'ev', down: 'ofis' });

  fireEvent.keyDown(box('OFIS'), { key: 'ArrowLeft' });
  await waitFor(() => expect(saved).toHaveLength(2));
  expect(saved[1].places).toEqual([{ id: 'ev', x: 1920, y: 0, left: 'ofis' }, { id: 'ofis', x: 0, y: 0, right: 'ev' }]);

  // A click is not a move.
  fireEvent.pointerDown(ofis, { button: 0, pointerId: 1, clientX: 300, clientY: 100 });
  fireEvent.pointerUp(ofis, { pointerId: 1, clientX: 300, clientY: 100 });
  expect(saved).toHaveLength(2);
});

it('shows all monitors of a computer and counts them for where the next one stands', async () => {
  kvm.computers[0].screens = [{ x: 0, y: 0, width: 1920, height: 1080, primary: true }, { x: -2560, y: -200, width: 2560, height: 1440 }];
  sideBySide();
  kvm.places.pop();
  kvm.places[0] = { id: 'ev', x: 0, y: 0 };
  render(<KvmView />);
  await screen.findByText('Yanına bir bilgisayar daha ekleyin');
  expect(box('EV').querySelectorAll('.border-2')).toHaveLength(2);
  fireEvent.click(screen.getByRole('button', { name: 'OFIS' }));
  await waitFor(() => expect(saved).toHaveLength(1));
  expect(saved[0].places[1]).toEqual({ id: 'ofis', x: 4480, y: 0, left: 'ev' });
});

it('switches off and takes a computer away', async () => {
  sideBySide();
  render(<KvmView />);
  fireEvent.click(await screen.findByRole('switch'));
  await waitFor(() => expect(saved).toHaveLength(1));
  expect(saved[0].on).toBe(false);
  expect(saved[0].places).toHaveLength(2);
  fireEvent.click(screen.getByRole('button', { name: 'EV masadan çıksın' }));
  await waitFor(() => expect(saved).toHaveLength(2));
  expect(saved[1].places).toEqual([{ id: 'ofis', x: 0, y: 0 }]);
});

it('goes back to how it was when the server refuses', async () => {
  sideBySide();
  refuse = { status: 400, code: 'other_company' };
  render(<KvmView />);
  await screen.findByRole('switch');
  fireEvent.click(screen.getByRole('button', { name: 'DELL' }));
  expect(await screen.findByText('Yalnız aynı firmanın bilgisayarları yan yana konabilir.')).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /^DELL: sürükleyin/ })).not.toBeInTheDocument();
});

it('tells an account with one computer that it needs another', async () => {
  kvm.computers = [agent('ev')];
  render(<KvmView />);
  expect(await screen.findByText(/en az iki bilgisayar gerekir/)).toBeInTheDocument();
});
