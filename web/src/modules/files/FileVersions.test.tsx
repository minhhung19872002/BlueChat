import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ApiError } from "../../api/errors";
import { FileVersions } from "./FileVersions";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string, values?: Record<string, unknown>) =>
  values?.number !== undefined ? `${key}:${String(values.number)}` : key, i18n: { language: "en" } }) }));
const { api } = vi.hoisted(() => ({ api: { fileVersions: vi.fn(), addFileVersion: vi.fn(), restoreFileVersion: vi.fn() } }));
vi.mock("../../api/client", () => ({ api }));
const { uploadFile, fileObjectUrl } = vi.hoisted(() => ({ uploadFile: vi.fn(), fileObjectUrl: vi.fn() }));
vi.mock("../../api/tus", () => ({ uploadFile, fileObjectUrl }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

const versions = [
  { id: "f1", version: 2, size: 10, contentType: "text/plain", by: "u1", at: "2026-12-07T08:00:00Z", current: true },
  { id: "v1", version: 1, size: 8, contentType: "text/plain", by: "u1", at: "2026-12-06T08:00:00Z", current: false },
];

describe("file versions", () => {
  it("uploads a new version where the file is and lists the versions newest first", async () => {
    uploadFile.mockResolvedValue("up1");
    api.addFileVersion.mockResolvedValue({});
    api.fileVersions.mockResolvedValue(versions);
    const changed = vi.fn();
    render(<FileVersions fileId="f1" name="report.txt" target={{ teamId: "t1", channelId: "c1" }} canEdit onChanged={changed} />);
    const file = new File(["new"], "report-v2.txt");
    fireEvent.change(screen.getByLabelText("files.newVersionOf"), { target: { files: [file] } });
    await waitFor(() => expect(api.addFileVersion).toHaveBeenCalledWith("f1", "up1", undefined));
    expect(uploadFile).toHaveBeenCalledWith({ teamId: "t1", channelId: "c1" }, file);
    expect(changed).toHaveBeenCalled();

    fireEvent.click(screen.getByRole("button", { name: "files.versions" }));
    const items = await screen.findAllByRole("listitem");
    expect(items.map((item) => item.querySelector("span")?.textContent)).toEqual(["files.versionCurrent:2", "files.versionNumber:1"]);
    fireEvent.click(screen.getByRole("button", { name: "files.restoreVersion" }));
    await waitFor(() => expect(api.restoreFileVersion).toHaveBeenCalledWith("f1", "v1", undefined));
  });

  it("asks for a reason where a DLP policy takes one, without sending the bytes again, and says why it was refused (BUG-343)", async () => {
    uploadFile.mockResolvedValue("up1");
    api.addFileVersion.mockRejectedValueOnce(new ApiError(422, "file_dlp_override_needed", "Give a reason.")).mockResolvedValueOnce({})
      .mockRejectedValueOnce(new ApiError(422, "file_dlp_blocked", "Not there."));
    const prompt = vi.spyOn(window, "prompt").mockReturnValue("for the team");
    render(<FileVersions fileId="f1" name="report.txt" target="chat1" canEdit />);
    const send = () => fireEvent.change(screen.getByLabelText("files.newVersionOf"), { target: { files: [new File(["new"], "v2.txt")] } });
    send();
    expect(await screen.findByText("files.versionSaved")).toBeTruthy();
    expect(api.addFileVersion).toHaveBeenLastCalledWith("f1", "up1", "for the team");
    expect(uploadFile).toHaveBeenCalledTimes(1);
    send();
    expect(await screen.findByText("Not there.")).toBeTruthy();
    expect(prompt).toHaveBeenCalledTimes(1);
    prompt.mockRestore();
  });

  it("lets a reader see and download versions but not change them", async () => {
    api.fileVersions.mockResolvedValue(versions);
    render(<FileVersions fileId="f1" name="report.txt" target="chat1" canEdit={false} />);
    expect(screen.queryByLabelText("files.newVersionOf")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "files.versions" }));
    expect(await screen.findAllByRole("button", { name: "files.downloadAction" })).toHaveLength(2);
    expect(screen.queryByRole("button", { name: "files.restoreVersion" })).toBeNull();
  });
});
