/**
 * End-to-end encrypted one-on-one calls (T-790; Microsoft Support "Use end-to-end encryption for Microsoft Teams calls", read 2026-12-20).
 *
 * Each person makes an ECDH P-256 key pair for the call and publishes the public half through the API; both derive the same AES-GCM
 * key from the shared secret (HKDF-SHA-256, salted with the call id). Every media frame is then encrypted before the browser
 * packetises it, so the node forwards frames it cannot read. The first bytes the node needs stay readable: the VP8 payload header
 * (10 bytes of a key frame, 3 of the others: key-frame bit, sizes) and the Opus TOC byte; they are bound to the ciphertext as
 * additional data. A frame is: clear prefix | ciphertext and tag | 12-byte IV | key generation | prefix length.
 *
 * The security code is 20 digits from SHA-256 over both public keys in a fixed order; the two people read it to each other.
 *
 * An end-to-end encrypted meeting (T-791) uses a group key instead: the earliest of those in the meeting makes a random AES key, wraps it
 * for each of the others with the key it agrees with them (ECDH, HKDF info "wrap"), and hands it out through the API with a generation
 * number; whenever someone comes, goes or changes their key, it makes a new generation, so someone who left cannot read what follows.
 * Receivers keep the last few generations, so frames sent just before a change still decode.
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

/** How many key generations a receiver keeps. */
const KEPT_GENERATIONS = 3;

export interface GroupMember { userId: string; publicKey: string }

export class E2eeSession {
  code: string | null = null;
  /** The keys by generation; frames go out under <see cref="sendEpoch"/>. A one-on-one call has generation 0 only. */
  readonly keys = new Map<number, CryptoKey>();
  sendEpoch = 0;
  private peer: string | null = null;
  private readonly listeners = new Set<() => void>();

  private constructor(private readonly callId: string, private readonly pair: CryptoKeyPair, readonly publicKey: string) {}

  /** The key frames go out under, or null until there is one. */
  get key(): CryptoKey | null {
    return this.keys.get(this.sendEpoch) ?? null;
  }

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
    this.keys.set(0, await this.agree(publicKey, "bluechat e2ee call"));
    this.sendEpoch = 0;
    this.code = await securityCode(this.publicKey, publicKey);
    this.changed();
  }

  /** The AES-GCM key I agree with the holder of `publicKey`, for one use (`info`). */
  private async agree(publicKey: string, info: string): Promise<CryptoKey> {
    const theirs = await crypto.subtle.importKey("spki", unbase64(publicKey), { name: "ECDH", namedCurve: "P-256" }, false, []);
    const secret = await crypto.subtle.deriveBits({ name: "ECDH", public: theirs }, this.pair.privateKey, 256);
    const material = await crypto.subtle.importKey("raw", secret, "HKDF", false, ["deriveKey"]);
    return crypto.subtle.deriveKey(
      { name: "HKDF", hash: "SHA-256", salt: new TextEncoder().encode(this.callId), info: new TextEncoder().encode(info) },
      material, { name: "AES-GCM", length: 128 }, false, ["encrypt", "decrypt"]);
  }

  private changed(): void {
    this.listeners.forEach((listener) => listener());
  }

  private use(epoch: number, key: CryptoKey): void {
    this.keys.set(epoch, key);
    this.sendEpoch = Math.max(this.sendEpoch, epoch);
    for (const old of [...this.keys.keys()].sort((a, b) => a - b).slice(0, Math.max(0, this.keys.size - KEPT_GENERATIONS))) this.keys.delete(old);
    this.changed();
  }

  /** A new group key of generation `epoch`, mine to send with at once, wrapped for each of `others`. */
  async newGroupKey(epoch: number, others: GroupMember[]): Promise<{ userId: string; wrapped: string }[]> {
    const raw = crypto.getRandomValues(new Uint8Array(16));
    const wrapped = await Promise.all(others.map(async (member) => {
      const iv = crypto.getRandomValues(new Uint8Array(IV_BYTES));
      const sealed = new Uint8Array(await crypto.subtle.encrypt({ name: "AES-GCM", iv }, await this.agree(member.publicKey, "bluechat e2ee wrap"), raw));
      const out = new Uint8Array(IV_BYTES + sealed.length);
      out.set(iv, 0);
      out.set(sealed, IV_BYTES);
      return { userId: member.userId, wrapped: base64(out.buffer) };
    }));
    this.use(epoch, await crypto.subtle.importKey("raw", raw, "AES-GCM", false, ["encrypt", "decrypt"]));
    return wrapped;
  }

  /** The group key of generation `epoch` that the holder of `leaderKey` wrapped for me; false when it does not open. */
  async unwrap(epoch: number, leaderKey: string, wrapped: string): Promise<boolean> {
    if (this.keys.has(epoch)) return true;
    const bytes = unbase64(wrapped);
    try {
      const raw = await crypto.subtle.decrypt({ name: "AES-GCM", iv: bytes.subarray(0, IV_BYTES) }, await this.agree(leaderKey, "bluechat e2ee wrap"),
        bytes.subarray(IV_BYTES));
      this.use(epoch, await crypto.subtle.importKey("raw", raw, "AES-GCM", false, ["encrypt", "decrypt"]));
      return true;
    } catch {
      return false;
    }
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

/** Encrypts one frame's bytes under key generation `epoch`; the first `clear` bytes stay readable. */
export async function encryptFrame(key: CryptoKey, data: ArrayBuffer, clear: number, epoch = 0): Promise<ArrayBuffer> {
  const bytes = new Uint8Array(data);
  const keep = Math.min(clear, bytes.length);
  const iv = crypto.getRandomValues(new Uint8Array(IV_BYTES));
  const sealed = new Uint8Array(await crypto.subtle.encrypt({ name: "AES-GCM", iv, additionalData: bytes.subarray(0, keep) }, key, bytes.subarray(keep)));
  const out = new Uint8Array(keep + sealed.length + IV_BYTES + 2);
  out.set(bytes.subarray(0, keep), 0);
  out.set(sealed, keep);
  out.set(iv, keep + sealed.length);
  out[out.length - 2] = epoch & 0xff;
  out[out.length - 1] = keep;
  return out.buffer;
}

/** Decrypts one frame with the key of its generation, or null when it is not ours, its key is unknown or it was altered. */
export async function decryptFrame(keyOf: CryptoKey | ((epoch: number) => CryptoKey | null | undefined), data: ArrayBuffer): Promise<ArrayBuffer | null> {
  const bytes = new Uint8Array(data);
  const tail = IV_BYTES + 2;
  if (bytes.length < tail + 16) return null;
  const keep = bytes[bytes.length - 1]!;
  if (keep > bytes.length - tail - 16) return null;
  const key = typeof keyOf === "function" ? keyOf(bytes[bytes.length - 2]!) : keyOf;
  if (!key) return null;
  const iv = bytes.subarray(bytes.length - tail, bytes.length - 2);
  try {
    const plain = new Uint8Array(await crypto.subtle.decrypt({ name: "AES-GCM", iv, additionalData: bytes.subarray(0, keep) }, key,
      bytes.subarray(keep, bytes.length - tail)));
    const out = new Uint8Array(keep + plain.length);
    out.set(bytes.subarray(0, keep), 0);
    out.set(plain, keep);
    return out.buffer;
  } catch {
    return null;
  }
}

interface EncodedFrame { data: ArrayBuffer; type?: string }

/** The keys a transform uses at a given moment: the generation to send under, and every generation kept. */
export interface KeyRing { send: number; keys: Map<number, CryptoKey> }

/**
 * A stream that encrypts (sending) or decrypts (receiving) encoded frames with the keys `ring` gives at that moment. Without a key
 * nothing goes through: no frame leaves unencrypted, and none that cannot be read is shown.
 */
export function frameTransform(side: "send" | "receive", kind: "audio" | "video", ring: () => KeyRing): TransformStream<EncodedFrame, EncodedFrame> {
  return new TransformStream<EncodedFrame, EncodedFrame>({
    async transform(frame, controller) {
      const { send, keys } = ring();
      let data: ArrayBuffer | null;
      if (side === "send") {
        const key = keys.get(send);
        if (!key) return;
        data = await encryptFrame(key, frame.data, clearBytes(kind, frame.type === "key"), send);
      } else data = await decryptFrame((epoch) => keys.get(epoch), frame.data);
      if (!data) return;
      frame.data = data;
      controller.enqueue(frame);
    },
  });
}

/** The people of an encrypted meeting as the API shows them, enough to follow its group key. */
export interface KeyedCall {
  e2eeEpoch?: number;
  e2eeLeader?: string | null;
  participants: { userId: string; response: number; joinedAt: string | null; e2eeKey?: string | null; e2eeWrapped?: string | null }[];
}

/**
 * Follows an encrypted meeting's group key (T-791) as its people change. The earliest of those in it with a key leads: it makes a new
 * generation whenever the set of people and keys differs from the one it last handed out, and `publish` sends it. The others open the
 * generation wrapped for them.
 */
export class GroupKeys {
  private handedOut: string | null = null;
  private running: Promise<void> | null = null;
  private again: KeyedCall | null = null;

  constructor(private readonly session: E2eeSession, private readonly me: string,
    private readonly publish: (epoch: number, keys: { userId: string; wrapped: string }[]) => Promise<unknown>) {}

  follow(call: KeyedCall): Promise<void> {
    if (this.running) {
      this.again = call;
      return this.running;
    }
    this.running = this.step(call).finally(() => {
      this.running = null;
      const next = this.again;
      this.again = null;
      if (next) void this.follow(next);
    });
    return this.running;
  }

  private async step(call: KeyedCall): Promise<void> {
    const members = call.participants.filter((p) => p.response === 1 && p.e2eeKey)
      .sort((a, b) => (a.joinedAt ?? "").localeCompare(b.joinedAt ?? "") || a.userId.localeCompare(b.userId));
    const leader = members[0];
    if (!leader) return;
    if (leader.userId === this.me) {
      const set = members.map((m) => `${m.userId}:${m.e2eeKey}`).join("|");
      if (set === this.handedOut && call.e2eeLeader === this.me) return;
      const epoch = Math.max(call.e2eeEpoch ?? 0, ...this.session.keys.keys()) + 1;
      const wrapped = await this.session.newGroupKey(epoch, members.filter((m) => m.userId !== this.me).map((m) => ({ userId: m.userId, publicKey: m.e2eeKey! })));
      this.handedOut = set;
      await this.publish(epoch, wrapped).catch(() => { this.handedOut = null; });
      return;
    }
    const mine = call.participants.find((p) => p.userId === this.me);
    const holder = call.participants.find((p) => p.userId === call.e2eeLeader);
    if (call.e2eeEpoch && mine?.e2eeWrapped && holder?.e2eeKey) await this.session.unwrap(call.e2eeEpoch, holder.e2eeKey, mine.e2eeWrapped);
  }
}
