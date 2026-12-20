/**
 * End-to-end encrypted one-on-one calls (T-790; Microsoft Support "Use end-to-end encryption for Microsoft Teams calls", read 2026-12-20).
 *
 * Each person makes an ECDH P-256 key pair for the call and publishes the public half through the API; both derive the same AES-GCM
 * key from the shared secret (HKDF-SHA-256, salted with the call id). Every media frame is then encrypted before the browser
 * packetises it, so the node forwards frames it cannot read. The first bytes the node needs stay readable: the VP8 payload header
 * (10 bytes of a key frame, 3 of the others: key-frame bit, sizes) and the Opus TOC byte; they are bound to the ciphertext as
 * additional data. A frame is: clear prefix | ciphertext and tag | 12-byte IV | prefix length.
 *
 * The security code is 20 digits from SHA-256 over both public keys in a fixed order; the two people read it to each other.
 */

const IV_BYTES = 12;

/** How many leading bytes of a frame stay readable for the node. */
export function clearBytes(kind: "audio" | "video", key: boolean): number {
  return kind === "audio" ? 1 : key ? 10 : 3;
}

function base64(bytes: ArrayBuffer): string {
  let text = "";
  for (const byte of new Uint8Array(bytes)) text += String.fromCharCode(byte);
  return btoa(text);
}

function unbase64(text: string): Uint8Array<ArrayBuffer> {
  const raw = atob(text);
  const bytes = new Uint8Array(raw.length);
  for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i);
  return bytes;
}

export class E2eeSession {
  key: CryptoKey | null = null;
  code: string | null = null;
  private peer: string | null = null;
  private readonly listeners = new Set<() => void>();

  private constructor(private readonly callId: string, private readonly pair: CryptoKeyPair, readonly publicKey: string) {}

  static async create(callId: string): Promise<E2eeSession> {
    const pair = await crypto.subtle.generateKey({ name: "ECDH", namedCurve: "P-256" }, false, ["deriveBits"]);
    const spki = await crypto.subtle.exportKey("spki", pair.publicKey);
    return new E2eeSession(callId, pair, base64(spki));
  }

  /** Called when the key or code changes (the other person's key arrived). */
  onChange(listener: () => void): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  /** The other person's public key: agree the call's key and the security code. The same key again changes nothing. */
  async setPeer(publicKey: string): Promise<void> {
    if (publicKey === this.peer || publicKey === this.publicKey) return;
    this.peer = publicKey;
    const theirs = await crypto.subtle.importKey("spki", unbase64(publicKey), { name: "ECDH", namedCurve: "P-256" }, false, []);
    const secret = await crypto.subtle.deriveBits({ name: "ECDH", public: theirs }, this.pair.privateKey, 256);
    const material = await crypto.subtle.importKey("raw", secret, "HKDF", false, ["deriveKey"]);
    this.key = await crypto.subtle.deriveKey(
      { name: "HKDF", hash: "SHA-256", salt: new TextEncoder().encode(this.callId), info: new TextEncoder().encode("bluechat e2ee call") },
      material, { name: "AES-GCM", length: 128 }, false, ["encrypt", "decrypt"]);
    this.code = await securityCode(this.publicKey, publicKey);
    this.listeners.forEach((listener) => listener());
  }
}

/** 20 digits in five groups, the same on both sides whichever key is whose. */
export async function securityCode(a: string, b: string): Promise<string> {
  const [first, second] = [a, b].sort();
  const digest = new DataView(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(`${first}|${second}`)));
  const groups: string[] = [];
  for (let i = 0; i < 5; i++) groups.push(String(digest.getUint32(i * 4) % 10000).padStart(4, "0"));
  return groups.join(" ");
}

/** Encrypts one frame's bytes; the first `clear` bytes stay readable. */
export async function encryptFrame(key: CryptoKey, data: ArrayBuffer, clear: number): Promise<ArrayBuffer> {
  const bytes = new Uint8Array(data);
  const keep = Math.min(clear, bytes.length);
  const iv = crypto.getRandomValues(new Uint8Array(IV_BYTES));
  const sealed = new Uint8Array(await crypto.subtle.encrypt({ name: "AES-GCM", iv, additionalData: bytes.subarray(0, keep) }, key, bytes.subarray(keep)));
  const out = new Uint8Array(keep + sealed.length + IV_BYTES + 1);
  out.set(bytes.subarray(0, keep), 0);
  out.set(sealed, keep);
  out.set(iv, keep + sealed.length);
  out[out.length - 1] = keep;
  return out.buffer;
}

/** Decrypts one frame, or null when it is not ours or was altered. */
export async function decryptFrame(key: CryptoKey, data: ArrayBuffer): Promise<ArrayBuffer | null> {
  const bytes = new Uint8Array(data);
  if (bytes.length < IV_BYTES + 1 + 16) return null;
  const keep = bytes[bytes.length - 1]!;
  if (keep > bytes.length - IV_BYTES - 1 - 16) return null;
  const iv = bytes.subarray(bytes.length - 1 - IV_BYTES, bytes.length - 1);
  try {
    const plain = new Uint8Array(await crypto.subtle.decrypt({ name: "AES-GCM", iv, additionalData: bytes.subarray(0, keep) }, key,
      bytes.subarray(keep, bytes.length - 1 - IV_BYTES)));
    const out = new Uint8Array(keep + plain.length);
    out.set(bytes.subarray(0, keep), 0);
    out.set(plain, keep);
    return out.buffer;
  } catch {
    return null;
  }
}

interface EncodedFrame { data: ArrayBuffer; type?: string }

/**
 * A stream that encrypts (sending) or decrypts (receiving) encoded frames with the key `keyOf` gives at that moment. Without a key
 * nothing goes through: no frame leaves unencrypted, and none that cannot be read is shown.
 */
export function frameTransform(side: "send" | "receive", kind: "audio" | "video", keyOf: () => CryptoKey | null): TransformStream<EncodedFrame, EncodedFrame> {
  return new TransformStream<EncodedFrame, EncodedFrame>({
    async transform(frame, controller) {
      const key = keyOf();
      if (!key) return;
      const data = side === "send" ? await encryptFrame(key, frame.data, clearBytes(kind, frame.type === "key")) : await decryptFrame(key, frame.data);
      if (!data) return;
      frame.data = data;
      controller.enqueue(frame);
    },
  });
}
