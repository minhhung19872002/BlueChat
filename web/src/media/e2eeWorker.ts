/// <reference lib="webworker" />
import { frameTransform, type KeyRing } from "./e2ee";

/**
 * The frame transforms of an end-to-end encrypted call (T-790) where the browser runs them in a worker (RTCRtpScriptTransform):
 * the call's keys come by message; each sender and receiver's frames go through frameTransform.
 */
let ring: KeyRing = { send: 0, keys: new Map() };

interface ScriptTransformer { readable: ReadableStream; writable: WritableStream; options: { side: "send" | "receive"; kind: "audio" | "video" } }

const scope = self as unknown as { onmessage: ((event: MessageEvent) => void) | null; onrtctransform: ((event: { transformer: ScriptTransformer }) => void) | null };
scope.onmessage = (event: MessageEvent<{ send: number; keys: [number, CryptoKey][] }>) => {
  ring = { send: event.data.send, keys: new Map(event.data.keys) };
};
scope.onrtctransform = (event) => {
  const { readable, writable, options } = event.transformer;
  void readable.pipeThrough(frameTransform(options.side, options.kind, () => ring)).pipeTo(writable).catch(() => undefined);
};
