import { cleanup, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";

const api = { applied: vi.fn(), image: vi.fn() };
vi.mock("../api/meetingThemes", async (original) => ({ ...(await original<typeof import("../api/meetingThemes")>()), meetingThemesApi: api }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { themeStyle } = await import("../api/meetingThemes");
const { useMeetingTheme } = await import("./useMeetingTheme");
const { MeetingThemeHeader } = await import("./MeetingThemeHeader");

function Screen({ chat }: { chat: string }) {
  const theme = useMeetingTheme(chat);
  return <section aria-label="screen" style={themeStyle(theme) as React.CSSProperties | undefined}><MeetingThemeHeader theme={theme} /></section>;
}

describe("a meeting's theme on its screens (T-606)", () => {
  it("shows the brand image and logo and colours the buttons", async () => {
    api.applied.mockResolvedValue({ id: "t1", name: "Blue", color: "#1d4ed8", logo: true, image: true });
    api.image.mockImplementation(async (_id: string, kind: string) => `blob:${kind}`);
    render(<Screen chat="c1" />);
    const header = await screen.findByTestId("meeting-theme");
    expect([...header.querySelectorAll("img")].map((img) => img.getAttribute("src"))).toEqual(["blob:image", "blob:logo"]);
    expect(screen.getByLabelText("screen").style.getPropertyValue("--bc-primary")).toBe("#1d4ed8");
    expect(api.applied).toHaveBeenCalledWith("c1");
  });

  it("shows nothing when the meeting has no theme", async () => {
    api.applied.mockResolvedValue(null);
    render(<Screen chat="c2" />);
    await waitFor(() => expect(api.applied).toHaveBeenCalled());
    expect(screen.queryByTestId("meeting-theme")).toBeNull();
    expect(screen.getByLabelText("screen").style.getPropertyValue("--bc-primary")).toBe("");
  });
});
