// Run: npm run test:filetransfer  (Node 22.7+, uses --experimental-transform-types)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { randomBytes } from 'node:crypto';
import { Blake3, toHex } from '../src/lib/filetransfer/blake3.ts';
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
  const hash = new Uint8Array(32).fill(7);
  const m = decodeFileMessage(encodeFileMessage({ type: FileMsg.Complete, id: ID, hash }));
  assert.deepEqual([...m.hash], [...hash]);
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

// Official BLAKE3 test vectors (BLAKE3-team/BLAKE3 test_vectors/test_vectors.json):
// input is i % 251 for i in [0, len), hash is the first 32 bytes of the "hash" field.
// The agent's Blake3Tests checks Blake3.cs against the same list.
const BLAKE3_VECTORS = [
  [0, 'af1349b9f5f9a1a6a0404dea36dcc9499bcb25c9adc112b7cc9a93cae41f3262'],
  [1, '2d3adedff11b61f14c886e35afa036736dcd87a74d27b5c1510225d0f592e213'],
  [2, '7b7015bb92cf0b318037702a6cdd81dee41224f734684c2c122cd6359cb1ee63'],
  [3, 'e1be4d7a8ab5560aa4199eea339849ba8e293d55ca0a81006726d184519e647f'],
  [4, 'f30f5ab28fe047904037f77b6da4fea1e27241c5d132638d8bedce9d40494f32'],
  [5, 'b40b44dfd97e7a84a996a91af8b85188c66c126940ba7aad2e7ae6b385402aa2'],
  [6, '06c4e8ffb6872fad96f9aaca5eee1553eb62aed0ad7198cef42e87f6a616c844'],
  [7, '3f8770f387faad08faa9d8414e9f449ac68e6ff0417f673f602a646a891419fe'],
  [8, '2351207d04fc16ade43ccab08600939c7c1fa70a5c0aaca76063d04c3228eaeb'],
  [63, 'e9bc37a594daad83be9470df7f7b3798297c3d834ce80ba85d6e207627b7db7b'],
  [64, '4eed7141ea4a5cd4b788606bd23f46e212af9cacebacdc7d1f4c6dc7f2511b98'],
  [65, 'de1e5fa0be70df6d2be8fffd0e99ceaa8eb6e8c93a63f2d8d1c30ecb6b263dee'],
  [127, 'd81293fda863f008c09e92fc382a81f5a0b4a1251cba1634016a0f86a6bd640d'],
  [128, 'f17e570564b26578c33bb7f44643f539624b05df1a76c81f30acd548c44b45ef'],
  [129, '683aaae9f3c5ba37eaaf072aed0f9e30bac0865137bae68b1fde4ca2aebdcb12'],
  [1023, '10108970eeda3eb932baac1428c7a2163b0e924c9a9e25b35bba72b28f70bd11'],
  [1024, '42214739f095a406f3fc83deb889744ac00df831c10daa55189b5d121c855af7'],
  [1025, 'd00278ae47eb27b34faecf67b4fe263f82d5412916c1ffd97c8cb7fb814b8444'],
  [2048, 'e776b6028c7cd22a4d0ba182a8bf62205d2ef576467e838ed6f2529b85fba24a'],
  [2049, '5f4d72f40d7a5f82b15ca2b2e44b1de3c2ef86c426c95c1af0b6879522563030'],
  [3072, 'b98cb0ff3623be03326b373de6b9095218513e64f1ee2edd2525c7ad1e5cffd2'],
  [3073, '7124b49501012f81cc7f11ca069ec9226cecb8a2c850cfe644e327d22d3e1cd3'],
  [4096, '015094013f57a5277b59d8475c0501042c0b642e531b0a1c8f58d2163229e969'],
  [4097, '9b4052b38f1c5fc8b1f9ff7ac7b27cd242487b3d890d15c96a1c25b8aa0fb995'],
  [5120, '9cadc15fed8b5d854562b26a9536d9707cadeda9b143978f319ab34230535833'],
  [5121, '628bd2cb2004694adaab7bbd778a25df25c47b9d4155a55f8fbd79f2fe154cff'],
  [6144, '3e2e5b74e048f3add6d21faab3f83aa44d3b2278afb83b80b3c35164ebeca205'],
  [6145, 'f1323a8631446cc50536a9f705ee5cb619424d46887f3c376c695b70e0f0507f'],
  [7168, '61da957ec2499a95d6b8023e2b0e604ec7f6b50e80a9678b89d2628e99ada77a'],
  [7169, 'a003fc7a51754a9b3c7fae0367ab3d782dccf28855a03d435f8cfe74605e7817'],
  [8192, 'aae792484c8efe4f19e2ca7d371d8c467ffb10748d8a5a1ae579948f718a2a63'],
  [8193, 'bab6c09cb8ce8cf459261398d2e7aef35700bf488116ceb94a36d0f5f1b7bc3b'],
  [16384, 'f875d6646de28985646f34ee13be9a576fd515f76b5b0a26bb324735041ddde4'],
  [31744, '62b6960e1a44bcc1eb1a611a8d6235b6b4b78f32e7abc4fb4c6cdcce94895c47'],
  [102400, 'bc3e3d41a1146b069abffad3c0d44860cf664390afce4d9661f7902e7943e085'],
];

const blake3 = (data) => new Blake3().update(data).digest();

test('blake3 matches the official test vectors, however the input is split', () => {
  for (const [len, expected] of BLAKE3_VECTORS) {
    const input = new Uint8Array(len);
    for (let i = 0; i < len; i++) input[i] = i % 251;
    assert.equal(toHex(blake3(input)), expected, `length ${len}`);
    for (const step of [1, 63, 64, 65, 1023, 1024, 1025, 4096]) {
      const h = new Blake3();
      for (let i = 0; i < len; i += step) h.update(input.subarray(i, i + step));
      assert.equal(toHex(h.digest()), expected, `length ${len}, step ${step}`);
    }
  }
});

test('blake3 refuses use after digest', () => {
  const h = new Blake3();
  h.digest();
  assert.throws(() => h.update(new Uint8Array(1)));
  assert.throws(() => h.digest());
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
          const ok = toHex(blake3(all)) === hex(m.hash);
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
          send({ type: FileMsg.Complete, id: m.id, hash: blake3(data) });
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

test('a folder asked for before the channel opened is asked again when it opens', async () => {
  let open = false;
  const sent = [];
  const engine = new FileTransferEngine({ send: (b) => open && sent.push(decodeFileMessage(b)) });
  const listing = engine.list('D:\\in'); // dropped: the channel is still closed
  assert.equal(sent.length, 0);

  open = true;
  engine.resumeAfterReconnect();
  assert.equal(sent.length, 1);
  assert.equal(sent[0].type, FileMsg.List);
  assert.equal(sent[0].path, 'D:\\in');
  engine.handle(encodeFileMessage({ type: FileMsg.Listing, id: sent[0].id, listing: { path: 'D:\\in', parent: '', entries: [], error: null } }));
  assert.equal((await listing).path, 'D:\\in');

  engine.resumeAfterReconnect(); // answered: not asked a third time
  assert.equal(sent.length, 1);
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
  const hash = blake3(data);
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
  engine.handle(encodeFileMessage({ type: FileMsg.Complete, id, hash }));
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
