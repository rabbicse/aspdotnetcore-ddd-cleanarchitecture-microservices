import type { Metadata, Viewport } from "next";
import { Hanken_Grotesk, Overpass_Mono } from "next/font/google";
import localFont from "next/font/local";
import { cookies } from "next/headers";
import { AppShell } from "@/components/app-shell";
import { IdentityProvider } from "@/lib/client/identity";
import { authMode } from "@/lib/server/config";
import { parseTheme, themeColors, themeCookie } from "@/lib/theme";
import "./globals.css";

// Hanken Grotesk for everything (its digits all have one width, so amounts line up); Overpass Mono for ids, keys and
// the developer panel. next/font self-hosts both: no request leaves for a font service at run time.
const hanken = Hanken_Grotesk({ subsets: ["latin", "latin-ext"], variable: "--font-hanken", display: "swap" });
const overpassMono = Overpass_Mono({ subsets: ["latin"], variable: "--font-overpass-mono", display: "swap" });
// Hanken Grotesk has no taka sign (৳, U+09F3): a self-hosted subset of Noto Sans Bengali with only that glyph (OFL,
// app/fonts/OFL.txt) draws it, second in --font-sans, instead of whatever system face the browser falls back to.
const taka = localFont({
  src: [
    { path: "./fonts/noto-sans-bengali-taka-400.woff2", weight: "400" },
    { path: "./fonts/noto-sans-bengali-taka-700.woff2", weight: "700" },
    { path: "./fonts/noto-sans-bengali-taka-800.woff2", weight: "800" },
  ],
  variable: "--font-taka",
  display: "swap",
  adjustFontFallback: false,
  declarations: [{ prop: "unicode-range", value: "U+09F3" }],
});

export const metadata: Metadata = {
  title: { default: "Digital Wallet", template: "%s · Digital Wallet" },
  description: "Web client for the digital-wallet showcase: KYC onboarding, wallet, transfers and withdrawals.",
};

const storedTheme = async () => parseTheme((await cookies()).get(themeCookie)?.value);

/** The browser's own chrome and form controls follow the chosen theme, or the device when nothing is chosen. */
export async function generateViewport(): Promise<Viewport> {
  const theme = await storedTheme();
  return theme === "system"
    ? {
        colorScheme: "light dark",
        themeColor: [
          { media: "(prefers-color-scheme: light)", color: themeColors.light },
          { media: "(prefers-color-scheme: dark)", color: themeColors.dark },
        ],
      }
    : { colorScheme: theme, themeColor: themeColors[theme] };
}

// The auth mode is read from the environment at request time, so one image serves both modes.
export const dynamic = "force-dynamic";

export default async function RootLayout({ children }: LayoutProps<"/">) {
  const theme = await storedTheme();
  return (
    <html lang="en" data-theme={theme === "system" ? undefined : theme} className={`${hanken.variable} ${overpassMono.variable} ${taka.variable} h-full antialiased`}>
      <body className="min-h-full font-sans">
        <a
          href="#main"
          className="sr-only focus:not-sr-only focus:absolute focus:left-4 focus:top-4 focus:z-50 focus:rounded-ctl focus:bg-action focus:px-4 focus:py-2 focus:font-bold focus:text-on-action"
        >
          Skip to content
        </a>
        <IdentityProvider mode={authMode()}>
          <AppShell theme={theme}>{children}</AppShell>
        </IdentityProvider>
      </body>
    </html>
  );
}
