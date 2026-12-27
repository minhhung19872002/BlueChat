import { cleanup, render, screen } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";

vi.mock("../guest/GuestMeetPage", () => ({ GuestMeetPage: ({ webinarToken }: { webinarToken?: string }) => <p>{`joins with ${webinarToken}`}</p> }));
const { PresenterJoin } = await import("./PresenterJoin");
afterEach(cleanup);

it("takes a town hall's external presenter straight in with their own link (T-864)", () => {
  render(<MemoryRouter initialEntries={["/presenter/123456789012?t=secret"]}><Routes><Route path="/presenter/:code" element={<PresenterJoin />} /></Routes></MemoryRouter>);
  expect(screen.getByText("joins with secret")).toBeTruthy();
});
