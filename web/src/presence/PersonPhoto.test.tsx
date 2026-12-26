import { act, cleanup, render, screen, waitFor } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";

const personPhotos = vi.fn();
const personPhotoUrl = vi.fn();
vi.mock("../api/client", () => ({ api: { personPhotos: (ids: string[]) => personPhotos(ids) } }));
vi.mock("../api/tus", () => ({ personPhotoUrl: (...args: unknown[]) => personPhotoUrl(...args) }));

import { PersonFace, PersonPhoto } from "./PersonPhoto";

afterEach(() => { cleanup(); });
const id = (n: number) => `00000000-0000-4000-8000-00000000000${n}`;

it("asks once for everyone on screen, shows photos where there are some and initials otherwise (T-968)", async () => {
  personPhotos.mockResolvedValue([{ userId: id(1), version: "v1" }]);
  personPhotoUrl.mockResolvedValue("blob:one");
  const view = render(<><PersonPhoto userId={id(1)}><b>AA</b></PersonPhoto><PersonPhoto userId={id(1).replace(/-/g, "")}><b>AA</b></PersonPhoto>
    <PersonPhoto userId={id(2)}><b>BB</b></PersonPhoto><PersonPhoto userId="guest:7"><b>GG</b></PersonPhoto><PersonPhoto userId={null}><b>NN</b></PersonPhoto></>);
  expect(screen.getAllByText("AA")).toHaveLength(2);
  await waitFor(() => expect(view.container.querySelectorAll("img[src='blob:one']")).toHaveLength(2));
  expect(screen.queryByText("AA")).toBeNull();
  expect(["BB", "GG", "NN"].every((text) => screen.getByText(text))).toBe(true);
  expect(personPhotos.mock.calls).toEqual([[[id(1), id(2)]]]);
  expect(personPhotoUrl.mock.calls).toEqual([[id(1), "v1", 96]]);
});

it("keeps the initials when the photos cannot be read, and asks again later (T-968)", async () => {
  vi.useFakeTimers();
  try {
    personPhotos.mockReset().mockRejectedValueOnce(new Error("offline")).mockResolvedValue([{ userId: id(3), version: "v3" }]);
    personPhotoUrl.mockResolvedValue("blob:three");
    const view = render(<PersonPhoto userId={id(3)}><b>CC</b></PersonPhoto>);
    await act(() => vi.advanceTimersByTimeAsync(1_000));
    expect(personPhotos).toHaveBeenCalledTimes(1);
    expect(screen.getByText("CC")).toBeTruthy();
    await act(() => vi.advanceTimersByTimeAsync(31_000));
    expect(personPhotos).toHaveBeenCalledTimes(2);
    expect(view.container.querySelector("img[src='blob:three']")).toBeTruthy();
  } finally { vi.useRealTimers(); }
});

it("puts initials before a name for someone without a photo, unseen by screen readers (T-969)", () => {
  const view = render(<PersonFace userId={null} name="Lê Hoàng Anh" />);
  const face = view.container.querySelector(".bc-person-face")!;
  expect([face.textContent, face.getAttribute("aria-hidden"), face.hasAttribute("data-tone")]).toEqual(["LA", "true", true]);
});
