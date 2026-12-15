import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { useState } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { WebinarQuestion } from "../../api/webinars";
import { finished, RegistrationAnswer, RegistrationQuestionsEditor } from "./RegistrationQuestions";

vi.mock("react-i18next", () => ({
  useTranslation: () => ({ t: (key: string, values?: Record<string, unknown>) => (values ? `${key}:${Object.values(values).join(",")}` : key) }),
}));
afterEach(cleanup);

function Editor({ allowed, seen }: { allowed: string; seen: (q: WebinarQuestion[]) => void }) {
  const [questions, setQuestions] = useState<WebinarQuestion[]>([]);
  seen(questions);
  return <RegistrationQuestionsEditor questions={questions} onChange={setQuestions} allowed={allowed} />;
}

describe("a webinar's registration questions (T-648)", () => {
  it("adds standard questions as they are and custom ones as text, choices or yes/no", () => {
    let last: WebinarQuestion[] = [];
    render(<Editor allowed="AllQuestions" seen={(q) => { last = q; }} />);
    fireEvent.change(screen.getByRole("combobox", { name: "webinar.addStandard" }), { target: { value: "jobTitle" } });
    expect(screen.getByText("webinar.preset_jobTitle")).toBeTruthy();
    // A standard question is offered once.
    expect(screen.getByRole("combobox", { name: "webinar.addStandard" }).textContent).not.toContain("webinar.preset_jobTitle");
    fireEvent.click(screen.getByRole("button", { name: "webinar.addQuestion" }));
    fireEvent.change(screen.getByRole("textbox", { name: "webinar.questionLabel:2" }), { target: { value: " Team size " } });
    fireEvent.change(screen.getByRole("combobox", { name: "webinar.questionKind:2" }), { target: { value: "choice" } });
    fireEvent.change(screen.getByRole("textbox", { name: "webinar.choiceLabel:1" }), { target: { value: "1-10" } });
    expect(finished(last[1]!)).toBeNull();
    fireEvent.change(screen.getByRole("textbox", { name: "webinar.choiceLabel:2" }), { target: { value: " More " } });
    expect(last.map(finished)).toEqual([
      { id: last[0]!.id, label: "", required: false, preset: "jobTitle" },
      { id: last[1]!.id, label: "Team size", required: false, kind: "choice", choices: ["1-10", "More"] },
    ]);
  });

  it("offers only what the events policy allows", () => {
    render(<Editor allowed="DefaultAndPredefinedOnly" seen={() => undefined} />);
    expect(screen.getByText("webinar.questionsStandardOnly")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "webinar.addQuestion" })).toBeNull();
    expect(screen.getByRole("combobox", { name: "webinar.addStandard" })).toBeTruthy();
    cleanup();
    render(<Editor allowed="DefaultOnly" seen={() => undefined} />);
    expect(screen.getByText("webinar.questionsNone")).toBeTruthy();
    expect(screen.queryByRole("combobox", { name: "webinar.addStandard" })).toBeNull();
  });

  it("asks a choice or yes/no question with buttons and a standard one in the reader's language", () => {
    const onChange = vi.fn();
    render(<>
      <RegistrationAnswer question={{ id: "s", label: "Size", required: true, kind: "choice", choices: ["Small", "Big"] }} value="" onChange={onChange} />
      <RegistrationAnswer question={{ id: "n", label: "News", required: false, kind: "yesNo" }} value="no" onChange={vi.fn()} />
      <RegistrationAnswer question={{ id: "c", label: "City", required: false, preset: "city" }} value="" onChange={vi.fn()} />
    </>);
    fireEvent.click(screen.getByRole("radio", { name: "Big" }));
    expect(onChange).toHaveBeenCalledWith("Big");
    expect((screen.getByRole("radio", { name: "webinar.no" }) as HTMLInputElement).checked).toBe(true);
    expect(screen.getByRole("textbox", { name: "webinar.preset_city" })).toBeTruthy();
  });

  it("takes the organiser's legal terms and has registrants tick that they accept them (T-661)", () => {
    let last: WebinarQuestion[] = [];
    render(<Editor allowed="DefaultAndPredefinedOnly" seen={(q) => { last = q; }} />);
    fireEvent.change(screen.getByRole("combobox", { name: "webinar.addStandard" }), { target: { value: "legalTerms" } });
    expect(finished(last[0]!)).toBeNull();
    fireEvent.change(screen.getByRole("textbox", { name: "webinar.termsText" }), { target: { value: "  No resale.  " } });
    expect(finished(last[0]!)).toEqual({ id: last[0]!.id, label: "", required: false, preset: "legalTerms", terms: "No resale." });
    cleanup();
    const onChange = vi.fn();
    render(<RegistrationAnswer question={{ id: "t", label: "Legal terms", required: true, preset: "legalTerms", terms: "No resale." }} value="" onChange={onChange} />);
    expect(screen.getByText("No resale.")).toBeTruthy();
    fireEvent.click(screen.getByRole("checkbox", { name: "webinar.acceptTerms" }));
    expect(onChange).toHaveBeenCalledWith("yes");
  });
});
