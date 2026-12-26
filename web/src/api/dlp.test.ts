import { describe, expect, it, vi } from "vitest";
import { withDlpReason } from "./dlp";
import { ApiError } from "./errors";

describe("sending past a DLP policy (T-254)", () => {
  it("asks for a reason when the policy allows it and sends once more with it", async () => {
    const send = vi.fn().mockRejectedValueOnce(new ApiError(422, "dlp_override_needed", "Give a reason")).mockResolvedValueOnce("sent");
    const ask = vi.fn().mockReturnValue("  the client asked  ");
    await expect(withDlpReason(send, ask)).resolves.toBe("sent");
    expect(ask).toHaveBeenCalledWith("Give a reason");
    expect(send).toHaveBeenLastCalledWith("the client asked");
  });

  it("asks for a file as well (BUG-343)", async () => {
    const send = vi.fn().mockRejectedValueOnce(new ApiError(422, "file_dlp_override_needed", "Give a reason")).mockResolvedValueOnce("in");
    await expect(withDlpReason(send, () => "for the team")).resolves.toBe("in");
    expect(send).toHaveBeenLastCalledWith("for the team");
  });

  it("keeps it unsent without a reason, and never asks for other refusals", async () => {
    const needed = new ApiError(422, "dlp_override_needed", "Give a reason");
    await expect(withDlpReason(vi.fn().mockRejectedValue(needed), () => "  ")).rejects.toBe(needed);
    const blocked = new ApiError(422, "dlp_blocked", "Blocked");
    const ask = vi.fn();
    await expect(withDlpReason(vi.fn().mockRejectedValue(blocked), ask)).rejects.toBe(blocked);
    expect(ask).not.toHaveBeenCalled();
  });
});
