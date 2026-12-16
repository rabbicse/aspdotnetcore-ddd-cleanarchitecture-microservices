import type { Metadata, Viewport } from "next";
import { AppHeader } from "@/components/app-header";
import { IdentityProvider } from "@/lib/client/identity";
import { authMode } from "@/lib/server/config";
import "./globals.css";

export const metadata: Metadata = {
  title: { default: "Taka Wallet", template: "%s · Taka Wallet" },
  description: "Web client for the digital-wallet showcase: KYC onboarding, wallet, transfers and withdrawals.",
};

export const viewport: Viewport = {
  themeColor: [
    { media: "(prefers-color-scheme: light)", color: "#f6f5f1" },
    { media: "(prefers-color-scheme: dark)", color: "#121411" },
  ],
};

// The auth mode is read from the environment at request time, so one image serves both modes.
export const dynamic = "force-dynamic";

export default function RootLayout({ children }: LayoutProps<"/">) {
  return (
    <html lang="en" className="h-full antialiased">
      <body className="flex min-h-full flex-col font-sans">
        <a
          href="#main"
          className="sr-only focus:not-sr-only focus:absolute focus:left-4 focus:top-4 focus:z-50 focus:rounded-lg focus:bg-surface focus:px-4 focus:py-2"
        >
          Skip to content
        </a>
        <IdentityProvider mode={authMode()}>
          <AppHeader />
          <main id="main" className="mx-auto w-full max-w-5xl flex-1 px-4 py-8 sm:px-6">
            {children}
          </main>
          <footer className="mx-auto w-full max-w-5xl px-4 pb-8 text-xs text-muted sm:px-6">
            A showcase client: amounts are demo money in BDT; nothing here moves real funds.
          </footer>
        </IdentityProvider>
      </body>
    </html>
  );
}
