---
name: Digital Wallet
description: B3 "Pine and mint" on the transit-line idea, the design system of the Digital Wallet showcase clients (web Next.js, mobile Flutter). Money moves like a metro network.
colors:
  # B3 "Pine and mint" (picked by the user on 2026-12-22). Light side; each has a "-dark" twin.
  page: "#F1F7F4"
  page-dark: "#08201A"
  card: "#FFFFFF"
  card-dark: "#0F2E26"
  raised: "#E3F0EA"
  raised-dark: "#173B32"
  field: "#F7FBF9"
  field-dark: "#0A231D"
  rule: "#D3E5DC"
  rule-dark: "#21493E"
  edge: "#6A8C7F"
  edge-dark: "#5F9A86"
  track: "#B9D3C8"
  track-dark: "#2C5A4D"
  fg: "#0F2A22"
  fg-dark: "#EEFAF5"
  fg-2: "#3A5A4E"
  fg-2-dark: "#C0E0D3"
  fg-3: "#4D6B60"
  fg-3-dark: "#8FB8A8"
  shell-1: "#0B4D3C"
  shell-1-dark: "#051713"
  shell-2: "#0E6B52"
  shell-2-dark: "#0A2A22"
  shell-fg: "#D3EDE2"
  shell-fg-dark: "#B5D8CA"
  shell-on: "#FFFFFF"
  shell-on-dark: "#5EE6B0"
  shell-on-fg: "#0B4D3C"
  shell-on-fg-dark: "#052219"
  action: "#0B6B50"
  action-dark: "#5EE6B0"
  on-action: "#FFFFFF"
  on-action-dark: "#052219"
  in-line: "#10966A"
  in-line-dark: "#34D39A"
  out-line: "#C77A00"
  out-line-dark: "#F5B03A"
  bank-line: "#2F7BD8"
  bank-line-dark: "#5AA6FF"
  id-line: "#8A55D6"
  id-line-dark: "#B08CFF"
  done-ground: "#D9F4E6"
  done-ground-dark: "#123A2E"
  done-text: "#0B4A33"
  done-text-dark: "#9DF0C9"
  wait-ground: "#FDEBC8"
  wait-ground-dark: "#3D2C10"
  wait-text: "#5A3600"
  wait-text-dark: "#FFD991"
  alert: "#C8283A"
  alert-dark: "#FF6B7A"
  alert-text: "#B3202C"
  alert-text-dark: "#FFA3AB"
  alert-ground: "#FDE3E5"
  alert-ground-dark: "#4A1A26"
typography:
  # B3: Hanken Grotesk for everything, Overpass Mono for machine strings. Web sizes; mobile sizes are in the prose.
  display:
    fontFamily: "Hanken Grotesk, Noto Sans Bengali (U+09F3 only), ui-sans-serif, system-ui, sans-serif"
    fontSize: "2.75rem"
    fontWeight: 800
    lineHeight: 1
    letterSpacing: "-0.035em"
  headline:
    fontFamily: "Hanken Grotesk, Noto Sans Bengali (U+09F3 only), ui-sans-serif, system-ui, sans-serif"
    fontSize: "1.875rem"
    fontWeight: 800
    lineHeight: 1.25
    letterSpacing: "-0.025em"
  title:
    fontFamily: "Hanken Grotesk, ui-sans-serif, system-ui, sans-serif"
    fontSize: "1.1875rem"
    fontWeight: 700
    lineHeight: 1.25
    letterSpacing: "-0.025em"
  body:
    fontFamily: "Hanken Grotesk, Noto Sans Bengali (U+09F3 only), ui-sans-serif, system-ui, sans-serif"
    fontSize: "0.9375rem"
    fontWeight: 400
    lineHeight: 1.625
  label:
    fontFamily: "Hanken Grotesk, ui-sans-serif, system-ui, sans-serif"
    fontSize: "0.8125rem"
    fontWeight: 600
    lineHeight: 1.25
  button:
    fontFamily: "Hanken Grotesk, ui-sans-serif, system-ui, sans-serif"
    fontSize: "0.9375rem"
    fontWeight: 700
    lineHeight: 1.25
  money-row:
    fontFamily: "Hanken Grotesk, Noto Sans Bengali (U+09F3 only), ui-sans-serif, system-ui, sans-serif"
    fontSize: "1.0625rem"
    fontWeight: 700
    lineHeight: 1.2
    fontFeature: "tnum"
  mono:
    fontFamily: "Overpass Mono, ui-monospace, Cascadia Mono, Menlo, Consolas, monospace"
    fontSize: "0.75rem"
    fontWeight: 400
    lineHeight: 1.35
    fontFeature: "tnum, liga 0, calt 0"
rounded:
  # B3: two radii carry almost everything (web --radius-card / --radius-ctl, mobile WalletRadii.card / .control).
  chip: "12px"
  control: "13px"
  tile: "16px"
  card: "20px"
  sheet: "24px"
  full: "9999px"
spacing:
  xs: "4px"
  sm: "8px"
  md: "16px"
  lg: "24px"
  xl: "32px"
components:
  # Web values; mobile values are in the prose. Light-side colours; each has its "-dark" twin.
  button-primary:
    backgroundColor: "{colors.action}"
    textColor: "{colors.on-action}"
    typography: "{typography.button}"
    rounded: "{rounded.control}"
    padding: "0 20px"
    height: "44px"
  button-primary-disabled:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.fg-3}"
  button-secondary:
    backgroundColor: "{colors.card}"
    textColor: "{colors.fg}"
    typography: "{typography.button}"
    rounded: "{rounded.control}"
    padding: "0 20px"
    height: "44px"
  button-secondary-hover:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.fg}"
  button-danger:
    backgroundColor: "transparent"
    textColor: "{colors.alert-text}"
    typography: "{typography.button}"
    rounded: "{rounded.control}"
    padding: "0 20px"
    height: "44px"
  button-danger-hover:
    backgroundColor: "{colors.alert-ground}"
    textColor: "{colors.alert-text}"
  button-ghost:
    backgroundColor: "transparent"
    textColor: "{colors.fg-2}"
    typography: "{typography.button}"
    rounded: "{rounded.control}"
    padding: "0 20px"
    height: "44px"
  button-ghost-hover:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.fg}"
  input:
    backgroundColor: "{colors.field}"
    textColor: "{colors.fg}"
    typography: "{typography.body}"
    rounded: "{rounded.control}"
    padding: "0 14px"
    height: "48px"
  panel:
    backgroundColor: "{colors.card}"
    textColor: "{colors.fg}"
    rounded: "{rounded.card}"
    padding: "20px"
  balance-card:
    # The middle stop of the 118deg gradient (#0B5E47, #0C7A66 60%, #16708C); see Balance card.
    backgroundColor: "#0C7A66"
    textColor: "#FFFFFF"
    typography: "{typography.display}"
    rounded: "{rounded.card}"
    padding: "24px"
  money-chip-in:
    # One per money; out / bank / id take their chip and chip icon colours from the Colors table.
    backgroundColor: "{colors.in-line}"
    textColor: "#FFFFFF"
    rounded: "{rounded.chip}"
    size: "40px"
  money-tile-in:
    # The in tile; out / bank / id take their tile colours from the Colors table.
    backgroundColor: "#D9F4E6"
    textColor: "#0B4A33"
    typography: "{typography.button}"
    rounded: "{rounded.tile}"
    padding: "12px 8px"
    height: "96px"
  badge-done:
    backgroundColor: "{colors.done-ground}"
    textColor: "{colors.done-text}"
    typography: "{typography.label}"
    rounded: "{rounded.full}"
    padding: "4px 10px"
  badge-waiting:
    backgroundColor: "{colors.wait-ground}"
    textColor: "{colors.wait-text}"
    typography: "{typography.label}"
    rounded: "{rounded.full}"
    padding: "4px 10px"
  badge-alert:
    backgroundColor: "{colors.alert-ground}"
    textColor: "{colors.alert-text}"
    typography: "{typography.label}"
    rounded: "{rounded.full}"
    padding: "4px 10px"
  badge-neutral:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.fg-2}"
    typography: "{typography.label}"
    rounded: "{rounded.full}"
    padding: "4px 10px"
  notice:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.fg}"
    typography: "{typography.body}"
    rounded: "{rounded.control}"
    padding: "12px 16px"
  reason:
    backgroundColor: "{colors.alert-ground}"
    textColor: "{colors.alert-text}"
    typography: "{typography.body}"
    rounded: "{rounded.control}"
    padding: "10px 14px"
  rail-item-active:
    backgroundColor: "{colors.shell-on}"
    textColor: "{colors.shell-on-fg}"
    rounded: "{rounded.control}"
    padding: "0 14px"
    height: "44px"
  tab-bar-active-pill:
    backgroundColor: "#D6F1E5"
    textColor: "{colors.shell-on-fg}"
    rounded: "{rounded.full}"
    height: "28px"
    width: "48px"
  theme-switch-selected:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.fg}"
    rounded: "{rounded.full}"
    size: "44px"
  developer-toggle:
    backgroundColor: "{colors.card}"
    textColor: "{colors.fg}"
    rounded: "{rounded.full}"
    padding: "0 16px"
    height: "48px"
---

# Design System: Digital Wallet

## Overview

**Creative North Star: "The Transit Line"** (B3 "Pine and mint"; the Midnight Transit look it grew from is retired)

Every operation is a metro line drawn in its money colour on a calm pine-and-mint ground. KYC, top-up, transfer and withdrawal each run as a line whose stations are the real backend states (Registered, Screening, Verified; Requested, Charging, Credited; Requested, Held, Screening, Posted; Requested, Held, Paying out, Paid). The customer watches the train reach its terminus; the engineer opens the developer panel and sees the calls and pushes that moved it. The system refuses the fintech default of a balance hero over a feed of rounded cards with a violet accent: numerals are the texture, lines are the ornament, and nothing glows.

The colours are B3 "Pine and mint" (see Colors): a mint-white or deep pine page, white or pine cards with a soft shadow, a pine shell, and one pine (light) or mint (dark) action colour. Four money colours are strictly assigned to what money does and own whole areas as flat tiles, and red appears only when something stopped. Type is Hanken Grotesk, a warm open grotesk, for everything in sentence case, with Overpass Mono for ids and keys. Density is a departures board: rows of chip, route, miniature line, amount, status and clock.

There are two themes, light and dark, with a System / Light / Dark switch (System by default). Web and mobile share the world, the inks, the type and the saga line; they differ where the platform asks (navigation, sheet versus dock, Material roles) and in a few recorded drifts (see Do's and Don'ts and the platform notes in Components).

**Key Characteristics:**
- Pine and mint in two lights; flat money tiles; only the balance card and the shell carry a gradient; soft card shadows, no glass, no glow.
- One action colour: pine in light, mint in dark.
- Four money colours with fixed meanings; red for alerts only.
- Hanken Grotesk everywhere in sentence case, Overpass Mono for machine strings, tabular figures for money and clocks.
- Lines bend only at 45 and 90 degrees; stations are circles on the line, the current one a larger pulsing ring.
- One outcome owns the panel at the terminus.

## Colors

**B3 "Pine and mint"**, picked by the user on 2026-12-22 from a canvas of rendered options (the mock-up is option B3
on that canvas). It replaces the earlier light/dark pair and the Midnight Transit enamel. Two full themes with the same
layout: light (pine on a mint-white page) and dark (mint on a deep pine page), chosen by a System / Light / Dark switch
in both clients; System is the default. Every pair below was checked for WCAG AA (text 4.5:1, large text and control
edges 3:1); `clients/web/lib/theme.test.ts` re-checks the web pairs from the stylesheet on every test run.

Web: every value is one `light-dark()` token in `clients/web/app/globals.css`, and components use only those tokens.
Mobile: the same roles and names in `clients/mobile/lib/core/ui/colors.dart`.

| Role | Light | Dark |
|---|---|---|
| page | #F1F7F4 | #08201A |
| page tint (very soft, top right only on web) | #DDEFE7 | #0E3A2F |
| card / raised / field | #FFFFFF / #E3F0EA / #F7FBF9 | #0F2E26 / #173B32 / #0A231D |
| rule / edge (3:1 control edge) / track | #D3E5DC / #6A8C7F / #B9D3C8 | #21493E / #5F9A86 / #2C5A4D |
| text / secondary / muted | #0F2A22 / #3A5A4E / #4D6B60 | #EEFAF5 / #C0E0D3 / #8FB8A8 |
| shadow | rgb(11 77 60 / 0.10) | rgb(0 0 0 / 0.35) |
| shell gradient (web rail and narrow top bar, phone header) | #0B4D3C to #0E6B52 | #051713 to #0A2A22 |
| shell text / strong | #D3EDE2 / #FFFFFF | #B5D8CA / #FFFFFF |
| shell active item ground / text | #FFFFFF / #0B4D3C | #5EE6B0 / #052219 |
| bottom tab bar active pill / text | #D6F1E5 / #0B4D3C | #5EE6B0 / #052219 |
| primary action / text on it | #0B6B50 / #FFFFFF | #5EE6B0 / #052219 |
| balance card (118deg, 0 / 60% / 100%) / text | #0B5E47, #0C7A66, #16708C / #FFFFFF | #5EE6B0, #3CCFD1, #5AA9EE / #04201A |

Money colours, each as tile / tile text / chip / chip icon / line (strokes) / money text:

| Money | Light | Dark |
|---|---|---|
| in (top-up, received) | #D9F4E6 / #0B4A33 / #10966A / #FFFFFF / #10966A / #0A7350 | #123A2E / #9DF0C9 / #34D39A / #062218 / #34D39A / #5FE3B0 |
| out (transfer sent) | #FDEBC8 / #5A3600 / #E59A12 / #2E1A00 / #C77A00 / #8A5300 | #3D2C10 / #FFD991 / #F5B03A / #2A1800 / #F5B03A / #FFC864 |
| bank (withdrawal) | #DCEBFB / #123E73 / #2F7BD8 / #FFFFFF / #2F7BD8 / #1F5FB0 | #142E4F / #A9D2FF / #5AA6FF / #04182F / #5AA6FF / #8EC2FF |
| id (KYC identity) | #EEE3FB / #43217A / #8A55D6 / #FFFFFF / #8A55D6 / #6C3BB8 | #2E1F4D / #D9C6FF / #B08CFF / #1A0B38 / #B08CFF / #C9AEFF |

| State | Light | Dark |
|---|---|---|
| done pill ground / text | #D9F4E6 / #0B4A33 | #123A2E / #9DF0C9 |
| waiting pill ground / text | #FDEBC8 / #5A3600 | #3D2C10 / #FFD991 |
| alert stroke / text / ground | #C8283A / #B3202C / #FDE3E5 | #FF6B7A / #FFA3AB / #4A1A26 |

On the shell (dark pine in both themes) the brand mark's four strokes and the Live dot use the bright money texts:
#5FE3B0 in, #FFC864 out, #8EC2FF bank, #C9AEFF identity. A QR code always sits on #FFFFFF.

### Named Rules
**The Flat Tile Rule.** Money tiles and chips are one flat colour each (tile-1 equals tile-2, chip-1 equals chip-2).
Only the balance card and the shell carry a gradient; the page is nearly flat (one very soft tint, no washes).

**The Owned Area Rule.** Each kind of money owns whole areas in its colour (tiles, rows, saga lines, the board):
green is money in, amber is transfer out, blue is withdrawal to a bank, plum is identity. A money colour never
decorates and never means something else.

**The Red Means Stopped Rule.** Red appears only for rejected, failed, declined and destructive.

**The Selected Tile Rule.** The selected Move money tile gets a 2px ring in its chip colour; unselected tiles have none.

## Typography

**Sans:** Hanken Grotesk for display, body and labels (web via `next/font/google` at every weight, mobile bundled at 400/500/600/700/800 as `HankenGrotesk`).
**Mono:** Overpass Mono for machine strings only: ids, keys, reason codes, paths, the developer panel (web `next/font/google`, mobile bundled at 400/600 as `OverpassMono`).
**Taka fallback:** Hanken Grotesk has no taka sign (U+09F3). Web: a self-hosted Noto Sans Bengali subset with only that glyph (400/700/800, `unicode-range: U+09F3`) sits second in `--font-sans`. Mobile: the bundled `TakaSign` family is the `fontFamilyFallback` of every style (`WalletFonts.fallback`).

**Character:** a warm, open grotesk set in sentence case. Hierarchy comes from size and weight, with tight negative tracking on the large sizes; there is no uppercase signage and no positive letter-spacing. Tokens: web `--font-sans` / `--font-mono` in `clients/web/app/globals.css` (fonts loaded in `app/layout.tsx`); mobile `WalletFonts`, `WalletText` and the `TextTheme` in `clients/mobile/lib/core/ui/theme.dart`.

### Hierarchy
- **Display** (800, line-height 1): the available balance, 2.75rem rising to 4rem from 640px at -0.035em; the arrival board amount, 2rem in transit and 2.5rem at the terminus, at -0.03em. Mobile: the balance is `displayMedium` 48/800 (-1.4), the operation screen amount `displaySmall` 38/800 (-1).
- **Headline** (800, 1.25, -0.025em): page titles, 1.875rem rising to 2.25rem from 640px; the sign-in frame title 2rem; the arrival board headline, 1.25rem in transit and 1.625rem at the terminus. Mobile: `headlineLarge` 30/800, `headlineMedium` 26/700, `headlineSmall` 23/700 for screen and dialog headings.
- **Title** (700, 1.25, -0.025em, 1.1875rem): panel titles (Move money, Live line, Security sections), the overview case names and the full wordmark (1.0625rem compact). Mobile: `titleLarge` 19/700 (app bar), `titleMedium` 16/600 (list titles), `titleSmall` 14.5/700.
- **Body** (400): 0.9375rem with relaxed leading (1.625) for page descriptions and detail, capped at 68 to 72ch; supporting text 0.875rem; captions and clocks 0.8125rem in `fg-3`. Mobile: `bodyLarge` 16 (1.45), `bodyMedium` 14.5 in `fg-2`, `bodySmall` 13 muted.
- **Label** (600, 0.8125rem to 0.875rem): field labels, chips, tabs, filters. Saga step names are 0.875rem 600 and drop to 0.75rem on a saga line narrower than 26rem. Mobile: `WalletText.label` 13/600, `labelMedium` 13/600 and `labelSmall` 12/600 muted.
- **Button** (700, 0.9375rem; Move money tiles 1rem 700). Mobile: `labelLarge` 15.5/700 (14.5 on text buttons).
- **Money row** (700, 1.0625rem, tabular): amounts in transfer, withdrawal and ledger rows. Mobile: `WalletText.money` 16/700.
- **Mono** (400, 0.75rem, Overpass Mono): `ShortId`, Idempotency-Key, X-Correlation-Id, traceparent, reason codes, kbd hints. Mobile: `WalletText.mono` 12.5 (1.35).

### Named Rules
**The Tabular Money Rule.** Money and clocks use tabular figures so they don't jitter as they update. Web: the `Money` component and every clock carry `tabular-nums` (the body itself does not). Mobile: only mono carries `tabularFigures` today; amounts in `WalletText.money` and the display styles are proportional (see drift).

**The Read-It-Letter-By-Letter Rule.** Mono text is read character by character: on Flutter it disables `liga` and `calt` (`WalletFonts.monoFeatures`), so `ff` in `offset` stays two letters.

**The Two Voices Rule.** Hanken Grotesk carries display, body and labels; Overpass Mono only machine strings. No third face, no system display face, and no system face for the taka sign.

**The Sentence Case Rule.** Headings, buttons, tabs and step names are in sentence case at their natural tracking; large sizes tighten (-0.025em to -0.035em), small sizes never get tracked out.

## Layout

**Web.** A left shell rail (15rem, the pine shell gradient) at 1024px and up; below that a sticky top bar with the compact wordmark and a fixed bottom tab bar. The main column, the top line and the footer use the full width beside the rail (no max width), with 16px side padding (32px from 640px, 48px from 1536px) and 24px to 28px vertical padding. Wide screens add columns instead of leaving margins: from 96rem of container width the wallet is three columns (balance, live line and ledger over two; transfers and withdrawals side by side; Move money in the third), the overview's case tiles go three across from 100rem, Security's sections go two across from 72rem (three from 140rem), and onboarding puts the status beside the documents from 80rem. Prose stays under 68 to 72ch inside its panel; the wide network map is held to 32rem tall and centred. Panels stack with a 24px gap. The main column is a container: at 60rem of container width the wallet's balance panel and live line sit side by side (0.9fr / 1.1fr), as do the overview's journey and case list (0.85fr / 1.15fr). The departures board row is a three-column grid on phones and a six-column grid (chip, route, compact line, amount 8rem, status 8.5rem, clock 4rem) from 768px. The network map swaps from the wide 1040 x 356 drawing to the tall 360 x 760 drawing below 640px, where the map panel also goes full bleed.

**Mobile.** Single column with 16px list padding and 20px panel padding. On tablets, every screen's content is held to a centred readable column of 720dp (`ContentWidth`); on a phone it changes nothing. The developer panel is a draggable bottom sheet.

**Rhythm.** 4px base; the reused steps are 4, 8, 12, 16, 24 and 32px. Touch targets are at least 44px for web buttons, 44px for web tabs, inputs and rail items, 64px for web bottom tabs, and 48dp on mobile.

### Named Rules
**The Fill The Screen Rule.** On web the layout fills the window and wide screens get more columns, never empty gutters; only prose is capped (68 to 72ch). On a Flutter tablet content stays in a 720dp column.

## Elevation & Depth

Soft and shallow. Cards are lifted off the page with one pine-tinted shadow and nothing else; depth is never built from glass, blur or glow. The page is nearly flat (one very soft tint at the top right on web), and colour, not depth, separates the shell, the balance card and the money tiles.

- **Card shadow** (every card and panel, the balance card included). Web `.card-shadow`: `0 1px 2px var(--shade), 0 10px 28px var(--shade)`. Mobile `cardShadow()`: one `BoxShadow` with blur 20 at offset (0, 8) in `shadow`.
- **Shadow colour** (`--shade` / `WalletColors.shadow`): light rgb(11 77 60 / 0.10), a pine tint rather than grey; dark rgb(0 0 0 / 0.35), since a tint disappears on deep pine.
- **Hover lift (web):** an unselected Move money tile gains `0 4px 14px var(--shade)` on hover (150ms). Overview case tiles don't lift; they ring.
- **Rings are not elevation:** the selected Move money tile and a hovered overview tile get a 2px `box-shadow` ring in their money colour (`0 0 0 2px`). It marks selection, not height.
- **Gradients:** only the balance card (118deg) and the shell (190deg) carry one. Tiles, chips, cards and buttons are flat.
- **Material elevation (mobile):** 0 everywhere, with a transparent surface tint (app bar, buttons, cards, dialogs, sheets, snack bars), so Material never adds its own shadow or tint. The one exception is the popup menu: elevation 8 in `shadow`, because it floats over content.
- **Overlays:** the docked developer panel, the bottom sheets, dialogs and the sticky bars are separated by a rule or their own fill, not by a heavier shadow.

### Named Rules
**The One Soft Shadow Rule.** One shadow recipe per platform, in the theme's shadow colour, on cards only. No stacked elevations, no coloured glows, no blur or glass. If a layer needs separating and isn't a card, draw a rule.

## Shapes

Soft and rounded, from two radii. Cards and panels (the balance card, the Live line, every `Card`, overview case tiles, the auth frame) use the card radius: web `--radius-card` 1.25rem (20px), mobile `WalletRadii.card` 20. Controls (buttons, inputs and selects, notices, the reason strip, rail items, skeleton rows, the developer panel's buttons, recovery codes, the QR frame) use the control radius: web `--radius-ctl` 0.8125rem (13px), mobile `WalletRadii.control` 13, which also shapes mobile snack bars, segmented buttons, the Move money tiles and the service alert. Between the two sit the web Move money tiles and the arrival board's coloured top (16px) and the money chip (12px web; on mobile 0.3 of its size, 12.6 at 42dp). Full pills: status badges, the theme switch and its options, the Developer toggle, the web bottom tab pill and the mobile tab and rail pills. Mobile only: dialogs, the date picker and the bottom sheet's top 24, popup menus 16, tooltips 8, checkboxes 5. Stations, trains, the Live dot and the mark's ring are circles. Line geometry is the signature form: every line, branch and icon bends only at 45 and 90 degrees, with round caps and joins. Web icons are drawn on a 24px grid with one 1.75 stroke in currentColor; mobile uses Material outlined icons at 22dp (24dp in the tab bar).

## Components

### Buttons
Flat, with one action colour.
- **Shape:** control radius (13px), 1px border, minimum height 44px web (`min-h-11`), 50dp mobile (`Size(64, 50)`; text buttons and icon buttons 48dp). Button type: web 0.9375rem 700 with 20px side padding; mobile `labelLarge` 15.5/700, 20dp side padding filled, 18dp outlined.
- **Primary:** the action fill (pine in light, mint in dark) with on-action text and no visible border. One per form or terminus. Web hover brightens it (`brightness-110`, 150ms); mobile presses with a 14% on-action overlay.
- **Focus:** the global 2px outline in `fg` at 2px offset (`shell-strong` on the shell).
- **Disabled:** primary drops to a raised fill with `fg-3` text on web and `raised` with muted text on mobile, so it stops reading as pressable. Outlined variants keep a `rule` border with `fg-3` text.
- **Secondary:** card fill, 1px `edge` border (mobile 1.25 `control`), `fg` text; hover fills raised.
- **Danger (web):** transparent, 1px `alert` border, `alert-text` label; hover fills alert ground. Destructive actions only. Mobile has no danger style; the one destructive text button colours its label `alertText`.
- **Ghost (web):** no border, `fg-2` text; hover `fg` on raised.
- **Busy:** a spinner joins the label (web 16px in currentColor, mobile `ButtonSpinner` 20dp in `fg`), the button disables and, on web, sets `aria-busy`.

### Status badges (pills)
A status in a word and a shape, never in colour alone.
- **Web (`Badge`, `StatusBadge`):** a full pill, no border, 4 x 10px padding, 0.8125rem 600, a glyph before the word. Done (Verified, Completed): done ground and text with a tick. Waiting (Pending, Screening, Settling, Payout pending): wait ground and text with a hollow 8px ring. Stopped (Rejected, Failed, Declined): alert ground and text with a cross. Neutral: raised ground, `fg-2`, no glyph. On a coloured area (the arrival board's top) the badge is `plain`: card ground, `fg` text, the same glyph.
- **Mobile (`StatusPill`):** a full pill, 4 x 10dp padding, 12.5/600 in the done, waiting or alert colours. The word carries the status; there is no glyph (see drift).

### Money chip and line chip
- **Money chip:** the flat square that says which money a card, row, tile or board is about: the money's chip colour with its chip icon colour, decorative (`aria-hidden` / `ExcludeSemantics`). Web `MoneyChip`: 40px, 12px radius, a 1.2rem icon; neutral areas (the ledger) use the shell green with white. Mobile `IconChip`: 42dp by default (38 in rows, 40 on Move money tiles, 52 on sign-in), radius 0.3 of its size, icon at 0.52; neutral is raised with `fg`. Icons: in a download arrow, out a north-east arrow, bank a bank, id a badge.
- **Line chip:** a small mark in a line's stroke colour, for where a chip would be too much. Web `LineChip`: a 20 x 6px pill (16px in the ledger, 14px in the journal), decorative; it leads ledger kinds, journal rows and the arrival board's footer. Mobile `LineChip`: a 10dp dot then the name (or the operation) in `WalletText.label` in the money text colour, with a "{line} line" semantics label; it heads the mobile Live line and the developer sheet's legend.

### Panels / Containers
- **Corner style:** the card radius, 20px on both platforms.
- **Background:** card (white in light, pine in dark).
- **Shadow strategy:** the one card shadow (Elevation & Depth).
- **Border:** none on web; mobile `Panel` (and the Material card theme) adds a 1px `rule` rim (see drift). A mobile panel whose operation stopped takes a 1.5 `alert` rim (the arrival board, the Live line).
- **Internal padding:** web 20px, 24px from 640px; mobile 20dp (Live line 16 x 14, `MoneyCard` 18). A titled web card has a 1.1875rem 700 title, led by its money chip when the card belongs to one money, with 16px below the header and any actions (a `fg-3` note) on the right. Mobile section titles sit above the card instead (`SectionTitle`, `titleLarge`, a header for screen readers).
- **Money card (mobile `MoneyCard`):** a panel whose top is a flat tile in its money's colours (alert ground with an alert square when it stopped) holding the chip and the heading in the tile text colour, with the rest on the card below.
- **Never nested:** a panel holds rows, notices, forms, tiles and boards; never another panel.

### Balance card
The one hero, and one of only two gradients. Web: `.balance-card`, the card radius and the card shadow, 118deg from #0B5E47 through #0C7A66 (60%) to #16708C in light and mint through cyan to sky in dark, with `balance-fg` text; padding 24px, 28 x 32px from 640px. It shows "Available balance" at display size, then Balance and On hold at 1.25rem bold, then the wallet's `ShortId` and when it opened at 0.875rem. A labelled region ("Balance"). Mobile `_Balance`: the same gradient, radius and shadow, padding 20/18/20/20; "Balance in BDT" as a label, the balance in `displayMedium` (scaled down rather than wrapped), then Available and On hold in `titleLarge`, and a note when money is held. Each figure has one semantics label (see drift on which figure leads).

### Inputs / Fields
- **Style:** web 48px tall (`min-h-12`), field fill, 1px `edge` border, control radius, 14px side padding, 1rem text; placeholder `fg-3`, hover border `fg-2`. Selects match, with a chevron in `fg-2`. Mobile: filled `field`, 1.25 `control` border, control radius, 16 x 17 padding; the label floats from `bodyLarge` muted to `bodyMedium` 600 in `fg`.
- **Label and help (web):** the label above in 0.875rem 600 `fg`; hint 0.8125rem `fg-3`, linked by `aria-describedby`.
- **Focus:** web border to `fg` plus a 2px `fg` outline at 1px offset. Mobile a 2dp border in the action colour (`selected`) (see drift).
- **Error:** web `alert` border, `aria-invalid`, the message in 0.8125rem `alert-text` after a 16px alert icon. Mobile `alert` border (2dp when focused), error text `bodySmall` 600 in `alertText`; a form-level error is `FormError`, an alert icon and the message, as a live region.
- **Disabled:** web 60% opacity; mobile a `rule` border.
- **Amounts:** typed in taka (label "Amount (৳)", decimal keyboard, placeholder 0.00), reported in poisha.

### Notices, reasons and service alerts
- **Notice (web):** control radius, 12 x 16px padding, 0.9375rem, a flat fill by tone with no border: raised for neutral, done for ok, wait for waiting, alert ground and text for errors. Icon (alert, check or info) then a bold title then the body. `role="alert"` for errors, `role="status"` otherwise.
- **Reason (web):** the backend's reason code. On the arrival board, a strip on alert ground with control radius, 10 x 14px padding: alert icon, "Reason" in 600, the code in mono, all in `alert-text`. Under a board row, the same line without the ground. On the Live line, "Stopped by {code}" with the code in mono `alert-text`.
- **Service alert (mobile):** `ServiceAlert`, alert ground, 1dp `alert` border, control radius, 14/12/14/14 padding, a 20dp alert icon, a `titleSmall` title in `alertText` ("The payout failed") and the reason in mono; one live region.

### Navigation
- **Shell rail (web, 1024px and up):** a 15rem column in the shell gradient (190deg). The wordmark at the top, then the pages as a list: each item 44px, control radius, 14px side padding, a 20px icon and the name at 1rem 600 in `shell-fg`. Hover: a 10% white wash and `shell-strong` text. Active: `shell-active` (white with pine text in light, mint with deep pine in dark) and `aria-current="page"`. At the bottom, the service status on a 10% white wash with the control radius: Live (a filled `mark-in` dot, the realtime socket is open) or Polling (a hollow ring), in a polite live region, the local time at 0.9375rem 600, and a 0.8125rem sentence.
- **Top bar (web):** below 1024px a shell-gradient strip with the compact wordmark and the compact Live/Polling status. On every width, a row on the page: Acting as select (or the signed-in identity and a secondary Sign out button; a primary Sign in link when signed out), the theme switch, and the Developer toggle.
- **Theme switch (web):** a fieldset legended "Theme", a full pill with a 1px `rule` border on card; three 44px round radios (System, Light, Dark) with icons; the checked one fills raised with `fg`. Mobile: an icon button that opens a popup menu of the same three choices, checked items.
- **Developer toggle (web):** a 48px full pill, 1px `rule` border on card with `fg` text; pressed, the action fill. `aria-pressed`, `aria-controls="dev-panel"`, titled with the backtick key; the label is screen-reader only below 640px.
- **Bottom tab bar (web, below 1024px):** fixed, card fill, a `rule` top edge; each tab at least 64px with a 20px icon in a 48 x 28px pill and a 0.75rem 600 label. Active: the pill fills `tab-on` (#D6F1E5 / mint) and the label is `fg`; others `fg-3`.
- **Header (mobile):** the app bar sits on the shell gradient with white text, and `BandedScroll` carries the shell colour on behind the screen heading (`headlineMedium`) and the top of the first card, which ends 56dp onto the page.
- **Tab bar (mobile, below 840dp):** `bar` fill (white / pine) with a `rule` top edge; each tab at least 48dp, a 24dp icon in a 60 x 32dp pill and a `WalletText.label` name. Selected: the pill fills `barSelected`, the icon turns filled, the label goes 700 in `fg`; the pill change animates over 220ms `easeOutExpo`, instantly with animations off. Each tab is a button with a selected state for screen readers.
- **Rail (mobile, 840dp and up):** the same tabs in a 104dp column on the shell colour (flat `headerEnd`, not the gradient), with the selected pill in `railSelected`.
- **Segmented control (mobile):** the history switch (Activity, Transfers, Withdrawals): 48dp, control radius, a `control` border, the selected segment in the action colour.

### Move money tiles
Three flat tiles in their money's colours: Top up (in), Send (out), Withdraw (bank), each with its money chip and name in button type in the tile text colour.
- **Web:** the tiles are the tabs of the Move money card, a WAI-ARIA tablist labelled "Move money": arrow keys, Home and End move between them; only the chosen form is mounted, and choosing a tab starts it afresh. 16px radius, three across with a 10px gap (16px from a 36rem card); stacked chip over name at least 96px tall, then from 36rem in a row with a 0.875rem 500 note ("From your card"). Selected: a 2px ring in the chip colour (`0 0 0 2px`); unselected tiles lift with `0 4px 14px var(--shade)` on hover (150ms).
- **Mobile:** `MoneyTileRow` of `MoneyTileButton`s that open the operation's screen: control radius, at least 56dp tall, chip (40dp) over the name; when a tile can't fit about eight characters (narrow screen, large text) each fills a row with the chip, the name and a chevron. A selected tile takes a 2dp ring in its chip colour. Each is a button with a selected state.

### Saga line (signature)
An operation drawn as a line whose stations are the saga's real states, in its money's line colour.
- **Full form (web):** stations spaced evenly with 7% kept free at each end; a 4px track in `track` for the way ahead and a 4px fill in the line colour for the part done, both round. Passed stations: 18px, filled in the line colour with a card-coloured tick. Current: a 24px card-cored ring with a 3px rim in the line colour and a slow pulse (1.8s, scale to 2.1, fading). Upcoming: 18px card core with a 3px `track` rim. Terminus reached: 24px filled with a tick. Labels sit above at 0.875rem 600 (0.75rem below 26rem of width): `fg` current and terminus, `fg-2` passed, `fg-3` upcoming.
- **Full form (mobile):** stations in the middle of equal columns; a 4dp track and fill. Passed: 10dp radius filled in the line colour with an `onLine` tick. Current: 10dp with a card core and a 6dp ring in the line colour. Upcoming: 8dp card core with a 2dp `control` ring. Labels sit below at 13 (600, 700 for the current), stepping down to 9.5 and wrapping before they collide: `fg` reached, muted ahead, `alertText` for the failure and Released.
- **Train:** while the state moves on, a dot in the line colour (web 8px, mobile 8dp radius) travels to the next station in 220ms with exponential ease-out (`cubic-bezier(0.16, 1, 0.3, 1)` / `Curves.easeOutExpo`); on web the station fills 180ms later over 160ms.
- **Failure (web):** from the station where the saga stopped, a 3px `alert` leg drops at 45 degrees to a second row and runs on to the failure terminus (Rejected, Declined, Failed): 24px filled `alert` with a card-coloured cross; where the saga releases a hold, 3px `alert` dashes continue to an 18px dashed `alert` "Released" ring. The unreached main stations stay drawn as upcoming.
- **Failure (mobile):** the last main station becomes the failure terminus on the line itself, filled `alert` with a cross; when the saga gives a hold back, `alert` dashes (6 on, 4 off) run on along the same row to a card-cored `alert` "Released" ring with a tick (see drift).
- **Compact form:** the same line in miniature, no labels. Web 112 x 16px, a 3px track and 4px fill, 10px stations (12px current and failure), the failure in `alert` and Released dashed. Mobile 14dp tall, edge to edge, 2.5dp stroke, 5dp stations without marks, no motion.
- **Reduced motion:** nothing travels or pulses; stations fill at once (web: `prefers-reduced-motion` collapses durations and hides the pulse; mobile: `MediaQuery.disableAnimations`). The mobile pulse is finite: six beats of 1.6s after each change, growing to a 16dp radius.
- **Accessibility:** the whole drawing is one image named by a sentence of where it stands (`describeSaga` / `SagaState.describe`), e.g. "Withdrawal: Requested, Held, Paying out, then Failed; hold released."

### Arrival board
The status of one operation from send to terminus. One live region (`status`, or `alert` for a refusal) with nothing nested that announces on its own.
- **Web (`ArrivalBoard`):** under the form while in transit; at the terminus the board replaces the form inside Move money. Its top is a flat tile (16px radius, 20px padding) in the money's tile colours, or alert ground and text when the operation stopped, with the headline (1.25rem in transit, 1.625rem at the terminus, 800), a `plain` outcome badge (In progress, Done, Stopped) and the amount (2rem, 2.5rem at the terminus). Then the full saga line, the explanation in `fg-2` (68ch), the reason strip when stopped, and a footer over a `rule` hairline at 0.875rem `fg-3`: the line chip, the operation and its `ShortId`, and when it started. At the terminus one primary button starts again ("New top-up", "New transfer", "New withdrawal"). It enters with a 260ms rise of 6px on the expo ease.
- **Mobile (operation status screen):** the whole screen, held to 640dp: a `MoneyCard` whose top holds a status pill (En route, Arrived, Suspended), the headline in `headlineSmall` and the amount in `displaySmall`, in the tile text colour; on a stop the top turns alert ground and the card takes a 1.5 `alert` rim. Below: the full saga line, the service alert with the reason when suspended, the explanation, a divider, the id in mono and the update time. At the terminus a primary "Done"; before it, a note that updates arrive live.

### Live line
The newest operation still in flight (or the newest at its terminus).
- **Web:** a card labelled "Live line" beside or under the balance: the money chip, the operation's name (1.1875rem 700) with its clock (0.9375rem `fg-3`), the amount at 1.5rem bold, the outcome badge, then the full saga line and "Stopped by {code}" when refused. It never draws the operation the Move money board already shows. Empty: "Nothing in progress" (or "Running under Move money") with a sentence.
- **Mobile (`LiveLinePanel`):** a card (16 x 14dp padding) under Move money: the line chip with the operation's name, the amount in `WalletText.money` in the money text colour, the full saga line, then "Now at …" / "Arrived at …" / "Suspended at …: reason" and, while in flight, "Follow" with a chevron that opens its status. One semantics node, "Live line: …", a button while in flight. Suspended: a 1.5 `alert` rim. Empty: a timeline icon and "Nothing on the line."

### Departures board rows
Transfers and withdrawals as rows, newest first, separated by `rule` hairlines.
- **Web:** a grid that grows with its card: the money chip (a receive icon for money in), what ("Transfer sent", "Transfer received", "Withdrawal") in bold with whom under it in 0.9375rem `fg-3` (a known name in `fg-2`, else a `ShortId`), the compact saga line from a 42rem card, the status badge in a polite live region, and the amount (1.0625rem bold, tabular) over the clock (HH:MM, 0.875rem `fg-3`, the full date in its title). A refusal adds a reason line under the row. Loading shows three 36px skeleton rows (raised, control radius, pulsing); "Load more" is a secondary button whose accessible name says what it loads, over a `rule` hairline.
- **Ledger (web):** a table (When, Kind with a line chip, Posting `ShortId`, Amount right-aligned in 600); positive amounts carry a plus sign in `in-text`, rows wash raised on hover, and a narrow card moves the time under the kind.
- **Mobile (`BoardRow`):** at least 56dp, 12 x 4dp padding: a 38dp money chip, the title in `titleMedium`, the compact saga line under it, details in `bodySmall`, and the signed amount (`WalletText.money`, in `in-text` when positive) over the status pill on the right; with large text the amount and pill go under the title.
- **Short ids:** an ellipsis and the last six characters (ids are time-ordered, so the tail tells them apart). Web `ShortId` is mono 0.75rem `fg-3` with the full id in the title and to screen readers.

### List group (mobile)
`ListGroup`: rows on one card (a `Panel` with no padding) with `rule` dividers inset 16dp at each side; pending top-ups, notifications, documents and the Security screen's lists use it. History rows sit on a panel padded 12 x 4dp.

### Network map (web)
The six cases as lines meeting at the wallet interchange, drawn by hand, on the overview inside a card. Lines are 10px with round caps and joins in their line colours; KYC rejected and Failure & compensation are `alert` dashes (5px, 2 on, 12 off). Stations: card-cored circles, radius 8, 3.5px `fg` rim; termini radius 11 with a 4.5px rim (`alert` for KYC rejected); Released: radius 9, dashed `alert`; the wallet interchange: radius 21 with a 7px `fg` rim and "Wallet" in 800 under it. Station names are 600 in `fg-2`; case plates are links in 800 `fg` (20px on the wide map, 17px on the tall one; station names 14px / 13px), underlined on focus; hovering or focusing a case dims every other line to 22%. "You are here" is an `fg` ring with a slow pulse (2.2s, scale to 1.8). Wide (from 640px): viewBox 1040 x 356, at most 32rem tall; tall (below 640px): 360 x 760, at most 26rem wide. The map is a group labelled "Network map of the six wallet cases"; each plate's accessible name says where it goes.
- **Case tiles:** the six cases as flat tiles in their money's colours (alert for the two failure cases), card radius, 20px padding, the money chip and an arrow, the name in 1.1875rem 700 and a note; hover rings them 2px in the line colour and nudges the arrow.
- **Journey:** the customer's onboarding steps as a vertical list of 26px markers on a 4px track: done filled with a tick, current a ring with the pulse, waiting a `track` rim, failed `alert` with a cross, each with screen-reader text for its state (see drift on its colour).

### Developer panel
A live journal of every call the page makes and every realtime push, newest first, tagged by line. Web: a panel labelled "Developer panel" on card with an `edge` border: a 72vh bottom sheet on phones, an overlay drawer at the right from 1024px (27rem), docked and sticky from 1280px; toggled from the top bar or the backtick key, Escape closes, a 44px "Close developer panel" button. Filters All, HTTP, Realtime are pressed buttons in a group labelled "Show" (control radius; the pressed one has an `fg` rim); Pause and Clear are 44px outlined buttons with an `edge` rim. The journal (`ol` labelled "Journal") is mono 0.75rem: line chip, method or PUSH or WS, path, status (`alert-text` for 4xx, 5xx and no response), duration; then time, route (via gateway, sandbox direct, this app, object storage), replayed, and the Idempotency-Key, X-Correlation-Id and traceparent pairs. Mobile: a draggable bottom sheet (72% to start, 35% to 95%, a 24dp top radius and a drag handle) with a legend of the four line chips and the same journal; each row's tag is a 12dp dot in the line colour with a 2dp page-coloured rim, or a hollow muted ring outside the four lines.
- **Redaction:** bodies, cookies and tokens are never recorded. Web keeps only Idempotency-Key, X-Correlation-Id, traceparent and Idempotency-Replayed, drops query strings from storage and app URLs, and keeps 200 entries in memory. Mobile keeps the same allow list, replaces any query value whose name suggests a secret (token, password, secret, code, key, otp, signature, credential) with `[redacted]`, and records Authorization only as "Bearer [redacted]".

### Brand mark
The interchange mark: a ring where short strokes meet, one per money colour, bent only at 45 and 90 degrees. Web `InterchangeMark` (also the favicon): a 32-unit drawing with four 3.6 strokes (in from the left, identity from the top, out to the upper right, bank to the lower right) in the bright shell colours (#5FE3B0, #C9AEFF, #FFC864, #8EC2FF) around a 3.4 white ring; `onPage` swaps in the line colours and an `fg` ring. It leads the "Digital Wallet" wordmark in sentence case (32px mark and 1.1875rem 700 full, 28px and 1.0625rem compact), a link labelled "Digital Wallet, overview". Mobile `WalletMark`: three strokes (in, out, bank) in the dark theme's line colours and a ring in `onHeader`, 30dp in the bar and 44dp on sign-in, with the name in `titleLarge` / `headlineLarge`; the wordmark is one header for screen readers (see drift).

### Drift
Where the two clients or the code and this document disagree today:
- **Panel rim:** mobile panels and Material cards draw a 1px `rule` rim; web cards have none and rely on the shadow.
- **Status shape:** web badges carry a glyph (tick, ring, cross); mobile `StatusPill` is a word only, and on the arrival board its ground matches the tile it sits on, so it reads as coloured text.
- **Outcome words:** web says In progress, Done, Stopped; mobile says En route, Arrived, Suspended.
- **Field focus:** web focuses fields in `fg`; mobile in the action colour.
- **Saga line:** web labels sit above and a failure drops at 45 degrees to a second row; mobile labels sit below and the failure and Released stay on the main row. Station sizes differ too (web 18/24px, mobile 16/20dp).
- **Brand mark:** web has four strokes; mobile has three, with no identity stroke.
- **Move money tiles:** 16px radius on web, 13dp on mobile.
- **Balance card:** web leads with the available balance; mobile leads with the balance and lists Available under it.
- **Button height:** 44px web, 50dp mobile.
- **Onboarding journey (web overview):** its done and current markers are drawn in `in-line` green, although identity is plum (The Owned Area Rule).

## Do's and Don'ts

### Do:
- **Do** build every screen from the page colour, card-coloured panels lifted by the one card shadow, and `fg` text.
- **Do** make the action colour (pine in light, mint in dark) the only fill of a pressable primary, with on-action text; keep one primary per form or terminus.
- **Do** drop a disabled primary to a raised fill with muted text on both platforms, so it no longer reads as pressable.
- **Do** assign money colours by what money does: green in, amber out, blue to the bank, plum identity.
- **Do** show every status as a word plus a shape (a glyph); colour only reinforces. (Mobile pills are a word only today; see Drift.)
- **Do** draw progress as a saga line whose stations are real backend states, and give it one sentence for assistive tech.
- **Do** let one outcome own the panel at the terminus; on a refusal its top turns to the alert colours and the reason code follows (web reason strip, mobile service alert).
- **Do** honour reduced motion: no travel, no pulse, stations fill at once.
- **Do** set money and clocks in tabular figures, and show the taka sign through the bundled fallback on both platforms.
- **Do** keep the accessible names the Playwright and Flutter widget tests rely on (Live line, Move money tablist and its tabs, Developer panel, Close developer panel, Journal, Transfers, Withdrawals, Load more …, Network map of the six wallet cases); change them only with the tests.
- **Do** bend lines, branches and icons only at 45 and 90 degrees.

### Don't:
- **Don't** nest a panel inside a panel.
- **Don't** put a kicker or eyebrow over a heading; the heading and the line chip name the operation.
- **Don't** use the alert red for anything but rejected, failed, declined, suspended and destructive.
- **Don't** use a money colour for focus, decoration, accents or a second meaning.
- **Don't** add a second shadow recipe, stacked elevations, gradients beyond the balance card and the shell, glass, blur or glow.
- **Don't** use a neutral grey for muted text; use the pine-tinted `fg-2` and `fg-3`.
- **Don't** add a second display face or let a system face draw the taka sign.
- **Don't** record bodies, tokens, cookies or secret-bearing query values in the developer panel.
- **Don't** project a balance hero over a feed of rounded cards with a violet accent.
