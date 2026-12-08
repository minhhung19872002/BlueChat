import { cleanup, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const token = vi.fn();
vi.mock("../../api/apps", async (original) => ({ ...(await original<typeof import("../../api/apps")>()), appsApi: { token: (id: string) => token(id) } }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { AppTabFrame } = await import("./AppTabFrame");
const { ApiError } = await import("../../api/client");
const app = { id: "a1", name: "Tasks", contentUrl: "https://tasks.example.com/tab", validDomains: ["*.cdn.example.com"] };
const context = { user: { displayName: "Ann", loginHint: "ann@acme.test" }, tenant: { name: "Acme" }, team: { id: "t1", name: "Web" }, channel: { id: "c1", name: "General" } };

function show() {
  render(<AppTabFrame name="Our tasks" app={app} context={context} />);
  const frame = screen.getByTitle("Our tasks (app)") as HTMLIFrameElement;
  const target = frame.contentWindow!;
  const post = vi.spyOn(target, "postMessage").mockImplementation(() => undefined);
  const ask = (method: string, origin = "https://tasks.example.com", source: Window | null = target, id = 1) =>
    window.dispatchEvent(new MessageEvent("message", { data: { bluechat: 1, id, method }, origin, source }));
  return { frame, post, ask };
}

describe("app tab bridge (D87)", () => {
  it("frames the app's page in a sandbox", () => {
    const { frame } = show();
    expect(frame.getAttribute("src")).toBe("https://tasks.example.com/tab");
    expect(frame.getAttribute("sandbox")).toContain("allow-scripts");
    expect(frame.getAttribute("sandbox")).not.toContain("allow-top-navigation");
  });

  it("answers the frame's context and token to its own origin only", async () => {
    token.mockResolvedValue({ accessToken: "eyJ.tab", expiresAt: "2026-12-07T10:00:00Z" });
    const { post, ask } = show();
    ask("getContext");
    expect(post).toHaveBeenCalledWith(expect.objectContaining({ bluechat: 1, id: 1,
      result: expect.objectContaining({ team: { id: "t1", name: "Web" }, app: { id: "a1", name: "Tasks" }, locale: expect.any(String) }) }), "https://tasks.example.com");
    ask("getAuthToken", "https://eu.cdn.example.com", undefined, 2);
    await waitFor(() => expect(post).toHaveBeenCalledWith({ bluechat: 1, id: 2, result: { token: "eyJ.tab", expiresAt: "2026-12-07T10:00:00Z" } },
      "https://eu.cdn.example.com"));
    expect(token).toHaveBeenCalledWith("a1");
  });

  it("tells a page that asked for it when the theme changes, at its own origin only (D87)", async () => {
    document.documentElement.dataset.theme = "light";
    const { post, ask } = show();
    ask("onThemeChange", "https://evil.example.org", undefined, 7);
    ask("onThemeChange", "https://tasks.example.com", undefined, 8);
    expect(post).toHaveBeenCalledWith({ bluechat: 1, id: 8, result: { theme: "light" } }, "https://tasks.example.com");
    post.mockClear();
    document.documentElement.dataset.theme = "dark";
    await waitFor(() => expect(post).toHaveBeenCalledWith({ bluechat: 1, event: "themeChange", theme: "dark" }, "https://tasks.example.com"));
    expect(post).toHaveBeenCalledTimes(1);
  });

  it("stays silent for other origins, plain http and other windows; passes BlueChat's refusal on", async () => {
    token.mockRejectedValue(new ApiError(403, "app_sso_not_configured", "Not set up"));
    const { post, ask } = show();
    ask("getAuthToken", "https://evil.example.org");
    ask("getAuthToken", "http://tasks.example.com");
    ask("getAuthToken", "https://a.b.cdn.example.com");
    ask("getAuthToken", "https://tasks.example.com", window);
    await new Promise((resolve) => setTimeout(resolve, 10));
    expect(post).not.toHaveBeenCalled();
    expect(token).not.toHaveBeenCalled();
    ask("getAuthToken", "https://tasks.example.com", undefined, 7);
    await waitFor(() => expect(post).toHaveBeenCalledWith({ bluechat: 1, id: 7, error: { code: "app_sso_not_configured", message: "Not set up" } },
      "https://tasks.example.com"));
  });
});
