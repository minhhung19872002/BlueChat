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
