/// <reference lib="webworker" />
import { PROBE, liftFor, lightOf, type Touch } from "./cameraTouch";

/**
 * Touches up a camera's frames (T-989, docs/00 D151). Being fed by the camera and not by timers or animation frames, it keeps its pace
 * while the meeting's tab is in the background. Anything that goes wrong lets the frames through as they came.
 */

const VERTEX = `#version 300 es
in vec2 at; out vec2 uv;
void main() { uv = vec2(at.x, 1.0 - at.y); gl_Position = vec4(at * 2.0 - 1.0, 0.0, 1.0); }`;

// Softening: the average of twelve points around, each counting less the more its colour differs, so skin evens out while eyes, hair and
// outlines keep their edges. Brightening: each colour scaled by its own lightness to the power (lift - 1), so hues stay as they are.
const FRAGMENT = `#version 300 es
precision mediump float;
uniform sampler2D frame; uniform vec2 stride; uniform float lift; uniform bool soften;
in vec2 uv; out vec4 result;
const vec2 around[12] = vec2[12](vec2(0.5, 0.0), vec2(-0.25, 0.433), vec2(-0.25, -0.433), vec2(1.0, 0.0), vec2(0.707, 0.707), vec2(0.0, 1.0),
  vec2(-0.707, 0.707), vec2(-1.0, 0.0), vec2(-0.707, -0.707), vec2(0.0, -1.0), vec2(0.707, -0.707), vec2(0.25, -0.433));
void main() {
  vec3 own = texture(frame, uv).rgb;
  vec3 colour = own;
  if (soften) {
    float weights = 1.0;
    for (int i = 0; i < 12; i++) {
      vec3 near = texture(frame, uv + around[i] * stride).rgb;
      vec3 apart = near - own;
      float weight = exp(-dot(apart, apart) * 90.0);
      colour += near * weight;
      weights += weight;
    }
    colour /= weights;
  }
  float light = dot(colour, vec3(0.2126, 0.7152, 0.0722));
  result = vec4(colour * pow((light + 0.05) / 1.05, lift - 1.0), 1.0);
}`;

class Painter {
  private readonly canvas = new OffscreenCanvas(16, 16);
  private readonly gl: WebGL2RenderingContext;
  private readonly at: Record<"stride" | "lift" | "soften", WebGLUniformLocation | null>;

  constructor() {
    const gl = this.canvas.getContext("webgl2", { alpha: false, antialias: false, depth: false });
    if (!gl) throw new Error("no WebGL2");
    this.gl = gl;
    const program = gl.createProgram();
    for (const [type, source] of [[gl.VERTEX_SHADER, VERTEX], [gl.FRAGMENT_SHADER, FRAGMENT]] as const) {
      const shader = gl.createShader(type)!;
      gl.shaderSource(shader, source);
      gl.compileShader(shader);
      gl.attachShader(program, shader);
    }
    gl.bindAttribLocation(program, 0, "at");
    gl.linkProgram(program);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(program) ?? "shader");
    gl.useProgram(program);
    this.at = { stride: gl.getUniformLocation(program, "stride"), lift: gl.getUniformLocation(program, "lift"), soften: gl.getUniformLocation(program, "soften") };
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([0, 0, 2, 0, 0, 2]), gl.STATIC_DRAW); // one triangle over everything
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
    gl.bindTexture(gl.TEXTURE_2D, gl.createTexture());
    for (const side of [gl.TEXTURE_WRAP_S, gl.TEXTURE_WRAP_T]) gl.texParameteri(gl.TEXTURE_2D, side, gl.CLAMP_TO_EDGE);
    for (const filter of [gl.TEXTURE_MIN_FILTER, gl.TEXTURE_MAG_FILTER]) gl.texParameteri(gl.TEXTURE_2D, filter, gl.LINEAR);
  }

  paint(frame: VideoFrame, lift: number, soften: boolean): VideoFrame {
    const { gl, canvas } = this;
    if (gl.isContextLost()) throw new Error("WebGL context lost");
    const { displayWidth: width, displayHeight: height } = frame;
    // Another camera setting (T-748, a town hall's 1080p) can change the size in the middle of a call.
    if (canvas.width !== width || canvas.height !== height) {
      canvas.width = width;
      canvas.height = height;
      gl.viewport(0, 0, width, height);
    }
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, frame);
    const reach = Math.min(width, height) / 120;
    gl.uniform2f(this.at.stride, reach / width, reach / height);
    gl.uniform1f(this.at.lift, lift);
    gl.uniform1i(this.at.soften, soften ? 1 : 0);
    gl.drawArrays(gl.TRIANGLES, 0, 3);
    return new VideoFrame(canvas, { timestamp: frame.timestamp, ...(frame.duration === null ? {} : { duration: frame.duration }), alpha: "discard" });
  }
}

/** Follows the light a few times a second and moves the lift slowly, so the picture does not flicker when a hand goes past. */
class LightMeter {
  private readonly probe = new OffscreenCanvas(PROBE.width, PROBE.height).getContext("2d", { willReadFrequently: true });
  private frames = 0;
  private target = 1;
  lift: number | null = null;

  read(frame: VideoFrame): number {
    if (!this.probe) return 1;
    if (this.frames++ % 8 === 0) {
      this.probe.drawImage(frame, 0, 0, PROBE.width, PROBE.height);
      this.target = liftFor(lightOf(this.probe.getImageData(0, 0, PROBE.width, PROBE.height).data, PROBE.width, PROBE.height));
    }
    this.lift = this.lift === null ? this.target : this.lift + (this.target - this.lift) * 0.06;
    return this.lift;
  }
}

let touch: Touch = { brighten: false, soften: false };

async function run(readable: ReadableStream<VideoFrame>, writable: WritableStream<VideoFrame>): Promise<void> {
  const reader = readable.getReader();
  const writer = writable.getWriter();
  let painter: Painter | null = null;
  let meter: LightMeter | null = null;
  let broken = false;
  for (;;) {
    const { value: frame, done } = await reader.read();
    if (done) break;
    let out = frame;
    if (!broken) {
      try {
        meter = touch.brighten ? meter ?? new LightMeter() : null;
        const lift = meter?.read(frame) ?? 1;
        // Well lit and not softened: the camera's own frame goes on, untouched.
        if (touch.soften || lift < 0.985) out = (painter ??= new Painter()).paint(frame, lift, touch.soften);
      } catch (failure) {
        console.warn("camera touch-up failed", failure);
        broken = true;
        self.postMessage("failed");
      }
    }
    if (out !== frame) frame.close();
    await writer.write(out);
  }
  await writer.close();
}

self.onmessage = (event: MessageEvent<{ touch: Touch; readable?: ReadableStream<VideoFrame>; writable?: WritableStream<VideoFrame> }>) => {
  touch = event.data.touch;
  const { readable, writable } = event.data;
  if (readable && writable) void run(readable, writable).catch(() => undefined); // the camera or the call ended
};
