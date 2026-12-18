import { describe, expect, it } from "vitest";
import { safeReturnTo, signInPath } from "./return-to";

describe("safeReturnTo", () => {
  it("keeps paths on this site, with their query", () => {
    expect(safeReturnTo("/wallet")).toBe("/wallet");
    expect(safeReturnTo("/operator?page=2#top")).toBe("/operator?page=2#top");
    expect(safeReturnTo(["/security", "/x"])).toBe("/security");
  });

  it("refuses anything that could leave the site", () => {
    for (const value of [
      "https://evil.example/",
      "//evil.example/x",
      "/\\evil.example",
      "\\\\evil.example",
      "javascript:alert(1)",
      "wallet",
      "/wal\nlet",
      "/a\\b",
      "",
      null,
      undefined,
    ]) {
      expect(safeReturnTo(value), String(value)).toBe("/");
    }
  });

  it("never returns to the sign-in pages themselves", () => {
    expect(safeReturnTo("/sign-in?returnTo=/wallet")).toBe("/");
    expect(safeReturnTo("/reset-password?token=chp_x")).toBe("/");
  });

  it("builds the sign-in link", () => {
    expect(signInPath("/wallet?x=1")).toBe("/sign-in?returnTo=%2Fwallet%3Fx%3D1");
    expect(signInPath("/")).toBe("/sign-in");
    expect(signInPath("https://evil.example")).toBe("/sign-in");
  });
});
