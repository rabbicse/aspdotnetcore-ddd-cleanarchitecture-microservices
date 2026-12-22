/**
 * The theme: "system" (the default: nothing is stored and the CSS follows the device), or the person's own choice of
 * "light" or "dark", kept in a cookie so the server draws the first paint in it (app/layout.tsx).
 */
export type Theme = "system" | "light" | "dark";

export const themes: readonly Theme[] = ["system", "light", "dark"];
export const themeCookie = "wallet-theme";

/** Anything that is not a stored choice means "system". */
export function parseTheme(value: string | null | undefined): Theme {
  return value === "light" || value === "dark" ? value : "system";
}

/** The Set-Cookie text for `document.cookie`: a year for a choice, gone for "system". */
export function themeCookieValue(theme: Theme): string {
  return theme === "system" ? `${themeCookie}=; path=/; max-age=0; samesite=lax` : `${themeCookie}=${theme}; path=/; max-age=31536000; samesite=lax`;
}

/** The page grounds, for the browser's own chrome (`theme-color`). Same values as --shell-1 in app/globals.css. */
export const themeColors = { light: "#0b4d3c", dark: "#051713" } as const;
