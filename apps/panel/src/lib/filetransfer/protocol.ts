/**
 * File transfer protocol, version 2 (roadmap 4.1). Mirrors the agent's
 * UzakEkran.Agent.FileTransfer.FileTransferProtocol.
 *
 * Every "file" data-channel message is a one-byte type, a 16-byte transfer
 * id, then the fields below. Integers are big-endian, strings UTF-8.
 *
 * - 0x40 Offer     u64 size, u16 name length, name        sender → receiver
 * - 0x41 Accept    u64 offset to start (resume) from        receiver → sender
 * - 0x42 Chunk     u64 offset, data                         sender → receiver
 * - 0x43 Ack       u64 bytes received so far                receiver → sender
 * - 0x44 Complete  32-byte BLAKE3 hash of the whole file    sender → receiver (version 1: SHA-256)
 * - 0x45 Result    u8 status, u16 message length, message   receiver → sender (or agent → panel on a failed request)
 * - 0x46 Cancel    (nothing)                                either side
 * - 0x47 Pause     (nothing)                                either side; the data sender stops
 * - 0x48 Resume    (nothing)                                either side
 * - 0x49 Download  u16 path length, path                    panel → agent; the agent answers with an Offer
 * - 0x4A List      u16 path length, path ("" = drives)      panel → agent
 * - 0x4B Listing   UTF-8 JSON (see DirectoryListing)        agent → panel
 *
 * The receiver acknowledges at least every ACK_EVERY bytes and at the end; the
 * sender keeps at most a window of unacknowledged bytes in flight. To resume
 * after a pause or reconnect the sender offers the same id again and the
 * receiver accepts from the bytes it already has.
 */

export const FILE_PROTOCOL_VERSION = 2;

export const FileMsg = {
  Offer: 0x40,
  Accept: 0x41,
  Chunk: 0x42,
  Ack: 0x43,
  Complete: 0x44,
  Result: 0x45,
  Cancel: 0x46,
  Pause: 0x47,
  Resume: 0x48,
  Download: 0x49,
  List: 0x4a,
  Listing: 0x4b,
} as const;
export type FileMsgType = (typeof FileMsg)[keyof typeof FileMsg];

export const FileStatus = {
  Ok: 0,
  ChecksumMismatch: 1,
  IoError: 2,
  Rejected: 3,
  Cancelled: 4,
  NotFound: 5,
  AccessDenied: 6,
} as const;
export type FileStatusCode = (typeof FileStatus)[keyof typeof FileStatus];

export const ID_BYTES = 16;
export const HASH_BYTES = 32;
const HEADER = 1 + ID_BYTES;

export type FileMessage =
  | { type: typeof FileMsg.Offer; id: string; size: number; name: string }
  | { type: typeof FileMsg.Accept; id: string; offset: number }
  | { type: typeof FileMsg.Chunk; id: string; offset: number; data: Uint8Array }
  | { type: typeof FileMsg.Ack; id: string; received: number }
  | { type: typeof FileMsg.Complete; id: string; hash: Uint8Array }
  | { type: typeof FileMsg.Result; id: string; status: FileStatusCode; message: string }
  | { type: typeof FileMsg.Cancel; id: string }
  | { type: typeof FileMsg.Pause; id: string }
  | { type: typeof FileMsg.Resume; id: string }
  | { type: typeof FileMsg.Download; id: string; path: string }
  | { type: typeof FileMsg.List; id: string; path: string }
  | { type: typeof FileMsg.Listing; id: string; listing: DirectoryListing };

export interface DirectoryEntry {
  name: string;
  /** Full path on the agent, ready to pass to Download or List. */
  path: string;
  dir: boolean;
  size: number;
  /** Last write time, Unix milliseconds. */
  modified: number;
}

export interface DirectoryListing {
  /** The listed folder; "" for the list of drives. */
  path: string;
  /** Folder one level up; null at the drive list, "" at a drive root. */
  parent: string | null;
  entries: DirectoryEntry[];
  error: string | null;
}

/** New random transfer id as 32 lowercase hex characters. */
export function newTransferId(): string {
  const b = new Uint8Array(ID_BYTES);
  crypto.getRandomValues(b);
  return idToHex(b);
}

function idToHex(b: Uint8Array): string {
  let s = '';
  for (let i = 0; i < ID_BYTES; i++) s += b[i].toString(16).padStart(2, '0');
  return s;
}

function writeId(out: Uint8Array, id: string) {
  if (!/^[0-9a-f]{32}$/.test(id)) throw new Error(`Invalid transfer id: ${id}`);
  for (let i = 0; i < ID_BYTES; i++) out[1 + i] = parseInt(id.slice(i * 2, i * 2 + 2), 16);
}

function setU64(view: DataView, at: number, value: number) {
  if (!Number.isSafeInteger(value) || value < 0) throw new Error(`Invalid u64: ${value}`);
  view.setUint32(at, Math.floor(value / 0x100000000), false);
  view.setUint32(at + 4, value >>> 0, false);
}

function getU64(view: DataView, at: number): number {
  const v = view.getUint32(at, false) * 0x100000000 + view.getUint32(at + 4, false);
  if (!Number.isSafeInteger(v)) throw new Error('u64 too large');
  return v;
}

const utf8 = new TextEncoder();
const fromUtf8 = new TextDecoder('utf-8', { fatal: true });

function frame(type: number, id: string, bodyLength: number): [Uint8Array, DataView] {
  const out = new Uint8Array(HEADER + bodyLength);
  out[0] = type;
  writeId(out, id);
  return [out, new DataView(out.buffer, HEADER)];
}

function withString(type: number, id: string, prefix: number, s: string, fill?: (v: DataView) => void) {
  const bytes = utf8.encode(s);
  if (bytes.length > 0xffff) throw new Error('String too long');
  const [out, view] = frame(type, id, prefix + 2 + bytes.length);
  fill?.(view);
  view.setUint16(prefix, bytes.length, false);
  out.set(bytes, HEADER + prefix + 2);
  return out;
}

/** Encodes a message, type byte included, ready for RTCDataChannel.send. */
export function encodeFileMessage(m: FileMessage): Uint8Array {
  switch (m.type) {
    case FileMsg.Offer:
      return withString(m.type, m.id, 8, m.name, (v) => setU64(v, 0, m.size));
    case FileMsg.Accept: {
      const [out, v] = frame(m.type, m.id, 8);
      setU64(v, 0, m.offset);
      return out;
    }
    case FileMsg.Ack: {
      const [out, v] = frame(m.type, m.id, 8);
      setU64(v, 0, m.received);
      return out;
    }
    case FileMsg.Chunk: {
      const [out, v] = frame(m.type, m.id, 8 + m.data.length);
      setU64(v, 0, m.offset);
      out.set(m.data, HEADER + 8);
      return out;
    }
    case FileMsg.Complete: {
      if (m.hash.length !== HASH_BYTES) throw new Error('BLAKE3 hash must be 32 bytes');
      const [out] = frame(m.type, m.id, HASH_BYTES);
      out.set(m.hash, HEADER);
      return out;
    }
    case FileMsg.Result:
      return withString(m.type, m.id, 1, m.message, (v) => v.setUint8(0, m.status));
    case FileMsg.Cancel:
    case FileMsg.Pause:
    case FileMsg.Resume:
      return frame(m.type, m.id, 0)[0];
    case FileMsg.Download:
    case FileMsg.List:
      return withString(m.type, m.id, 0, m.path);
    case FileMsg.Listing: {
      const json = utf8.encode(JSON.stringify(m.listing));
      const [out] = frame(m.type, m.id, json.length);
      out.set(json, HEADER);
      return out;
    }
  }
}

/** Decodes one "file" data-channel message; null when it is not a valid v1 message. */
export function decodeFileMessage(bytes: Uint8Array): FileMessage | null {
  try {
    if (bytes.length < HEADER) return null;
    const type = bytes[0];
    const id = idToHex(bytes.subarray(1, HEADER));
    const body = bytes.subarray(HEADER);
    const v = new DataView(body.buffer, body.byteOffset, body.byteLength);
    const str = (at: number) => {
      const len = v.getUint16(at, false);
      if (at + 2 + len > body.length) throw new Error('truncated');
      return fromUtf8.decode(body.subarray(at + 2, at + 2 + len));
    };
    switch (type) {
      case FileMsg.Offer:
        return { type, id, size: getU64(v, 0), name: str(8) };
      case FileMsg.Accept:
        return { type, id, offset: getU64(v, 0) };
      case FileMsg.Ack:
        return { type, id, received: getU64(v, 0) };
      case FileMsg.Chunk:
        return { type, id, offset: getU64(v, 0), data: body.subarray(8) };
      case FileMsg.Complete:
        if (body.length !== HASH_BYTES) return null;
        return { type, id, hash: body.slice() };
      case FileMsg.Result: {
        const status = v.getUint8(0);
        if (status > FileStatus.AccessDenied) return null;
        return { type, id, status: status as FileStatusCode, message: str(1) };
      }
      case FileMsg.Cancel:
      case FileMsg.Pause:
      case FileMsg.Resume:
        return { type, id };
      case FileMsg.Download:
      case FileMsg.List:
        return { type, id, path: str(0) };
      case FileMsg.Listing: {
        const raw = JSON.parse(fromUtf8.decode(body));
        if (typeof raw !== 'object' || raw === null || !Array.isArray(raw.entries)) return null;
        return { type, id, listing: raw as DirectoryListing };
      }
      default:
        return null;
    }
  } catch {
    return null;
  }
}

/** True for type bytes of this protocol (legacy 0x10-0x14 messages are not). */
export function isFileProtocolMessage(typeByte: number): boolean {
  return typeByte >= FileMsg.Offer && typeByte <= FileMsg.Listing;
}

export function statusText(status: FileStatusCode, message: string): string {
  const base: Record<number, string> = {
    [FileStatus.Ok]: 'Tamamlandı',
    [FileStatus.ChecksumMismatch]: 'Doğrulama başarısız (BLAKE3 özeti eşleşmedi)',
    [FileStatus.IoError]: 'Dosya okunamadı veya yazılamadı',
    [FileStatus.Rejected]: 'Karşı taraf transferi reddetti',
    [FileStatus.Cancelled]: 'İptal edildi',
    [FileStatus.NotFound]: 'Dosya bulunamadı',
    [FileStatus.AccessDenied]: 'Erişim reddedildi',
  };
  return message ? `${base[status]}: ${message}` : base[status];
}
