import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import "../../i18n";
import type { ChannelAutoAdd } from "../../api/types";

const save = vi.fn((_team: string, _channel: string, rule: ChannelAutoAdd) => Promise.resolve(rule));
vi.mock("../../api/client", () => ({ api: { channelAutoAdd: () => Promise.resolve({ newMembers: false, tagIds: ["duty"] }),
  teamTags: () => Promise.resolve([{ id: "duty", name: "Duty", members: [] }, { id: "sales", name: "Sales", members: [] }]),
  setChannelAutoAdd: (team: string, channel: string, rule: ChannelAutoAdd) => save(team, channel, rule) } }));
const { ChannelAutoAddSection } = await import("./ChannelAutoAddSection");
afterEach(cleanup);

it("adds new members of the team and people with a tag to the channel (T-1033)", async () => {
  const onSaved = vi.fn(() => Promise.resolve());
  render(<QueryClientProvider client={new QueryClient()}><ChannelAutoAddSection teamId="t" channelId="c" tagged onSaved={onSaved} /></QueryClientProvider>);
  expect((await screen.findByLabelText<HTMLInputElement>("People with the tag Duty")).checked).toBe(true);
  fireEvent.click(screen.getByLabelText("People with the tag Sales"));
  await waitFor(() => expect(onSaved).toHaveBeenCalled());
  expect(save).toHaveBeenCalledWith("t", "c", { newMembers: false, tagIds: ["duty", "sales"] });
  const everyone = screen.getByLabelText<HTMLInputElement>("Everyone new to the team (not guests)");
  await waitFor(() => expect(everyone.disabled).toBe(false));
  // Refused: it stays as it was, and says so.
  save.mockRejectedValueOnce(new Error("no"));
  fireEvent.click(everyone);
  expect((await screen.findByRole("alert")).textContent).toContain("wasn't saved");
  expect(everyone.checked).toBe(false);
});
