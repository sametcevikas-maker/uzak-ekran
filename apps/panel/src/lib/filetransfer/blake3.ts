/**
 * Incremental BLAKE3 (default hash mode, 32-byte output). The file protocol hashes
 * transfers chunk by chunk, since a file can be larger than memory and WebCrypto
 * has no BLAKE3. Mirrors the agent's UzakEkran.Agent.FileTransfer/Blake3.cs; both
 * follow the BLAKE3 reference implementation and are checked against the official
 * test vectors (tests/filetransfer.test.mjs).
 */

export const BLAKE3_BYTES = 32;

const BLOCK_LEN = 64;
const CHUNK_LEN = 1024;
const CHUNK_START = 1;
const CHUNK_END = 2;
const PARENT = 4;
const ROOT = 8;

const IV = new Uint32Array([
  0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19,
]);

/** A node waiting to be compressed: a chunk's last block or a parent. */
interface Output {
  cv: Uint32Array;
  block: Uint32Array;
  counter: number;
  blockLen: number;
  flags: number;
}

/**
 * The BLAKE3 compression function. Writes the 16-word result to `out`.
 * `counter` is a chunk index, far below 2^53, so it is split into two words here.
 */
function compress(cv: Uint32Array, m: Uint32Array, counter: number, blockLen: number, flags: number, out: Uint32Array) {
  let m0 = m[0], m1 = m[1], m2 = m[2], m3 = m[3], m4 = m[4], m5 = m[5], m6 = m[6], m7 = m[7];
  let m8 = m[8], m9 = m[9], m10 = m[10], m11 = m[11], m12 = m[12], m13 = m[13], m14 = m[14], m15 = m[15];
  let s0 = cv[0], s1 = cv[1], s2 = cv[2], s3 = cv[3], s4 = cv[4], s5 = cv[5], s6 = cv[6], s7 = cv[7];
  let s8 = IV[0], s9 = IV[1], s10 = IV[2], s11 = IV[3];
  let s12 = counter >>> 0, s13 = Math.floor(counter / 0x100000000) >>> 0, s14 = blockLen, s15 = flags;

  for (let r = 0; r < 7; r++) {
    // Columns: g(0,4,8,12) g(1,5,9,13) g(2,6,10,14) g(3,7,11,15).
    s0 = (s0 + s4 + m0) | 0; s12 ^= s0; s12 = (s12 >>> 16) | (s12 << 16);
    s8 = (s8 + s12) | 0; s4 ^= s8; s4 = (s4 >>> 12) | (s4 << 20);
    s0 = (s0 + s4 + m1) | 0; s12 ^= s0; s12 = (s12 >>> 8) | (s12 << 24);
    s8 = (s8 + s12) | 0; s4 ^= s8; s4 = (s4 >>> 7) | (s4 << 25);

    s1 = (s1 + s5 + m2) | 0; s13 ^= s1; s13 = (s13 >>> 16) | (s13 << 16);
    s9 = (s9 + s13) | 0; s5 ^= s9; s5 = (s5 >>> 12) | (s5 << 20);
    s1 = (s1 + s5 + m3) | 0; s13 ^= s1; s13 = (s13 >>> 8) | (s13 << 24);
    s9 = (s9 + s13) | 0; s5 ^= s9; s5 = (s5 >>> 7) | (s5 << 25);

    s2 = (s2 + s6 + m4) | 0; s14 ^= s2; s14 = (s14 >>> 16) | (s14 << 16);
    s10 = (s10 + s14) | 0; s6 ^= s10; s6 = (s6 >>> 12) | (s6 << 20);
    s2 = (s2 + s6 + m5) | 0; s14 ^= s2; s14 = (s14 >>> 8) | (s14 << 24);
    s10 = (s10 + s14) | 0; s6 ^= s10; s6 = (s6 >>> 7) | (s6 << 25);

    s3 = (s3 + s7 + m6) | 0; s15 ^= s3; s15 = (s15 >>> 16) | (s15 << 16);
    s11 = (s11 + s15) | 0; s7 ^= s11; s7 = (s7 >>> 12) | (s7 << 20);
    s3 = (s3 + s7 + m7) | 0; s15 ^= s3; s15 = (s15 >>> 8) | (s15 << 24);
    s11 = (s11 + s15) | 0; s7 ^= s11; s7 = (s7 >>> 7) | (s7 << 25);

    // Diagonals: g(0,5,10,15) g(1,6,11,12) g(2,7,8,13) g(3,4,9,14).
    s0 = (s0 + s5 + m8) | 0; s15 ^= s0; s15 = (s15 >>> 16) | (s15 << 16);
    s10 = (s10 + s15) | 0; s5 ^= s10; s5 = (s5 >>> 12) | (s5 << 20);
    s0 = (s0 + s5 + m9) | 0; s15 ^= s0; s15 = (s15 >>> 8) | (s15 << 24);
    s10 = (s10 + s15) | 0; s5 ^= s10; s5 = (s5 >>> 7) | (s5 << 25);

    s1 = (s1 + s6 + m10) | 0; s12 ^= s1; s12 = (s12 >>> 16) | (s12 << 16);
    s11 = (s11 + s12) | 0; s6 ^= s11; s6 = (s6 >>> 12) | (s6 << 20);
    s1 = (s1 + s6 + m11) | 0; s12 ^= s1; s12 = (s12 >>> 8) | (s12 << 24);
    s11 = (s11 + s12) | 0; s6 ^= s11; s6 = (s6 >>> 7) | (s6 << 25);

    s2 = (s2 + s7 + m12) | 0; s13 ^= s2; s13 = (s13 >>> 16) | (s13 << 16);
    s8 = (s8 + s13) | 0; s7 ^= s8; s7 = (s7 >>> 12) | (s7 << 20);
    s2 = (s2 + s7 + m13) | 0; s13 ^= s2; s13 = (s13 >>> 8) | (s13 << 24);
    s8 = (s8 + s13) | 0; s7 ^= s8; s7 = (s7 >>> 7) | (s7 << 25);

    s3 = (s3 + s4 + m14) | 0; s14 ^= s3; s14 = (s14 >>> 16) | (s14 << 16);
    s9 = (s9 + s14) | 0; s4 ^= s9; s4 = (s4 >>> 12) | (s4 << 20);
    s3 = (s3 + s4 + m15) | 0; s14 ^= s3; s14 = (s14 >>> 8) | (s14 << 24);
    s9 = (s9 + s14) | 0; s4 ^= s9; s4 = (s4 >>> 7) | (s4 << 25);

    // Message permutation: 2, 6, 3, 10, 7, 0, 4, 13, 1, 11, 12, 5, 9, 14, 15, 8.
    const t0 = m2, t1 = m6, t2 = m3, t3 = m10, t4 = m7, t5 = m0, t6 = m4, t7 = m13;
    const t8 = m1, t9 = m11, t10 = m12, t11 = m5, t12 = m9, t13 = m14, t14 = m15, t15 = m8;
    m0 = t0; m1 = t1; m2 = t2; m3 = t3; m4 = t4; m5 = t5; m6 = t6; m7 = t7;
    m8 = t8; m9 = t9; m10 = t10; m11 = t11; m12 = t12; m13 = t13; m14 = t14; m15 = t15;
  }

  // Uint32Array stores the low 32 bits, so the signed intermediates are fine.
  out[0] = s0 ^ s8; out[1] = s1 ^ s9; out[2] = s2 ^ s10; out[3] = s3 ^ s11;
  out[4] = s4 ^ s12; out[5] = s5 ^ s13; out[6] = s6 ^ s14; out[7] = s7 ^ s15;
  out[8] = s8 ^ cv[0]; out[9] = s9 ^ cv[1]; out[10] = s10 ^ cv[2]; out[11] = s11 ^ cv[3];
  out[12] = s12 ^ cv[4]; out[13] = s13 ^ cv[5]; out[14] = s14 ^ cv[6]; out[15] = s15 ^ cv[7];
}

function readWords(bytes: Uint8Array, offset: number, words: Uint32Array) {
  for (let i = 0; i < 16; i++) {
    const p = offset + i * 4;
    words[i] = (bytes[p] | (bytes[p + 1] << 8) | (bytes[p + 2] << 16) | (bytes[p + 3] << 24)) >>> 0;
  }
}

export class Blake3 {
  // Chaining values of completed subtrees; 54 levels cover 2^64 bytes.
  private readonly cvStack = new Uint32Array(54 * 8);
  private cvStackLen = 0;
  // Current chunk.
  private readonly cv = new Uint32Array(8);
  private readonly block = new Uint8Array(BLOCK_LEN);
  private blockLen = 0;
  private blocksCompressed = 0;
  private chunkCounter = 0;
  private finished = false;
  // Scratch.
  private readonly words = new Uint32Array(16);
  private readonly state = new Uint32Array(16);

  constructor() {
    this.startChunk();
  }

  /** Adds bytes to the hash. */
  update(data: Uint8Array): this {
    if (this.finished) throw new Error('Blake3: update after digest');
    let i = 0;
    while (i < data.length) {
      if (this.chunkLength() === CHUNK_LEN) {
        // The chunk is full and more input follows, so it is not the last one.
        const chunkCv = this.chainingValue(this.chunkOutput());
        const totalChunks = this.chunkCounter + 1;
        this.addChunkChainingValue(chunkCv, totalChunks);
        this.chunkCounter = totalChunks;
        this.startChunk();
      }
      const take = Math.min(CHUNK_LEN - this.chunkLength(), data.length - i);
      this.updateChunk(data, i, take);
      i += take;
    }
    return this;
  }

  /** Returns the 32-byte hash. The hasher cannot be used afterwards. */
  digest(): Uint8Array {
    if (this.finished) throw new Error('Blake3: digest called twice');
    this.finished = true;
    let output = this.chunkOutput();
    for (let i = this.cvStackLen - 1; i >= 0; i--) {
      output = parentOutput(this.cvStack.subarray(i * 8, i * 8 + 8), this.chainingValue(output));
    }
    compress(output.cv, output.block, 0, output.blockLen, output.flags | ROOT, this.state);
    const out = new Uint8Array(BLAKE3_BYTES);
    for (let i = 0; i < 8; i++) {
      const w = this.state[i];
      out[i * 4] = w & 0xff;
      out[i * 4 + 1] = (w >>> 8) & 0xff;
      out[i * 4 + 2] = (w >>> 16) & 0xff;
      out[i * 4 + 3] = (w >>> 24) & 0xff;
    }
    return out;
  }

  private chunkLength() {
    return BLOCK_LEN * this.blocksCompressed + this.blockLen;
  }

  private startFlag() {
    return this.blocksCompressed === 0 ? CHUNK_START : 0;
  }

  private startChunk() {
    this.cv.set(IV);
    this.block.fill(0);
    this.blockLen = 0;
    this.blocksCompressed = 0;
  }

  private updateChunk(data: Uint8Array, offset: number, length: number) {
    const end = offset + length;
    while (offset < end) {
      if (this.blockLen === BLOCK_LEN) {
        // The block is full and more input follows, so it is not the chunk's last.
        readWords(this.block, 0, this.words);
        compress(this.cv, this.words, this.chunkCounter, BLOCK_LEN, this.startFlag(), this.state);
        this.cv.set(this.state.subarray(0, 8));
        this.blocksCompressed++;
        this.block.fill(0);
        this.blockLen = 0;
      }
      const take = Math.min(BLOCK_LEN - this.blockLen, end - offset);
      this.block.set(data.subarray(offset, offset + take), this.blockLen);
      this.blockLen += take;
      offset += take;
    }
  }

  private chunkOutput(): Output {
    const block = new Uint32Array(16);
    readWords(this.block, 0, block);
    return {
      cv: this.cv.slice(),
      block,
      counter: this.chunkCounter,
      blockLen: this.blockLen,
      flags: this.startFlag() | CHUNK_END,
    };
  }

  private chainingValue(o: Output): Uint32Array {
    compress(o.cv, o.block, o.counter, o.blockLen, o.flags, this.state);
    return this.state.slice(0, 8);
  }

  private addChunkChainingValue(chunkCv: Uint32Array, totalChunks: number) {
    // Each trailing zero bit of the chunk count is a subtree that is now complete.
    let cv = chunkCv;
    while (totalChunks % 2 === 0) {
      this.cvStackLen--;
      cv = this.chainingValue(parentOutput(this.cvStack.subarray(this.cvStackLen * 8, this.cvStackLen * 8 + 8), cv));
      totalChunks /= 2;
    }
    this.cvStack.set(cv, this.cvStackLen * 8);
    this.cvStackLen++;
  }
}

function parentOutput(left: Uint32Array, right: Uint32Array): Output {
  const block = new Uint32Array(16);
  block.set(left, 0);
  block.set(right, 8);
  return { cv: IV, block, counter: 0, blockLen: BLOCK_LEN, flags: PARENT };
}

export function toHex(bytes: Uint8Array): string {
  let s = '';
  for (let i = 0; i < bytes.length; i++) s += bytes[i].toString(16).padStart(2, '0');
  return s;
}
