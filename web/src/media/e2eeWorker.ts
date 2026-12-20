/// <reference lib="webworker" />
import { frameTransform } from "./e2ee";

/**
 * The frame transforms of an end-to-end encrypted call (T-790) where the browser runs them in a worker (RTCRtpScriptTransform):
 * the call's key comes by message; each sender and receiver's frames go through frameTransform.
 */
let key: CryptoKey | null = null;

interface ScriptTransformer { readable: ReadableStream; writable: WritableStream; options: { side: "send" | "receive"; kind: "audio" | "video" } }

const scope = self as unknown as { onmessage: ((event: MessageEvent) => void) | null; onrtctransform: ((event: { transformer: ScriptTransformer }) => void) | null };
scope.onmessage = (event: MessageEvent<{ key: CryptoKey | null }>) => { key = event.data.key; };
scope.onrtctransform = (event) => {
  const { readable, writable, options } = event.transformer;
  void readable.pipeThrough(frameTransform(options.side, options.kind, () => key)).pipeTo(writable).catch(() => undefined);
};
