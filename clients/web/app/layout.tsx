import type { Metadata, Viewport } from "next";
import { Overpass, Overpass_Mono } from "next/font/google";
import localFont from "next/font/local";
import { AppShell } from "@/components/app-shell";
import { IdentityProvider } from "@/lib/client/identity";
import { authMode } from "@/lib/server/config";
import "./globals.css";

// Overpass (Highway Gothic lineage, signage lettering) for everything; its mono for ids, keys and the developer panel.
// next/font self-hosts both: no request leaves for a font service at run time.
const overpass = Overpass({ subsets: ["latin", "latin-ext"], variable: "--font-overpass", display: "swap" });
const overpassMono = Overpass_Mono({ subsets: ["latin"], variable: "--font-overpass-mono", display: "swap" });
// Overpass has no taka sign (৳, U+09F3): a self-hosted subset of Noto Sans Bengali with only that glyph (OFL,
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

export const viewport: Viewport = {
  themeColor: "#070c22",
  colorScheme: "dark",
};

// The auth mode is read from the environment at request time, so one image serves both modes.
export const dynamic = "force-dynamic";

export default function RootLayout({ children }: LayoutProps<"/">) {
  return (
    <html lang="en" className={`${overpass.variable} ${overpassMono.variable} ${taka.variable} h-full antialiased`}>
      <body className="min-h-full font-sans">
        <a
          href="#main"
          className="sr-only focus:not-sr-only focus:absolute focus:left-4 focus:top-4 focus:z-50 focus:rounded-md focus:bg-porcelain focus:px-4 focus:py-2 focus:font-bold focus:text-midnight"
        >
          Skip to content
        </a>
        <IdentityProvider mode={authMode()}>
          <AppShell>{children}</AppShell>
        </IdentityProvider>
      </body>
    </html>
  );
}
