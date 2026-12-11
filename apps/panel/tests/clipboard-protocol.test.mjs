// Run: npm run test:clipboard  (Node 22.7+, uses --experimental-transform-types)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  CLIPBOARD_CHUNK,
  CLIPBOARD_SYNC,
  ChunkAssembler,
  ClipboardLoopGuard,
  MIME,
  bytesToDataUrl,
  dataUrlToBytes,
  decodeEnvelope,
  encodeEnvelope,
  frameEnvelope,
  getText,
} from '../src/lib/clipboard/protocol.ts';

const enc = new TextEncoder();

// Same envelope and expected bytes as the agent's ClipboardInteropTests: both
// implementations must produce exactly this payload.
export const FIXTURE_ENVELOPE = {
  origin: 'o1',
  seq: 3,
  secret: false,
  formats: [
    { mime: 'text/plain', data: enc.encode('Şu ğ') },
    { mime: 'image/png', data: new Uint8Array([1, 2, 3]) },
  ],
};
export const FIXTURE_HEX =
  '000000757b2276223a312c226f726967696e223a226f31222c22736571223a332c22736563726574223a66616c73652c22666f726d617473223a5b7b226d696d65223a22746578742f706c61696e222c2273697a65223a367d2c7b226d696d65223a22696d6167652f706e67222c2273697a65223a337d5d7dc59e7520c49f010203';

const hex = (b) => Buffer.from(b).toString('hex');

test('encode matches the shared fixture', () => {
  assert.equal(hex(encodeEnvelope(FIXTURE_ENVELOPE)), FIXTURE_HEX);
});

test('decode round-trips', () => {
  const e = decodeEnvelope(Buffer.from(FIXTURE_HEX, 'hex'));
  assert.ok(e);
  assert.equal(e.origin, 'o1');
  assert.equal(e.seq, 3);
  assert.equal(getText(e, MIME.text), 'Şu ğ');
  assert.deepEqual(Array.from(e.formats[1].data), [1, 2, 3]);
});

test('decode rejects truncated, trailing and oversized payloads', () => {
  const p = encodeEnvelope(FIXTURE_ENVELOPE);
  assert.equal(decodeEnvelope(p.subarray(0, p.length - 1)), null);
  assert.equal(decodeEnvelope(new Uint8Array([...p, 0])), null);
  assert.equal(decodeEnvelope(p, p.length - 1), null);
  assert.equal(decodeEnvelope(new Uint8Array([0, 0, 0, 9, 1])), null);
});

test('small payload is one sync message; large is chunked and reassembles', () => {
  const small = encodeEnvelope(FIXTURE_ENVELOPE);
  const one = frameEnvelope(small, 16384, 1);
  assert.equal(one.length, 1);
  assert.equal(one[0][0], CLIPBOARD_SYNC);

  const big = new Uint8Array(100_000).map((_, i) => i % 251);
  const frames = frameEnvelope(big, 16384, 7);
  assert.ok(frames.length > 1);
  for (const f of frames) {
    assert.equal(f[0], CLIPBOARD_CHUNK);
    assert.ok(f.length <= 16384);
  }
  const asm = new ChunkAssembler(1_000_000);
  let out = null;
  for (const f of [...frames].reverse()) out = asm.add(f.subarray(1));
  assert.deepEqual(out, big);
});

test('assembler drops transfers over the limit', () => {
  const asm = new ChunkAssembler(1000);
  for (const f of frameEnvelope(new Uint8Array(5000), 512, 1)) assert.equal(asm.add(f.subarray(1)), null);
});

test('loop guard drops own origin and stale sequences', () => {
  const g = new ClipboardLoopGuard('me');
  const env = (origin, seq) => ({ origin, seq, secret: false, formats: [] });
  assert.equal(g.acceptRemote(env('me', 1)), false);
  assert.equal(g.acceptRemote(env('agent', 2)), true);
  assert.equal(g.acceptRemote(env('agent', 2)), false);
  assert.equal(g.acceptRemote(env('agent', 1)), false);
  assert.equal(g.acceptRemote(env('agent', 3)), true);
  assert.ok(g.nextSeq() < g.nextSeq());
});

test('data URL helpers round-trip large binaries', () => {
  const bytes = new Uint8Array(200_000).map((_, i) => (i * 7) & 0xff);
  const url = bytesToDataUrl(bytes, MIME.png);
  assert.ok(url.startsWith('data:image/png;base64,'));
  assert.deepEqual(dataUrlToBytes(url), bytes);
});
