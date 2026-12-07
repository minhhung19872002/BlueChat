// Prints the accessibility tree of a page after signing in (for writing a group's checks):
//   PASSWORD=… LOGIN=… PATH_=/chat WIDTH=1366 node accept/peek.mjs
import { signIn, base, sizes, launch } from './lib.mjs';
const size = process.env.WIDTH === '375' ? sizes[1] : sizes[0];
const page = await signIn(process.env.LOGIN ?? 'ana.nguyen@acme.test', size);
if (process.env.PATH_) await page.goto(base + '/' + process.env.PATH_);
await page.waitForTimeout(1500);
for (const step of (process.env.CLICK ?? '').split('|').filter(Boolean)) {
  const [role, name] = step.split('=');
  await page.getByRole(role, { name: new RegExp(name) }).first().click();
  await page.waitForTimeout(800);
}
console.log(await page.locator('body').ariaSnapshot());
await (await launch()).close();
