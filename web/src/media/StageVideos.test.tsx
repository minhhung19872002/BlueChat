import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
const { overview, objectUrl } = vi.hoisted(() => ({ overview: vi.fn(), objectUrl: vi.fn() }));
vi.mock("../api/client", () => ({ api: { filesOverview: (view: string) => overview(view) } }));
vi.mock("../api/tus", () => ({ fileObjectUrl: (id: string) => objectUrl(id) }));
afterEach(() => { cleanup(); vi.restoreAllMocks(); });
const { StageVideos, isStageVideo, STAGE_VIDEO_MAX_BYTES } = await import("./StageVideos");

const hit = (fileId: string, name: string, contentType: string, size = 1000) =>
  ({ fileId, name, size, contentType, messageId: "m", conversationId: "c", sequence: 1, teamId: null, channelId: null, sentAt: "", place: null });

describe("videos on a town hall's stage (T-821)", () => {
  it("offers MP4 videos from my files only, up to the size the page can load", () => {
    expect(isStageVideo(hit("a", "talk.mp4", "video/mp4"))).toBe(true);
    expect(isStageVideo(hit("b", "talk.webm", "video/webm"))).toBe(false);
    expect(isStageVideo(hit("c", "big.mp4", "video/mp4", STAGE_VIDEO_MAX_BYTES + 1))).toBe(false);
  });

  it("loads a chosen video, previews it and sends it live with its sound", async () => {
    overview.mockResolvedValue([hit("v1", "Welcome.mp4", "video/mp4"), hit("d1", "notes.pdf", "application/pdf")]);
    objectUrl.mockResolvedValue("blob:welcome");
    vi.spyOn(HTMLMediaElement.prototype, "play").mockResolvedValue(undefined);
    const onSend = vi.fn().mockResolvedValue(undefined);
    const onSound = vi.fn();
    const onStop = vi.fn().mockResolvedValue(undefined);
    const { rerender } = render(<StageVideos live={false} onSend={onSend} onStop={onStop} onSound={onSound} />);
    fireEvent.click(screen.getByRole("button", { name: "stageVideo.add" }));
    expect(overview).toHaveBeenCalledWith("recent");
    fireEvent.click(await screen.findByRole("button", { name: "Welcome.mp4" }));
    expect(screen.queryByRole("button", { name: "notes.pdf" })).toBeNull();
    const player = await screen.findByLabelText("stageVideo.player");
    expect(player.getAttribute("src")).toBe("blob:welcome");
    fireEvent.click(screen.getByRole("switch", { name: "stageVideo.live" }));
    await waitFor(() => expect(onSend).toHaveBeenCalledWith(player));
    await waitFor(() => expect(onSound).toHaveBeenCalledWith(true));

    rerender(<StageVideos live onSend={onSend} onStop={onStop} onSound={onSound} />);
    fireEvent.click(screen.getByRole("checkbox", { name: "stageVideo.sound" }));
    expect(onSound).toHaveBeenLastCalledWith(false);
    fireEvent.click(screen.getByRole("switch", { name: "stageVideo.live" }));
    expect(onStop).toHaveBeenCalled();
  });
});
