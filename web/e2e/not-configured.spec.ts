import { expect, test } from "@playwright/test";

test("does not offer a sign-in path until BlueID is configured", async ({ page }) => {
  await page.goto("/");

  await expect(page.getByRole("heading", { name: "BlueID is not set up yet" })).toBeVisible();
  await expect(page.getByText("Sign-in is unavailable until an administrator configures it.")).toBeVisible();
  await expect(page.getByRole("button", { name: "Sign in with BlueID" })).toHaveCount(0);
});
