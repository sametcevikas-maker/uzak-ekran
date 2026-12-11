/**
 * Clipboard sync protocol, version 1. Mirrors the agent's
 * UzakEkran.Agent.Input.Clipboard.ClipboardSyncProtocol.
 *
 * Every "clipboard" data-channel message starts with a one-byte type:
 * - 0x24 ClipboardSync: u32 BE header length, UTF-8 JSON header, then the
 *   format blobs back to back in header order.
 *   Header: {"v":1,"origin":"…","seq":n,"secret":false,"formats":[{"mime":"text/plain","size":n}]}
 * - 0x25 ClipboardChunk: u32 transfer id, u32 index, u32 count (all BE), then
 *   a slice of a ClipboardSync payload.
 */

export const CLIPBOARD_SYNC = 0x24;
export const CLIPBOARD_CHUNK = 0x25;
export const CLIPBOARD_PROTOCOL_VERSION = 1;
const CHUNK_HEADER = 12;

export const MIME = {
  text: 'text/plain',
  html: 'text/html',
  rtf: 'text/rtf',
  png: 'image/png',
  /** Files copied on the agent: file:/// URIs, one per line. Never sent by the panel. */
  fileList: 'text/uri-list',
} as const;

export interface ClipboardFormat {
  mime: string;
  data: Uint8Array;
}

export interface ClipboardEnvelope {
  origin: string;
  seq: number;
  secret: boolean;
  formats: ClipboardFormat[];
}

interface Header {
  v: number;
  origin: string;
  seq: number;
  secret: boolean;
  formats: { mime: string; size: number }[];
}

export function encodeEnvelope(envelope: ClipboardEnvelope): Uint8Array {
  const header: Header = {
    v: CLIPBOARD_PROTOCOL_VERSION,
    origin: envelope.origin,
    seq: envelope.seq,
    secret: envelope.secret,
    formats: envelope.formats.map((f) => ({ mime: f.mime, size: f.data.byteLength })),
  };
  const headerBytes = new TextEncoder().encode(JSON.stringify(header));
  const total = 4 + headerBytes.length + envelope.formats.reduce((n, f) => n + f.data.byteLength, 0);
  const out = new Uint8Array(total);
  new DataView(out.buffer).setUint32(0, headerBytes.length, false);
  out.set(headerBytes, 4);
  let offset = 4 + headerBytes.length;
  for (const f of envelope.formats) {
    out.set(f.data, offset);
    offset += f.data.byteLength;
  }
  return out;
}

export function decodeEnvelope(payload: Uint8Array, maxBytes = Number.MAX_SAFE_INTEGER): ClipboardEnvelope | null {
  if (payload.byteLength < 4 || payload.byteLength > maxBytes) return null;
  const view = new DataView(payload.buffer, payload.byteOffset, payload.byteLength);
  const headerLength = view.getUint32(0, false);
  if (headerLength === 0 || headerLength > payload.byteLength - 4) return null;

  let header: Header;
  try {
    header = JSON.parse(new TextDecoder().decode(payload.subarray(4, 4 + headerLength)));
  } catch {
    return null;
  }
  if (!header || header.v !== CLIPBOARD_PROTOCOL_VERSION || !Array.isArray(header.formats)) return null;

  const formats: ClipboardFormat[] = [];
  let offset = 4 + headerLength;
  for (const entry of header.formats) {
    if (!entry || typeof entry.mime !== 'string' || !entry.mime) return null;
    if (!Number.isInteger(entry.size) || entry.size < 0 || entry.size > payload.byteLength - offset) return null;
    formats.push({ mime: entry.mime, data: payload.slice(offset, offset + entry.size) });
    offset += entry.size;
  }
  if (offset !== payload.byteLength) return null;

  return {
    origin: typeof header.origin === 'string' ? header.origin : '',
    seq: typeof header.seq === 'number' ? header.seq : 0,
    secret: header.secret === true,
    formats,
  };
}

/** Data-channel messages (type byte included) that carry the payload. */
export function frameEnvelope(payload: Uint8Array, maxMessageSize: number, transferId: number): Uint8Array[] {
  if (maxMessageSize <= CHUNK_HEADER + 1) throw new RangeError('maxMessageSize too small');
  if (payload.byteLength + 1 <= maxMessageSize) {
    const single = new Uint8Array(payload.byteLength + 1);
    single[0] = CLIPBOARD_SYNC;
    single.set(payload, 1);
    return [single];
  }
  const slice = maxMessageSize - 1 - CHUNK_HEADER;
  const count = Math.ceil(payload.byteLength / slice);
  const messages: Uint8Array[] = [];
  for (let i = 0; i < count; i++) {
    const part = payload.subarray(i * slice, Math.min(payload.byteLength, (i + 1) * slice));
    const msg = new Uint8Array(1 + CHUNK_HEADER + part.byteLength);
    const view = new DataView(msg.buffer);
    msg[0] = CLIPBOARD_CHUNK;
    view.setUint32(1, transferId >>> 0, false);
    view.setUint32(5, i, false);
    view.setUint32(9, count, false);
    msg.set(part, 1 + CHUNK_HEADER);
    messages.push(msg);
  }
  return messages;
}

/** Reassembles chunk payloads (type byte removed). One transfer at a time. */
export class ChunkAssembler {
  private transferId = -1;
  private parts: (Uint8Array | undefined)[] = [];
  private received = 0;
  private bytes = 0;

  constructor(private readonly maxBytes: number) {}

  add(chunk: Uint8Array): Uint8Array | null {
    if (chunk.byteLength < CHUNK_HEADER) return null;
    const view = new DataView(chunk.buffer, chunk.byteOffset, chunk.byteLength);
    const id = view.getUint32(0, false);
    const index = view.getUint32(4, false);
    const count = view.getUint32(8, false);
    const data = chunk.slice(CHUNK_HEADER);
    if (count === 0 || count > Math.max(1, this.maxBytes) || index >= count) return null;

    if (id !== this.transferId || this.parts.length !== count) {
      this.transferId = id;
      this.parts = new Array(count);
      this.received = 0;
      this.bytes = 0;
    }
    if (this.parts[index]) return null;
    this.bytes += data.byteLength;
    if (this.bytes > this.maxBytes) {
      this.reset();
      return null;
    }
    this.parts[index] = data;
    this.received++;
    if (this.received < count) return null;

    const out = new Uint8Array(this.bytes);
    let offset = 0;
    for (const p of this.parts) {
      out.set(p!, offset);
      offset += p!.byteLength;
    }
    this.reset();
    return out;
  }

  reset() {
    this.transferId = -1;
    this.parts = [];
    this.received = 0;
    this.bytes = 0;
  }
}

/**
 * Loop prevention for the panel side: drops our own envelopes reflected back,
 * and duplicate or stale sequence numbers from each origin.
 */
export class ClipboardLoopGuard {
  private readonly lastSeq = new Map<string, number>();
  private seq = 0;

  constructor(readonly origin: string) {}

  acceptRemote(envelope: ClipboardEnvelope): boolean {
    if (!envelope.origin || envelope.origin === this.origin) return false;
    const last = this.lastSeq.get(envelope.origin);
    if (last !== undefined && envelope.seq <= last) return false;
    this.lastSeq.set(envelope.origin, envelope.seq);
    return true;
  }

  nextSeq(): number {
    return ++this.seq;
  }
}

export function getText(envelope: ClipboardEnvelope, mime: string): string | null {
  const f = envelope.formats.find((x) => x.mime === mime);
  return f ? new TextDecoder().decode(f.data) : null;
}

export function bytesToDataUrl(bytes: Uint8Array, mime: string): string {
  let binary = '';
  const step = 0x8000;
  for (let i = 0; i < bytes.byteLength; i += step) {
    binary += String.fromCharCode.apply(null, Array.from(bytes.subarray(i, i + step)));
  }
  return `data:${mime};base64,${btoa(binary)}`;
}

export function dataUrlToBytes(dataUrl: string): Uint8Array {
  const base64 = dataUrl.slice(dataUrl.indexOf(',') + 1);
  const binary = atob(base64);
  const out = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) out[i] = binary.charCodeAt(i);
  return out;
}
