import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { FilesPanel } from "./FilesPanel";

vi.mock("../../api/tus", () => ({ fileObjectUrl: vi.fn(() => new Promise(() => undefined)) }));
vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }) }));
afterEach(cleanup);

describe("files tab", () => {
  it("lists shared files with who sent them and switches to photos", () => {
    const onPhotosOnly = vi.fn();
    render(<FilesPanel photosOnly={false} onPhotosOnly={onPhotosOnly} onClose={vi.fn()} loading={false}
      files={[{ fileId: "f", name: "plan.pdf", size: 2048, contentType: "application/pdf", inline: true, author: "Ann", when: "today" }]} />);
    expect(screen.getByText("plan.pdf")).toBeTruthy();
    expect(screen.getByText("Ann · today")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "files.photos" }));
    expect(onPhotosOnly).toHaveBeenCalledWith(true);
  });

  it("says when nothing was shared", () => {
    render(<FilesPanel photosOnly={false} onPhotosOnly={vi.fn()} onClose={vi.fn()} loading={false} files={[]} />);
    expect(screen.getByText("files.none")).toBeTruthy();
  });
});
