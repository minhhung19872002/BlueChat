import { cleanup, fireEvent, render, renderHook, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { defaultSettings } from "../../api/types";
import { useSession } from "../../store/session";
import { QUICK_REACTIONS, useQuickReactions } from "../chat/ChatMessageItem";
import { QuickReactionsSetting } from "./SettingsPage";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: Record<string, unknown>) => values?.emoji ? `${key}:${String(values.emoji)}` : key, i18n: { language: "en" } }), initReactI18next: { type: "3rdParty", init: () => undefined } }));
afterEach(() => { cleanup(); useSession.getState().clear(); });

describe("quick reactions (T-427)", () => {
  it("starts from the default six, removes one and goes back to the default", () => {
    const onChange = vi.fn();
    const { rerender } = render(<QuickReactionsSetting value={[]} onChange={onChange} />);
    expect(screen.getAllByRole("listitem")).toHaveLength(6);
    expect(screen.queryByRole("button", { name: "settings.quickReactionAdd" })).toBeNull(); // six is the most
    expect(screen.queryByRole("button", { name: "settings.quickReactionsReset" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "settings.quickReactionRemove:❤️" }));
    expect(onChange).toHaveBeenCalledWith(QUICK_REACTIONS.filter((emoji) => emoji !== "❤️"));
    rerender(<QuickReactionsSetting value={["🙏"]} onChange={onChange} />);
    expect(screen.getAllByRole("listitem")).toHaveLength(1);
    expect(screen.queryByRole("button", { name: "settings.quickReactionRemove:🙏" })).toBeNull(); // the last one stays
    expect(screen.getByRole("button", { name: "settings.quickReactionAdd" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "settings.quickReactionsReset" }));
    expect(onChange).toHaveBeenLastCalledWith([]);
  });

  it("offers my own quick reactions when I chose some", () => {
    expect(renderHook(() => useQuickReactions()).result.current).toEqual(QUICK_REACTIONS);
    useSession.getState().setMe({ userId: "u", tenantId: "t", tenantName: "T", displayName: "U", email: null, isGuest: false, permissions: [],
      settings: { ...defaultSettings, quickReactions: ["🙏", "🔥"] } });
    expect(renderHook(() => useQuickReactions()).result.current).toEqual(["🙏", "🔥"]);
  });

  it("gives them my skin tone where an emoji has one (T-430)", async () => {
    useSession.getState().setMe({ userId: "u", tenantId: "t", tenantName: "T", displayName: "U", email: null, isGuest: false, permissions: [],
      settings: { ...defaultSettings, skinTone: 3 } });
    const { result } = renderHook(() => useQuickReactions());
    await waitFor(() => expect(result.current[0]).toBe("👍🏽"));
    expect(result.current.slice(1)).toEqual(QUICK_REACTIONS.slice(1)); // no tone of their own
  });
});
