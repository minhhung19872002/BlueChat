/** Draws one emoji centred on a soft square and returns it as a PNG file, so a group chat can use an emoji as its image
 * (Microsoft: "upload an image or choose an illustration or emoji"). The PNG goes through the same upload and checks as
 * any picture. */
export async function emojiImage(emoji: string, background: string): Promise<File> {
  const size = 256;
  const canvas = document.createElement("canvas");
  canvas.width = size;
  canvas.height = size;
  const context = canvas.getContext("2d");
  if (!context) throw new Error("canvas_unavailable");
  context.fillStyle = background;
  context.fillRect(0, 0, size, size);
  context.font = `${Math.round(size * 0.62)}px "Segoe UI Emoji", "Apple Color Emoji", "Noto Color Emoji", sans-serif`;
  context.textAlign = "center";
  context.textBaseline = "middle";
  context.fillText(emoji, size / 2, size / 2 + size * 0.04);
  const blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, "image/png"));
  if (!blob) throw new Error("canvas_unavailable");
  return new File([blob], "chat-emoji.png", { type: "image/png" });
}

/** The colours of BlueChat's illustrations, by number from 1 (the same as the team avatars' in TeamsWorkspace.css). */
const ILLUSTRATION_COLORS: [string, string][] = [
  ["#ff4d4f", "#a8071a"], ["#ffc53d", "#d48806"], ["#73d13d", "#389e0d"], ["#36cfc9", "#08979c"], ["#40a9ff", "#096dd9"], ["#f759ab", "#c41d7f"],
  ["#9254de", "#531dab"], ["#a0785a", "#6b4a33"], ["#2f9e8f", "#16685d"], ["#8c8c8c", "#434343"], ["#597ef7", "#1d39c4"], ["#ff7a45", "#d4380d"],
];

/** Draws one of BlueChat's illustrations (its mark, an SVG, on its colour) as a PNG file for a group chat's image (T-004:
 * "choose an illustration"); it is uploaded like any picture. */
export async function illustrationImage(number: number, svg: SVGSVGElement): Promise<File> {
  const size = 256;
  const canvas = document.createElement("canvas");
  canvas.width = size;
  canvas.height = size;
  const context = canvas.getContext("2d");
  if (!context) throw new Error("canvas_unavailable");
  const [from, to] = ILLUSTRATION_COLORS[(number - 1) % ILLUSTRATION_COLORS.length]!;
  const gradient = context.createLinearGradient(0, 0, size, size);
  gradient.addColorStop(0, from);
  gradient.addColorStop(1, to);
  context.fillStyle = gradient;
  context.fillRect(0, 0, size, size);
  const mark = svg.cloneNode(true) as SVGSVGElement;
  mark.setAttribute("xmlns", "http://www.w3.org/2000/svg");
  mark.setAttribute("width", "140");
  mark.setAttribute("height", "140");
  mark.setAttribute("fill", "#ffffff");
  const image = new Image();
  image.src = `data:image/svg+xml;charset=utf-8,${encodeURIComponent(mark.outerHTML)}`;
  await image.decode();
  context.drawImage(image, (size - 140) / 2, (size - 140) / 2, 140, 140);
  const blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, "image/png"));
  if (!blob) throw new Error("canvas_unavailable");
  return new File([blob], "chat-illustration.png", { type: "image/png" });
}
