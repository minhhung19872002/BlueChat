// Screenshot a BlueChat page with Playwright (dev only). Copy into web/ (where playwright is installed) and run:
//   node shot.mjs <url> <out.png> [button name ...]
// Buttons are clicked in order by their accessible name (exact match) before the screenshot, e.g. "Người tham gia" "Bố cục".
import { chromium } from "playwright";

const [url, out, ...buttons] = process.argv.slice(2);
if (!url || !out) {
  console.error("usage: node shot.mjs <url> <out.png> [button name ...]");
  process.exit(2);
}

const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1280, height: 860 } });
// Vite may still be starting: retry the first load for up to 20 s.
for (let i = 0; i < 40; i++) {
  try {
    await page.goto(url);
    break;
  } catch {
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
}
await page.waitForTimeout(1000);
for (const name of buttons) {
  await page.getByRole("button", { name, exact: true }).first().click();
  await page.waitForTimeout(300);
}
await page.screenshot({ path: out });
await browser.close();
console.log(`saved ${out}`);
