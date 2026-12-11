// Run: npm run test:filetransfer  (Node 22.7+, uses --experimental-transform-types)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createHash, randomBytes } from 'node:crypto';
import { Sha256, toHex } from '../src/lib/filetransfer/sha256.ts';
import {
  FileMsg,
  FileStatus,
  decodeFileMessage,
  encodeFileMessage,
  isFileProtocolMessage,
} from '../src/lib/filetransfer/protocol.ts';
import { FileTransferEngine, bytesSource } from '../src/lib/filetransfer/engine.ts';

const hex = (b) => Buffer.from(b).toString('hex');
const ID = '00112233445566778899aabbccddeeff';

// Same messages and bytes as the agent's FileTransferProtocolTests: both
// implementations must produce exactly these payloads.
export const FIXTURES = [
  [{ type: FileMsg.Offer, id: ID, size: 5_000_000_000, name: 'Şu.txt' }, '4000112233445566778899aabbccddeeff000000012a05f2000007c59e752e747874'],
  [{ type: FileMsg.Accept, id: ID, offset: 65536 }, '4100112233445566778899aabbccddeeff0000000000010000'],
  [{ type: FileMsg.Chunk, id: ID, offset: 16, data: new Uint8Array([1, 2, 3]) }, '4200112233445566778899aabbccddeeff0000000000000010010203'],
  [{ type: FileMsg.Ack, id: ID, received: 19 }, '4300112233445566778899aabbccddeeff0000000000000013'],
  [{ type: FileMsg.Result, id: ID, status: FileStatus.NotFound, message: 'yok' }, '4500112233445566778899aabbccddeeff050003796f6b'],
  [{ type: FileMsg.Cancel, id: ID }, '4600112233445566778899aabbccddeeff'],
  [{ type: FileMsg.Download, id: ID, path: 'C:\\a.txt' }, '4900112233445566778899aabbccddeeff0008433a5c612e747874'],
  [{ type: FileMsg.List, id: ID, path: '' }, '4a00112233445566778899aabbccddeeff0000'],
];

test('encode matches the shared fixtures and decode round-trips', () => {
  for (const [msg, expected] of FIXTURES) {
    const bytes = encodeFileMessage(msg);
    assert.equal(hex(bytes), expected, `type 0x${msg.type.toString(16)}`);
    const back = decodeFileMessage(bytes);
    assert.deepEqual({ ...back, data: back.data && [...back.data] }, { ...msg, data: msg.data && [...msg.data] });
  }
});

test('complete carries 32 hash bytes', () => {
  const sha = new Uint8Array(32).fill(7);
  const m = decodeFileMessage(encodeFileMessage({ type: FileMsg.Complete, id: ID, sha256: sha }));
  assert.deepEqual([...m.sha256], [...sha]);
});

test('listing JSON matches the agent field names', () => {
  // The agent serializes DirectoryListing with camelCase names.
  const json = '{"path":"C:\\\\","parent":"","entries":[{"name":"a","path":"C:\\\\a","dir":true,"size":0,"modified":1}],"error":null}';
  const bytes = new Uint8Array([FileMsg.Listing, ...Buffer.from(ID, 'hex'), ...Buffer.from(json)]);
  const m = decodeFileMessage(bytes);
  assert.equal(m.listing.entries[0].path, 'C:\\a');
  assert.equal(m.listing.entries[0].dir, true);
});

test('malformed messages are ignored', () => {
  assert.equal(decodeFileMessage(new Uint8Array([0x40, 1, 2])), null);
  assert.equal(decodeFileMessage(new Uint8Array([0x45, ...Buffer.from(ID, 'hex'), 99, 0, 0])), null);
  assert.equal(decodeFileMessage(new Uint8Array([0x10, ...Buffer.from(ID, 'hex')])), null);
  assert.equal(isFileProtocolMessage(0x10), false);
  assert.equal(isFileProtocolMessage(0x42), true);
});

test('sha256 matches node:crypto across chunk boundaries', () => {
  for (const size of [0, 1, 55, 56, 63, 64, 65, 1000, 100_000]) {
    const data = randomBytes(size);
    const h = new Sha256();
    for (let i = 0; i < size; i += 37) h.update(data.subarray(i, i + 37));
    assert.equal(toHex(h.digest()), createHash('sha256').update(data).digest('hex'), `size ${size}`);
  }
});

/**
 * A minimal agent written against the protocol only: saves uploads in memory,
 * serves downloads from a map. Exercises the engine end to end.
 */
function fakeAgent(files = new Map()) {
  const saved = new Map();
  const incoming = new Map();
  let toPanel = () => {};
  const send = (m) => toPanel(encodeFileMessage(m));
  const agent = {
    saved,
    connect(fn) { toPanel = fn; },
    dropChunks: false,
    receive(bytes) {
      const m = decodeFileMessage(bytes);
      switch (m.type) {
        case FileMsg.Offer: {
          const st = incoming.get(m.id) ?? { name: m.name, size: m.size, parts: [], received: 0 };
          incoming.set(m.id, st);
          send({ type: FileMsg.Accept, id: m.id, offset: st.received });
          break;
        }
        case FileMsg.Chunk: {
          const st = incoming.get(m.id);
          if (agent.dropChunks || m.offset !== st.received) return;
          st.parts.push(Buffer.from(m.data));
          st.received += m.data.length;
          send({ type: FileMsg.Ack, id: m.id, received: st.received });
          break;
        }
        case FileMsg.Complete: {
          const st = incoming.get(m.id);
          const all = Buffer.concat(st.parts);
          const ok = createHash('sha256').update(all).digest('hex') === hex(m.sha256);
          if (ok) saved.set(st.name, all);
          send({ type: FileMsg.Result, id: m.id, status: ok ? FileStatus.Ok : FileStatus.ChecksumMismatch, message: ok ? `D:\\in\\${st.name}` : '' });
          break;
        }
        case FileMsg.Download: {
          const data = files.get(m.path);
          if (!data) { send({ type: FileMsg.Result, id: m.id, status: FileStatus.NotFound, message: '' }); return; }
          agent.outgoing = { id: m.id, data };
          send({ type: FileMsg.Offer, id: m.id, size: data.length, name: m.path.split('\\').pop() });
          break;
        }
        case FileMsg.Accept: {
          const { data } = agent.outgoing;
          for (let o = m.offset; o < data.length; o += 1000) {
            send({ type: FileMsg.Chunk, id: m.id, offset: o, data: data.subarray(o, o + 1000) });
          }
          send({ type: FileMsg.Complete, id: m.id, sha256: createHash('sha256').update(data).digest() });
          break;
        }
        case FileMsg.List:
          send({ type: FileMsg.Listing, id: m.id, listing: { path: m.path, parent: null, entries: [], error: m.path === 'X:' ? 'Erişim yok' : null } });
          break;
      }
    },
  };
  return agent;
}

function wire(agent, options = {}) {
  const updates = [];
  const downloaded = [];
  const engine = new FileTransferEngine(
    {
      send: (b) => queueMicrotask(() => agent.receive(b)),
      onUpdate: (i) => updates.push(i),
      onDownloaded: (i, blob) => downloaded.push({ i, blob }),
    },
    { chunkSize: 1000, windowBytes: 4000, ackEvery: 2000, ...options },
  );
  agent.connect((b) => queueMicrotask(() => engine.handle(b)));
  return { engine, updates, downloaded };
}

const settle = () => new Promise((r) => setTimeout(r, 20));

test('upload streams the whole file within the window and completes', async () => {
  const agent = fakeAgent();
  const { engine, updates } = wire(agent);
  const data = randomBytes(10_500);
  const id = engine.upload(bytesSource('a.bin', data));
  await settle();
  const last = updates.filter((u) => u.id === id).at(-1);
  assert.equal(last.status, 'completed');
  assert.equal(last.savedAs, 'D:\\in\\a.bin');
  assert.deepEqual(agent.saved.get('a.bin'), data);
});

test('upload resumes after a reconnect from the bytes the agent has', async () => {
  const agent = fakeAgent();
  const { engine, updates } = wire(agent);
  const data = randomBytes(9_000);
  agent.dropChunks = false;
  // Lose everything after the first 3000 bytes, as if the channel closed.
  let count = 0;
  const realReceive = agent.receive;
  agent.receive = (b) => {
    if (b[0] === FileMsg.Chunk && ++count > 3) return;
    if (b[0] === FileMsg.Complete && count > 3) return;
    realReceive(b);
  };
  const id = engine.upload(bytesSource('r.bin', data));
  await settle();
  assert.equal(updates.filter((u) => u.id === id).at(-1).status, 'transferring');
  agent.receive = realReceive;
  engine.resumeAfterReconnect();
  await settle();
  assert.equal(updates.filter((u) => u.id === id).at(-1).status, 'completed');
  assert.deepEqual(agent.saved.get('r.bin'), data);
});

test('pause stops sending until resume', async () => {
  const agent = fakeAgent();
  const { engine, updates } = wire(agent, { windowBytes: 1000, ackEvery: 1000 });
  const data = randomBytes(5_000);
  const id = engine.upload(bytesSource('p.bin', data));
  engine.pause(id); // still pending: no effect
  await new Promise((r) => setTimeout(r, 0));
  await Promise.resolve();
  engine.pause(id);
  await settle();
  const paused = updates.filter((u) => u.id === id).at(-1);
  if (paused.status !== 'completed') {
    assert.equal(paused.status, 'paused');
    assert.ok(!agent.saved.has('p.bin'));
    engine.resume(id);
    await settle();
  }
  assert.equal(updates.filter((u) => u.id === id).at(-1).status, 'completed');
  assert.deepEqual(agent.saved.get('p.bin'), data);
});

test('download verifies the checksum and hands over a Blob', async () => {
  const data = randomBytes(7_777);
  const agent = fakeAgent(new Map([['C:\\x\\y.dat', data]]));
  const { engine, downloaded } = wire(agent);
  engine.download('C:\\x\\y.dat');
  await settle();
  assert.equal(downloaded.length, 1);
  assert.equal(downloaded[0].i.name, 'y.dat');
  assert.deepEqual(Buffer.from(await downloaded[0].blob.arrayBuffer()), data);
});

test('download of a missing file fails with the agent status', async () => {
  const agent = fakeAgent();
  const { engine, updates } = wire(agent);
  const id = engine.download('C:\\nope.txt');
  await settle();
  const last = updates.filter((u) => u.id === id).at(-1);
  assert.equal(last.status, 'failed');
  assert.match(last.error, /bulunamadı/);
});

test('corrupted download is rejected', async () => {
  const data = randomBytes(3_000);
  const agent = fakeAgent(new Map([['C:\\z', data]]));
  const real = agent.receive;
  const { engine, updates, downloaded } = wire(agent);
  agent.connect((b) => {
    if (b[0] === FileMsg.Chunk) b[b.length - 1] ^= 0xff;
    queueMicrotask(() => engine.handle(b));
  });
  agent.receive = real;
  const id = engine.download('C:\\z');
  await settle();
  assert.equal(downloaded.length, 0);
  assert.equal(updates.filter((u) => u.id === id).at(-1).status, 'failed');
});

test('unsolicited offers are rejected', () => {
  const sent = [];
  const engine = new FileTransferEngine({ send: (b) => sent.push(decodeFileMessage(b)) });
  engine.handle(encodeFileMessage({ type: FileMsg.Offer, id: ID, size: 1, name: 'x' }));
  assert.equal(sent[0].type, FileMsg.Result);
  assert.equal(sent[0].status, FileStatus.Rejected);
});

test('list resolves with the listing or rejects with its error', async () => {
  const agent = fakeAgent();
  const { engine } = wire(agent);
  const ok = await engine.list('');
  assert.deepEqual(ok.entries, []);
  await assert.rejects(engine.list('X:'), /Erişim yok/);
});

test('uri-list from the agent turns into Windows paths', async () => {
  const { parseUriList } = await import('../src/lib/filetransfer/uriList.ts');
  // Same string as the agent's DropFilesTests.Uri_list_round_trips.
  const files = parseUriList('file:///C:/Belgeler/%C5%9Fu%20rapor.pdf\r\nfile:///D:/a%23b.txt\r\n# yorum\r\nhttp://x/y');
  assert.deepEqual(files, [
    { name: 'şu rapor.pdf', path: 'C:\\Belgeler\\şu rapor.pdf' },
    { name: 'a#b.txt', path: 'D:\\a#b.txt' },
  ]);
});

test('files the agent pushes wait for the user, then download', async () => {
  const data = randomBytes(4_321);
  const sha = createHash('sha256').update(data).digest();
  const toAgent = [];
  const offers = [];
  const downloaded = [];
  const engine = new FileTransferEngine({
    send: (b) => toAgent.push(decodeFileMessage(b)),
    onIncomingOffer: (i) => offers.push(i),
    onDownloaded: (i, blob) => downloaded.push({ i, blob }),
  });
  const id = 'ffeeddccbbaa99887766554433221100';
  engine.handle(encodeFileMessage({ type: FileMsg.Offer, id, size: data.length, name: 'gonder.txt' }));
  assert.equal(offers.length, 1);
  assert.equal(offers[0].status, 'offered');
  assert.equal(toAgent.length, 0, 'nothing is accepted before the user says so');

  // Repeated after a reconnect: still waiting, no second prompt.
  engine.handle(encodeFileMessage({ type: FileMsg.Offer, id, size: data.length, name: 'gonder.txt' }));
  assert.equal(offers.length, 1);
  engine.resumeAfterReconnect();
  assert.equal(toAgent.length, 0);

  engine.acceptIncoming(id);
  assert.deepEqual(toAgent.at(-1), { type: FileMsg.Accept, id, offset: 0 });
  engine.handle(encodeFileMessage({ type: FileMsg.Chunk, id, offset: 0, data }));
  engine.handle(encodeFileMessage({ type: FileMsg.Complete, id, sha256: sha }));
  assert.equal(downloaded.length, 1);
  assert.equal(downloaded[0].i.name, 'gonder.txt');
  assert.equal(toAgent.at(-1).status, FileStatus.Ok);
});

test('declining a pushed file tells the agent', () => {
  const toAgent = [];
  const engine = new FileTransferEngine({ send: (b) => toAgent.push(decodeFileMessage(b)), onIncomingOffer: () => {} });
  const id = 'ffeeddccbbaa99887766554433221100';
  engine.handle(encodeFileMessage({ type: FileMsg.Offer, id, size: 1, name: 'x' }));
  engine.declineIncoming(id);
  assert.equal(toAgent[0].type, FileMsg.Result);
  assert.equal(toAgent[0].status, FileStatus.Rejected);
  assert.equal(engine.transfers()[0].status, 'cancelled');
});
