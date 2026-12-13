import { cleanup, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";

const organisationTiles = vi.fn();
vi.mock("../../api/organisationTiles", () => ({ organisationTiles: () => organisationTiles() }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });
const { default: AppsPage } = await import("./AppsPage");

describe("organisation tiles (P-CHAT-15)", () => {
  it("lists the organisation's tiles as links that open in a new tab", async () => {
    organisationTiles.mockResolvedValue([{ id: "t1", name: "Payroll", url: "https://payroll.example/", description: "Pay slips", iconUrl: null }]);
    render(<AppsPage />);
    const link = await screen.findByRole("link", { name: "Open Payroll in a new tab" });
    expect(link.getAttribute("href")).toBe("https://payroll.example/");
    expect(link.getAttribute("target")).toBe("_blank");
    expect(link.getAttribute("rel")).toContain("noopener");
    expect(screen.getByRole("heading", { name: "Your organisation's apps" })).toBeTruthy();
  });

  it("shows nothing when BlueAdmin fails, and the page still works", async () => {
    organisationTiles.mockRejectedValue(new Error("down"));
    render(<AppsPage />);
    await Promise.resolve();
    expect(screen.queryByRole("heading", { name: "Your organisation's apps" })).toBeNull();
    expect(screen.getByRole("button", { name: /Incoming webhook/ })).toBeTruthy();
  });
});
