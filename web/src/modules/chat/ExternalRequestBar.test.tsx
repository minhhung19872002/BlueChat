import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ExternalRequestBar } from "./ExternalRequestBar";

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }));
afterEach(cleanup);

describe("a message request from another organisation (T-330)", () => {
  it("accepts at once when nothing looks wrong", () => {
    const onAnswer = vi.fn();
    render(<ExternalRequestBar state="pending" name="Ben" risk={false} onAnswer={onAnswer} />);
    expect(screen.queryByRole("alert")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.accept" }));
    expect(onAnswer).toHaveBeenCalledWith(false);
  });

  it("warns of possible impersonation and asks once more before accepting", () => {
    const onAnswer = vi.fn();
    render(<ExternalRequestBar state="pending" name="Acme IT" risk onAnswer={onAnswer} />);
    expect(screen.getByRole("alert").textContent).toContain("chat.externalRequest.risk");
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.accept" }));
    expect(onAnswer).not.toHaveBeenCalled();
    expect(screen.getByText("chat.externalRequest.confirm")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.acceptAnyway" }));
    expect(onAnswer).toHaveBeenCalledWith(false);
  });

  it("blocks in one step even when at risk", () => {
    const onAnswer = vi.fn();
    render(<ExternalRequestBar state="pending" name="Acme IT" risk onAnswer={onAnswer} />);
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.block" }));
    expect(onAnswer).toHaveBeenCalledWith(true);
  });

  it("offers to block and report when at risk (T-330)", async () => {
    const onAnswer = vi.fn();
    const onBlockAndReport = vi.fn(() => Promise.resolve());
    render(<ExternalRequestBar state="pending" name="Acme IT" risk onAnswer={onAnswer} onBlockAndReport={onBlockAndReport} />);
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.blockReport" }));
    expect(onBlockAndReport).toHaveBeenCalledOnce();
    expect(onAnswer).not.toHaveBeenCalled();
  });
});

describe("a chat request from a colleague (T-743)", () => {
  it("says it is a first chat and blocks without telling them", () => {
    const onAnswer = vi.fn();
    render(<ExternalRequestBar state="pending" name="Ann" risk={false} colleague onAnswer={onAnswer} />);
    expect(screen.getByText("chat.externalRequest.pendingColleague")).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.block" }));
    expect(onAnswer).toHaveBeenCalledWith(true);
  });
});

describe("a group chat request from outside (T-744)", () => {
  it("accepts or deletes", () => {
    const onAnswer = vi.fn(); const onDelete = vi.fn();
    render(<ExternalRequestBar state="pending" name="Launch" risk={false} onAnswer={onAnswer} onDelete={onDelete} />);
    expect(screen.getByText("chat.externalRequest.pendingGroup")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "chat.externalRequest.block" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.accept" }));
    expect(onAnswer).toHaveBeenCalledWith(false);
    // Delete asks first (T-844); cancelling goes back.
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.delete" }));
    expect(onDelete).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.cancel" }));
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.delete" }));
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.delete" }));
    expect(onDelete).toHaveBeenCalled();
  });

  it("offers Block and report beside Delete (T-844)", () => {
    const onBlockAndReport = vi.fn(() => Promise.resolve());
    render(<ExternalRequestBar state="pending" name="Launch" risk={false} onAnswer={vi.fn()} onDelete={vi.fn()} onBlockAndReport={onBlockAndReport} />);
    expect(screen.queryByRole("button", { name: "chat.externalRequest.blockReport" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.delete" }));
    expect(screen.getByRole("alertdialog", { name: "chat.externalRequest.deleteTitle" })).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "chat.externalRequest.blockReport" }));
    expect(onBlockAndReport).toHaveBeenCalled();
  });
});
