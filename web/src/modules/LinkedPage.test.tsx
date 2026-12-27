import { fireEvent, render, screen } from "@testing-library/react";
import { StrictMode, useState } from "react";
import { BrowserRouter, Link } from "react-router-dom";
import { describe, expect, it } from "vitest";
import { useLinkParams } from "./deepLink";
import { LinkedPage } from "./LinkedPage";

function Page() {
  const params = useLinkParams();
  const [chat] = useState(() => params?.get("c") ?? "none");
  return <p>open: {chat}</p>;
}

describe("LinkedPage", () => {
  it("follows a link pressed while the page is already open, again and again, and stays put without one (BUG-369)", () => {
    window.history.replaceState(null, "", "/chat?c=one");
    render(<StrictMode><BrowserRouter>
      <Link to="/chat?c=two">two</Link><Link to="/chat">bar</Link>
      <LinkedPage><Page /></LinkedPage>
    </BrowserRouter></StrictMode>);
    expect(screen.getByText("open: one")).toBeTruthy();
    fireEvent.click(screen.getByText("two"));
    expect(screen.getByText("open: two")).toBeTruthy();
    expect(window.location.search).toBe("");
    fireEvent.click(screen.getByText("bar"));
    expect(screen.getByText("open: two")).toBeTruthy();
    fireEvent.click(screen.getByText("two"));
    expect(screen.getByText("open: two")).toBeTruthy();
  });
});
