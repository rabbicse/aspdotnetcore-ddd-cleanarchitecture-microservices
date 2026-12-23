import type { Page } from "@playwright/test";
import { expect, test } from "./support";

// The header's System / Light / Dark switch: a choice repaints the page at once, is kept in a cookie so the next
// page load starts in it (the server draws the first paint), and System hands the choice back to the device.

/** The body's text colour: one light-dark() pair, so it tells which side of the palette is showing. */
const textColour = (page: Page) => page.evaluate(() => getComputedStyle(document.body).color);
const themeOf = (page: Page) => page.evaluate(() => document.documentElement.dataset.theme ?? "system");
const switchFor = (page: Page) => page.getByRole("group", { name: "Theme" });
/** The radios are visually hidden inside their icon labels (sr-only), so pick one from the keyboard: focus it, Space. */
async function pick(page: Page, name: "System" | "Light" | "Dark") {
  const radio = switchFor(page).getByRole("radio", { name });
  await radio.focus();
  await radio.press("Space");
  await expect(radio).toBeChecked();
}

test("the theme switch repaints the page and survives a reload", async ({ browser }) => {
  // The device asks for light: with nothing chosen, the page follows it.
  const context = await browser.newContext({ colorScheme: "light" });
  const page = await context.newPage();
  await page.goto("/");
  const themes = switchFor(page);
  await expect(themes.getByRole("radio", { name: "System" })).toBeChecked();
  expect(await themeOf(page)).toBe("system");
  const light = await textColour(page);

  // Dark, picked by hand, beats the device.
  await pick(page, "Dark");
  expect(await themeOf(page)).toBe("dark");
  const dark = await textColour(page);
  expect(dark).not.toBe(light);

  // A reload starts in the choice: the cookie reached the server.
  await page.reload();
  await expect(switchFor(page).getByRole("radio", { name: "Dark" })).toBeChecked();
  expect(await themeOf(page)).toBe("dark");
  expect(await textColour(page)).toBe(dark);

  // Light, picked by hand, is the same palette the light device showed.
  await pick(page, "Light");
  expect(await themeOf(page)).toBe("light");
  expect(await textColour(page)).toBe(light);

  // System forgets the choice: no cookie, and the page follows the device again, now asking for dark.
  await pick(page, "System");
  expect((await context.cookies()).some((cookie) => cookie.name === "wallet-theme")).toBe(false);
  await page.emulateMedia({ colorScheme: "dark" });
  await page.reload();
  await expect(switchFor(page).getByRole("radio", { name: "System" })).toBeChecked();
  expect(await themeOf(page)).toBe("system");
  expect(await textColour(page)).toBe(dark);

  await context.close();
});
