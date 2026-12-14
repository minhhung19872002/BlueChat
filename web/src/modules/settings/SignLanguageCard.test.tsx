import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import "../../i18n";
import type { UserSettings } from "../../api/types";

const person = vi.fn((id: string) => Promise.resolve({ userId: id, displayName: id === "u1" ? "Lan Interpreter" : "Someone" }));
vi.mock("../../api/client", () => ({ api: { person: (id: string) => person(id) } }));
const people = vi.fn((_q: string) => Promise.resolve([{ userId: "u1", displayName: "Lan Interpreter" }, { userId: "u2", displayName: "Minh Signer" }]));
vi.mock("../../api/calls", () => ({ callsApi: { people: (q: string) => people(q) } }));
Object.defineProperty(window, "matchMedia", { writable: true, value: () => ({ matches: false, addListener: () => undefined, removeListener: () => undefined, addEventListener: () => undefined, removeEventListener: () => undefined }) });
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const { SignLanguageCard } = await import("./SignLanguageCard");

const show = (settings: Partial<UserSettings>, apply = vi.fn()) => {
  render(<QueryClientProvider client={new QueryClient()}><SignLanguageCard settings={settings as UserSettings} apply={apply} /></QueryClientProvider>);
  return apply;
};

describe("sign language settings (T-498)", () => {
  it("turns sign language mode on", () => {
    const apply = show({});
    fireEvent.click(screen.getByRole("switch", { name: "Sign language" }));
    expect(apply).toHaveBeenCalledWith({ signLanguage: true });
    expect(screen.getByText("No preferred signers yet.")).toBeTruthy();
  });

  it("adds a preferred signer found by name, and removes one by name", async () => {
    const apply = show({ signLanguage: true, preferredSigners: ["u1"] });
    expect(await screen.findByText("Lan Interpreter")).toBeTruthy();
    fireEvent.change(screen.getByLabelText("Add a signer"), { target: { value: "si" } });
    // Someone already chosen is not offered again.
    fireEvent.click(await screen.findByRole("button", { name: "Add Minh Signer" }, { timeout: 2000 }));
    expect(screen.queryByRole("button", { name: "Add Lan Interpreter" })).toBeNull();
    expect(apply).toHaveBeenCalledWith({ preferredSigners: ["u1", "u2"] });
    fireEvent.click(screen.getByRole("button", { name: "Remove Lan Interpreter" }));
    expect(apply).toHaveBeenLastCalledWith({ preferredSigners: [] });
  });
});
