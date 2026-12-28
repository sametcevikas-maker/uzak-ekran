/**
 * One computer's side of the file protocol in the panel: uploads (panel →
 * agent), downloads (agent → panel) and folder listings. Transport-agnostic:
 * the owner passes outgoing bytes to the data channel and incoming messages to
 * handle(), which keeps it testable without WebRTC.
 */

import {
  FileMsg,
  FileStatus,
  HASH_BYTES,
  decodeFileMessage,
  encodeFileMessage,
  newTransferId,
  statusText,
  type DirectoryListing,
  type FileMessage,
  type FileStatusCode,
} from './protocol.ts';
import { Blake3 } from './blake3.ts';

export interface FileSource {
  name: string;
  size: number;
  read(offset: number, length: number): Promise<Uint8Array>;
}

export type TransferStatus = 'offered' | 'pending' | 'transferring' | 'paused' | 'completed' | 'failed' | 'cancelled';

export interface TransferInfo {
  id: string;
  direction: 'upload' | 'download';
  name: string;
  size: number;
  transferred: number;
  /** Bytes per second over the last few seconds. */
  speed: number;
  /** Seconds left at the current speed; null while unknown. */
  eta: number | null;
  status: TransferStatus;
  remotePath?: string;
  /** Where the agent saved an upload, as it reported it. */
  savedAs?: string;
  error?: string;
}

export interface EngineOptions {
  chunkSize?: number;
  /** Most unacknowledged bytes in flight. */
  windowBytes?: number;
  /** The receiver acknowledges at least this often. */
  ackEvery?: number;
  /** Merge received chunks into one Blob after this many bytes, to keep the part list short. */
  blobFlushBytes?: number;
  listTimeoutMs?: number;
  now?: () => number;
}

export interface EngineEvents {
  send(bytes: Uint8Array): void;
  onUpdate?(info: TransferInfo): void;
  onDownloaded?(info: TransferInfo, blob: Blob): void;
  /**
   * A file the agent offers on its own (Explorer "Send to", roadmap 4.3). When
   * set, such offers wait in status 'offered' for acceptIncoming or
   * declineIncoming; without it they are refused.
   */
  onIncomingOffer?(info: TransferInfo): void;
}

interface Base {
  info: TransferInfo;
  samples: { t: number; bytes: number }[];
}

interface Upload extends Base {
  source: FileSource;
  hasher: Blake3 | null;
  sent: number;
  acked: number;
  pumping: boolean;
  /** Bumped on every Accept so a stale pump stops. */
  generation: number;
  completeSent: boolean;
}

interface Download extends Base {
  hasher: Blake3;
  blobs: Blob[];
  parts: Uint8Array[];
  partBytes: number;
  lastAck: number;
  offered: boolean;
}

const DEFAULTS = {
  chunkSize: 16 * 1024,
  windowBytes: 1024 * 1024,
  ackEvery: 256 * 1024,
  blobFlushBytes: 32 * 1024 * 1024,
  listTimeoutMs: 15_000,
};

export class FileTransferEngine {
  private readonly opts: Required<EngineOptions>;
  private readonly uploads = new Map<string, Upload>();
  private readonly downloads = new Map<string, Download>();
  private readonly lists = new Map<string, { path: string; resolve: (l: DirectoryListing) => void; reject: (e: Error) => void; timer: ReturnType<typeof setTimeout> }>();

  constructor(private readonly events: EngineEvents, options: EngineOptions = {}) {
    this.opts = { ...DEFAULTS, now: () => Date.now(), ...options };
  }

  // ---- Public API -------------------------------------------------------

  /** Starts sending a file to the agent, which saves it in its incoming folder. */
  upload(source: FileSource): string {
    const id = newTransferId();
    const up: Upload = {
      info: this.newInfo(id, 'upload', source.name, source.size),
      samples: [],
      source,
      hasher: null,
      sent: 0,
      acked: 0,
      pumping: false,
      generation: 0,
      completeSent: false,
    };
    this.uploads.set(id, up);
    this.emit(up);
    this.send({ type: FileMsg.Offer, id, size: source.size, name: source.name });
    return id;
  }

  /** Asks the agent for a file by its full path. */
  download(remotePath: string, name?: string): string {
    const id = newTransferId();
    const fallback = name ?? remotePath.split(/[\\/]/).filter(Boolean).pop() ?? 'dosya';
    const down = this.newDownload(id, fallback, 0);
    down.info.remotePath = remotePath;
    this.downloads.set(id, down);
    this.emit(down);
    this.send({ type: FileMsg.Download, id, path: remotePath });
    return id;
  }

  /** Lists a folder on the agent; "" lists the drives. */
  list(path: string): Promise<DirectoryListing> {
    const id = newTransferId();
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.lists.delete(id);
        reject(new Error('Ajan klasör listesine yanıt vermedi'));
      }, this.opts.listTimeoutMs);
      this.lists.set(id, { path, resolve, reject, timer });
      this.send({ type: FileMsg.List, id, path });
    });
  }

  /** Accepts a file the agent offered on its own. */
  acceptIncoming(id: string) {
    const down = this.downloads.get(id);
    if (!down || down.info.status !== 'offered') return;
    down.info.status = 'pending';
    this.onOffer(id, down.info.size, down.info.name);
  }

  /** Declines a file the agent offered on its own. */
  declineIncoming(id: string) {
    const down = this.downloads.get(id);
    if (!down || down.info.status !== 'offered') return;
    this.send({ type: FileMsg.Result, id, status: FileStatus.Rejected, message: 'Kullanıcı reddetti' });
    this.finish(down, 'cancelled', 'Reddedildi');
  }

  pause(id: string) {
    const t = this.get(id);
    if (!t || t.info.status !== 'transferring') return;
    t.info.status = 'paused';
    t.info.speed = 0;
    t.info.eta = null;
    this.emit(t);
    this.send({ type: FileMsg.Pause, id });
  }

  resume(id: string) {
    const t = this.get(id);
    if (!t || t.info.status !== 'paused') return;
    t.info.status = 'transferring';
    t.samples = [];
    this.emit(t);
    this.send({ type: FileMsg.Resume, id });
    const up = this.uploads.get(id);
    if (up) void this.pump(up, up.generation);
  }

  cancel(id: string) {
    const t = this.get(id);
    if (!t || isFinal(t.info.status)) return;
    this.send({ type: FileMsg.Cancel, id });
    this.finish(t, 'cancelled');
  }

  /**
   * After the data channel opens or reopens: offer unfinished uploads again, ask
   * again for unfinished downloads (both continue from where they stopped) and
   * for folders not listed yet. What is asked while the channel is still closed
   * is dropped, so the page's first listing depends on this.
   */
  resumeAfterReconnect() {
    for (const [id, l] of Array.from(this.lists)) {
      this.send({ type: FileMsg.List, id, path: l.path });
    }
    for (const up of Array.from(this.uploads.values())) {
      if (isFinal(up.info.status)) continue;
      up.generation++;
      up.pumping = false;
      this.send({ type: FileMsg.Offer, id: up.info.id, size: up.source.size, name: up.source.name });
    }
    for (const down of Array.from(this.downloads.values())) {
      // Files the agent pushed have no path: the agent offers them again itself.
      if (isFinal(down.info.status) || !down.info.remotePath) continue;
      this.send({ type: FileMsg.Download, id: down.info.id, path: down.info.remotePath! });
    }
  }

  /** Marks everything unfinished as failed, e.g. when the computer goes away for good. */
  failAll(reason: string) {
    for (const t of [...Array.from(this.uploads.values()), ...Array.from(this.downloads.values())]) {
      if (!isFinal(t.info.status)) this.finish(t, 'failed', reason);
    }
    for (const [id, l] of Array.from(this.lists)) {
      clearTimeout(l.timer);
      l.reject(new Error(reason));
      this.lists.delete(id);
    }
  }

  transfers(): TransferInfo[] {
    return [...Array.from(this.uploads.values()), ...Array.from(this.downloads.values())].map((t) => ({ ...t.info }));
  }

  /** Handles one incoming "file" data-channel message. Returns false when it is not ours. */
  handle(bytes: Uint8Array): boolean {
    const m = decodeFileMessage(bytes);
    if (!m) return false;
    switch (m.type) {
      case FileMsg.Accept: this.onAccept(m.id, m.offset); break;
      case FileMsg.Ack: this.onAck(m.id, m.received); break;
      case FileMsg.Result: this.onResult(m.id, m.status, m.message); break;
      case FileMsg.Offer: this.onOffer(m.id, m.size, m.name); break;
      case FileMsg.Chunk: this.onChunk(m.id, m.offset, m.data); break;
      case FileMsg.Complete: this.onComplete(m.id, m.hash); break;
      case FileMsg.Cancel: {
        const t = this.get(m.id);
        if (t && !isFinal(t.info.status)) this.finish(t, 'cancelled', 'Karşı taraf iptal etti');
        break;
      }
      case FileMsg.Pause: {
        const t = this.get(m.id);
        if (t && t.info.status === 'transferring') {
          t.info.status = 'paused';
          t.info.speed = 0;
          t.info.eta = null;
          this.emit(t);
        }
        break;
      }
      case FileMsg.Resume: {
        const t = this.get(m.id);
        if (t && t.info.status === 'paused') {
          t.info.status = 'transferring';
          this.emit(t);
          const up = this.uploads.get(m.id);
          if (up) void this.pump(up, up.generation);
        }
        break;
      }
      case FileMsg.Listing: {
        const l = this.lists.get(m.id);
        if (l) {
          clearTimeout(l.timer);
          this.lists.delete(m.id);
          if (m.listing.error) l.reject(new Error(m.listing.error));
          else l.resolve(m.listing);
        }
        break;
      }
      // Download and List requests are for the agent; the panel serves no files.
      case FileMsg.Download:
      case FileMsg.List:
        this.send({ type: FileMsg.Result, id: m.id, status: FileStatus.Rejected, message: 'Panel dosya sunmaz' });
        break;
    }
    return true;
  }

  // ---- Upload side ------------------------------------------------------

  private onAccept(id: string, offset: number) {
    const up = this.uploads.get(id);
    if (!up || isFinal(up.info.status)) return;
    if (offset > up.source.size) {
      this.send({ type: FileMsg.Cancel, id });
      this.finish(up, 'failed', 'Ajan geçersiz bir devam noktası bildirdi');
      return;
    }
    up.generation++;
    up.sent = offset;
    up.acked = offset;
    up.hasher = null;
    up.completeSent = false;
    up.info.transferred = offset;
    if (up.info.status === 'pending') up.info.status = 'transferring';
    up.samples = [];
    this.emit(up);
    void this.pump(up, up.generation);
  }

  private onAck(id: string, received: number) {
    const up = this.uploads.get(id);
    if (!up || isFinal(up.info.status)) return;
    if (received > up.acked) up.acked = Math.min(received, up.sent);
    up.info.transferred = up.acked;
    this.sample(up);
    this.emit(up);
    void this.pump(up, up.generation);
  }

  private async pump(up: Upload, generation: number) {
    if (up.pumping) return;
    up.pumping = true;
    try {
      const { chunkSize, windowBytes } = this.opts;
      if (!up.hasher) {
        // Resuming: the checksum covers the whole file, so hash what the agent already has.
        const hasher = new Blake3();
        for (let pos = 0; pos < up.sent; ) {
          const len = Math.min(1024 * 1024, up.sent - pos);
          hasher.update(await up.source.read(pos, len));
          pos += len;
          if (generation !== up.generation) return;
        }
        up.hasher = hasher;
      }
      while (
        generation === up.generation &&
        up.info.status === 'transferring' &&
        up.sent < up.source.size &&
        up.sent - up.acked < windowBytes
      ) {
        const offset = up.sent;
        const len = Math.min(chunkSize, up.source.size - offset);
        const data = await up.source.read(offset, len);
        if (generation !== up.generation || up.info.status !== 'transferring') return;
        if (data.length !== len) throw new Error('Dosya okunurken boyutu değişti');
        up.hasher.update(data);
        up.sent += len;
        this.send({ type: FileMsg.Chunk, id: up.info.id, offset, data });
      }
      if (
        generation === up.generation &&
        up.info.status === 'transferring' &&
        up.sent === up.source.size &&
        !up.completeSent
      ) {
        up.completeSent = true;
        this.send({ type: FileMsg.Complete, id: up.info.id, hash: up.hasher.digest() });
      }
    } catch (e) {
      this.send({ type: FileMsg.Cancel, id: up.info.id });
      this.finish(up, 'failed', e instanceof Error ? e.message : String(e));
    } finally {
      up.pumping = false;
    }
  }

  // ---- Download side ----------------------------------------------------

  private onOffer(id: string, size: number, name: string) {
    let down = this.downloads.get(id);
    if (!down && this.events.onIncomingOffer) {
      down = this.newDownload(id, name, size);
      down.info.status = 'offered';
      this.downloads.set(id, down);
      this.emit(down);
      this.events.onIncomingOffer({ ...down.info });
      return;
    }
    if (!down || isFinal(down.info.status)) {
      // Without onIncomingOffer the panel only accepts files it asked for.
      this.send({ type: FileMsg.Result, id, status: FileStatus.Rejected, message: 'İstenmeyen dosya' });
      return;
    }
    if (down.info.status === 'offered') {
      // Offered again after a reconnect: still waiting for the user.
      down.info.size = size;
      down.info.name = name || down.info.name;
      return;
    }
    if (down.offered && size !== down.info.size) {
      // The file changed on the agent between attempts: start over.
      down.hasher = new Blake3();
      down.blobs = [];
      down.parts = [];
      down.partBytes = 0;
      down.info.transferred = 0;
    }
    down.offered = true;
    down.info.name = name || down.info.name;
    down.info.size = size;
    if (down.info.status === 'pending') down.info.status = 'transferring';
    down.lastAck = down.info.transferred;
    down.samples = [];
    this.emit(down);
    this.send({ type: FileMsg.Accept, id, offset: down.info.transferred });
  }

  private onChunk(id: string, offset: number, data: Uint8Array) {
    const down = this.downloads.get(id);
    if (!down || isFinal(down.info.status)) return;
    if (offset !== down.info.transferred) {
      // Left over from before a resume: tell the agent where we really are.
      this.send({ type: FileMsg.Ack, id, received: down.info.transferred });
      return;
    }
    if (offset + data.length > down.info.size) {
      this.send({ type: FileMsg.Cancel, id });
      this.finish(down, 'failed', 'Ajan bildirdiğinden fazla veri gönderdi');
      return;
    }
    const copy = data.slice();
    down.hasher.update(copy);
    down.parts.push(copy);
    down.partBytes += copy.length;
    down.info.transferred += copy.length;
    if (down.partBytes >= this.opts.blobFlushBytes) this.flushParts(down);
    if (down.info.transferred - down.lastAck >= this.opts.ackEvery || down.info.transferred === down.info.size) {
      down.lastAck = down.info.transferred;
      this.send({ type: FileMsg.Ack, id, received: down.info.transferred });
    }
    this.sample(down);
    this.emit(down);
  }

  private onComplete(id: string, hash: Uint8Array) {
    const down = this.downloads.get(id);
    if (!down || isFinal(down.info.status)) return;
    if (down.info.transferred !== down.info.size) {
      this.send({ type: FileMsg.Ack, id, received: down.info.transferred });
      return;
    }
    const actual = down.hasher.digest();
    if (!equal(actual, hash)) {
      this.send({ type: FileMsg.Result, id, status: FileStatus.ChecksumMismatch, message: '' });
      this.finish(down, 'failed', statusText(FileStatus.ChecksumMismatch, ''));
      return;
    }
    this.flushParts(down);
    const blob = new Blob(down.blobs);
    down.blobs = [];
    this.send({ type: FileMsg.Result, id, status: FileStatus.Ok, message: '' });
    this.finish(down, 'completed');
    this.events.onDownloaded?.({ ...down.info }, blob);
  }

  private flushParts(down: Download) {
    if (down.parts.length === 0) return;
    down.blobs = [new Blob([...down.blobs, ...down.parts] as BlobPart[])];
    down.parts = [];
    down.partBytes = 0;
  }

  // ---- Shared -----------------------------------------------------------

  private onResult(id: string, status: FileStatusCode, message: string) {
    const t = this.get(id);
    if (!t || isFinal(t.info.status)) return;
    if (status === FileStatus.Ok) {
      if (t.info.direction === 'upload') {
        t.info.transferred = t.info.size;
        t.info.savedAs = message || undefined;
      }
      this.finish(t, 'completed');
    } else if (status === FileStatus.Cancelled) {
      this.finish(t, 'cancelled', 'Karşı taraf iptal etti');
    } else {
      this.finish(t, 'failed', statusText(status, message));
    }
  }

  private finish(t: Upload | Download, status: TransferStatus, error?: string) {
    t.info.status = status;
    t.info.speed = 0;
    t.info.eta = null;
    if (error) t.info.error = error;
    if ('generation' in t) t.generation++;
    if ('parts' in t && status !== 'completed') {
      t.parts = [];
      t.blobs = [];
    }
    this.emit(t);
  }

  private sample(t: Base) {
    const now = this.opts.now();
    t.samples.push({ t: now, bytes: t.info.transferred });
    while (t.samples.length > 2 && now - t.samples[0].t > 3000) t.samples.shift();
    const first = t.samples[0];
    const dt = (now - first.t) / 1000;
    if (dt >= 0.25) {
      t.info.speed = Math.max(0, (t.info.transferred - first.bytes) / dt);
      t.info.eta = t.info.speed > 0 ? (t.info.size - t.info.transferred) / t.info.speed : null;
    }
  }

  private newDownload(id: string, name: string, size: number): Download {
    return {
      info: this.newInfo(id, 'download', name, size),
      samples: [],
      hasher: new Blake3(),
      blobs: [],
      parts: [],
      partBytes: 0,
      lastAck: 0,
      offered: false,
    };
  }

  private newInfo(id: string, direction: 'upload' | 'download', name: string, size: number): TransferInfo {
    return { id, direction, name, size, transferred: 0, speed: 0, eta: null, status: 'pending' };
  }

  private get(id: string): Upload | Download | undefined {
    return this.uploads.get(id) ?? this.downloads.get(id);
  }

  private emit(t: Base) {
    this.events.onUpdate?.({ ...t.info });
  }

  private send(m: FileMessage) {
    this.events.send(encodeFileMessage(m));
  }
}

function isFinal(s: TransferStatus) {
  return s === 'completed' || s === 'failed' || s === 'cancelled';
}

function equal(a: Uint8Array, b: Uint8Array) {
  if (a.length !== HASH_BYTES || b.length !== HASH_BYTES) return false;
  for (let i = 0; i < HASH_BYTES; i++) if (a[i] !== b[i]) return false;
  return true;
}

/** FileSource over a browser File. */
export function fileSource(file: File): FileSource {
  return {
    name: file.name,
    size: file.size,
    read: async (offset, length) => new Uint8Array(await file.slice(offset, offset + length).arrayBuffer()),
  };
}

/** FileSource over bytes in memory (tests, pasted data). */
export function bytesSource(name: string, bytes: Uint8Array): FileSource {
  return { name, size: bytes.length, read: async (o, l) => bytes.slice(o, o + l) };
}
