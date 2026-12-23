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
  sm: "4px"
  md: "6px"
  lg: "8px"
  xl: "12px"
  full: "9999px"
spacing:
  xs: "4px"
  sm: "8px"
  md: "16px"
  lg: "24px"
  xl: "32px"
components:
  button-primary:
    backgroundColor: "{colors.action}"
    textColor: "{colors.on-action}"
    typography: "{typography.button}"
    rounded: "{rounded.md}"
    padding: "0 16px"
    height: "40px"
  button-primary-hover:
    backgroundColor: "{colors.action}"
    textColor: "{colors.on-action}"
  button-secondary:
    backgroundColor: "transparent"
    textColor: "{colors.fg}"
    typography: "{typography.button}"
    rounded: "{rounded.md}"
    padding: "0 16px"
    height: "40px"
  button-secondary-hover:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.fg}"
  button-danger:
    backgroundColor: "transparent"
    textColor: "{colors.alert-text}"
    typography: "{typography.button}"
    rounded: "{rounded.md}"
    padding: "0 16px"
    height: "40px"
  button-danger-hover:
    backgroundColor: "{colors.alert-ground}"
    textColor: "{colors.alert-text}"
  button-ghost:
    backgroundColor: "transparent"
    textColor: "{colors.fg-2}"
    typography: "{typography.button}"
    rounded: "{rounded.md}"
    padding: "0 16px"
    height: "40px"
  input:
    backgroundColor: "{colors.field}"
    textColor: "{colors.fg}"
    typography: "{typography.body}"
    rounded: "{rounded.md}"
    padding: "0 12px"
    height: "44px"
  panel:
    backgroundColor: "{colors.card}"
    textColor: "{colors.fg}"
    rounded: "{rounded.xl}"
    padding: "24px"
  badge-arrived:
    backgroundColor: "{colors.done-ground}"
    textColor: "{colors.done-text}"
    rounded: "{rounded.full}"
    padding: "2px 10px"
  badge-in-transit:
    backgroundColor: "{colors.wait-ground}"
    textColor: "{colors.wait-text}"
    rounded: "{rounded.full}"
    padding: "2px 10px"
  badge-suspended:
    backgroundColor: "{colors.alert-ground}"
    textColor: "{colors.alert-text}"
    rounded: "{rounded.full}"
    padding: "2px 10px"
  tab-move-money-selected:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.fg}"
    typography: "{typography.button}"
    rounded: "{rounded.md}"
    height: "44px"
  rail-station-active:
    backgroundColor: "{colors.shell-on}"
    textColor: "{colors.shell-on-fg}"
    typography: "{typography.label}"
    rounded: "{rounded.md}"
    height: "44px"
  service-alert:
    backgroundColor: "{colors.alert-ground}"
    textColor: "{colors.alert-text}"
    rounded: "{rounded.md}"
    padding: "8px 12px"
---

# Design System: Digital Wallet

## Overview

**Creative North Star: "The Midnight Transit Line"**

Every operation is a metro line drawn in enamel on a midnight ground. KYC, top-up, transfer and withdrawal each run as a line whose stations are the real backend states (Registered, Screening, Verified; Requested, Charging, Credited; Requested, Held, Screening, Posted; Requested, Held, Paying out, Paid). The customer watches the train reach its terminus; the engineer opens the developer panel and sees the calls and pushes that moved it. The system refuses the fintech default of a balance hero over a feed of rounded cards with a violet accent: numerals are the texture, lines are the ornament, and nothing glows.

The colours are B3 "Pine and mint" (see Colors): a mint-white or deep pine page, white or pine cards with a soft shadow, a pine shell, and one pine (light) or mint (dark) action colour. Four money colours are strictly assigned to what money does and own whole areas as flat tiles, and red appears only when something stopped. Type is Hanken Grotesk, a warm open grotesk, for everything in sentence case, with Overpass Mono for ids and keys. Density is a departures board: rows of chip, route, miniature line, amount, status and clock.

There are two themes, light and dark, with a System / Light / Dark switch (System by default). Web and mobile share the world, the inks, the type and the saga line; they differ where the platform asks (navigation, sheet versus dock, Material roles) and in a few recorded drifts (see Do's and Don'ts and the platform notes in Components).

**Key Characteristics:**
- Pine and mint in two lights; flat money tiles; only the balance card and the shell carry a gradient; soft card shadows, no glass, no glow.
- One action colour: pine in light, mint in dark.
- Four money colours with fixed meanings; red for alerts only.
- Hanken Grotesk everywhere in sentence case, Overpass Mono for machine strings, tabular figures for money and clocks.
- Lines bend only at 45 and 90 degrees; stations are porcelain-rimmed circles, interchanges are larger rings.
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

**Web.** A left station rail (15.5rem, panel, hairline right edge) at 1024px and up; below that a sticky top bar with the compact wordmark and a fixed bottom tab bar. The main column, the top line and the footer use the full width beside the rail (no max width), with 16px side padding (32px from 640px, 48px from 1536px) and 24px to 28px vertical padding. Wide screens add columns instead of leaving margins: from 96rem of container width the wallet is three columns (balance, live line and ledger over two; transfers and withdrawals side by side; Move money in the third), the overview's case tiles go three across from 100rem, Security's sections go two across from 72rem (three from 140rem), and onboarding puts the status beside the documents from 80rem. Prose stays under 68 to 72ch inside its panel; the wide network map is held to 36rem tall and centred. Panels stack with a 24px gap. The main column is a container: at 60rem of container width the wallet's balance panel and live line sit side by side (0.9fr / 1.1fr), as do the overview's journey and case list (0.85fr / 1.15fr). The departures board row is a three-column grid on phones and a six-column grid (chip, route, compact line, amount 8rem, status 8.5rem, clock 4rem) from 768px. The network map swaps from the wide 1080 x 420 drawing to the tall 360 x 760 drawing below 640px, where the map panel also goes full bleed.

**Mobile.** Single column with 16px list padding and 20px panel padding. On tablets, every screen's content is held to a centred readable column of 720dp (`ContentWidth`); on a phone it changes nothing. The developer panel is a draggable bottom sheet.

**Rhythm.** 4px base; the reused steps are 4, 8, 12, 16, 24 and 32px. Touch targets are at least 40px for web buttons, 44px for web tabs, inputs and rail items, 64px for web bottom tabs, and 48dp on mobile.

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

Gently squared signage. Controls (buttons, inputs, tabs, rail items, service alerts) use a 6px radius; notices 8px; web panels 12px; mobile panels and snack bars 8px, dialogs 10px, the bottom sheet's top 14px. Status badges and the line chip are full pills on web. Stations, trains and interchange marks are circles. Line geometry is the signature form: every line, branch and icon bends only at 45 and 90 degrees, with round caps and joins. Icons are drawn on a 24px grid with a single 1.75 stroke in currentColor (web); mobile uses Material outlined icons at 22dp.

## Components

### Buttons
Porcelain signage you can press.
- **Shape:** gently squared (6px), minimum height 40px web, 48dp mobile; signage type (0.8125rem 700 uppercase tracked) on web, `labelLarge` 14/700 on mobile.
- **Primary:** porcelain fill, midnight text, porcelain border, 16px side padding (mobile 20px). One per form or terminus.
- **Hover / Focus:** hover lightens to porcelain-2 (150ms colour transition); focus is the global 2px porcelain outline at 2px offset.
- **Disabled:** web primary stays a porcelain fill at 45% opacity so the main action still reads as the main action; outlined variants fade to a porcelain-4 rim and porcelain-3 text. Mobile currently uses a 12% porcelain fill with 40% text (see drift).
- **Secondary:** transparent with a porcelain-3 rim (mobile: 1.5px porcelain), porcelain text; hover rim to porcelain and raised fill.
- **Danger:** transparent, scarlet rim at 70%, alert-text label; hover full scarlet rim on alert ground. Destructive actions only.
- **Ghost:** no rim, porcelain-2 text; hover porcelain on raised fill.
- **Busy:** a 16px porcelain spinner joins the label, the button disables and sets `aria-busy`.

### Status badges (chips)
Departure-board status in text and shape, never in colour alone.
- **Web:** full pill, 1px rim, 0.75rem 600, 2px x 10px, a glyph before the word. Arrived/Completed/Verified: porcelain rim with a filled porcelain dot. In transit/Pending/Screening/Payout pending: dashed porcelain-3 rim with a hollow ring. Suspended/Rejected/Failed/Declined: scarlet rim on alert ground, alert-text word, a small cross. Neutral: rule-strong rim.
- **Mobile:** a 4px-radius outlined box with the word in station type (11.5, letter-spacing 0.4): porcelain rim (1.25) for completed, control rim (1) for in progress, scarlet rim with scarlet text for failed. The word carries the status; there is no glyph yet (see drift).

### Line chip
A short stroke in a line's ink: 20 x 4px pill on web (width varies 14 to 24px by context), 18 x 5dp with 3dp radius on mobile. It precedes every departure row, ledger kind, journal row and board footer. Decorative on web (`aria-hidden`; the row text names the operation); on mobile it carries a "{line} line" semantics label and can show the line name in station type.

### Panels / Containers
- **Corner Style:** 12px web, 8dp mobile.
- **Background:** panel, with a 1px hairline rim.
- **Shadow Strategy:** the one soft card shadow (Elevation & Depth).
- **Border:** hairline; scarlet when the panel's operation was refused (Move money on web, the arrival board on mobile); control rim for the mobile arrival board at rest.
- **Internal Padding:** 20px rising to 24px web (live line and balance 24px to 28px); 20dp mobile. A titled panel has a signage title over a hairline with 16px below it.
- **Never nested:** a panel holds rows, notices, forms and boards; never another panel.

### Inputs / Fields
- **Style:** web 44px tall, midnight fill, porcelain-4 rim, 6px radius, 12px padding, 0.95rem; placeholder porcelain-3, hover rim porcelain-3. Mobile: filled panel, control rim, 6dp radius, 14 x 16 padding.
- **Label and help:** label above in 0.875rem 600 porcelain; hint 0.8125rem porcelain-3, linked by `aria-describedby`.
- **Focus:** mobile 2px porcelain rim. Web currently rings inputs in cobalt (see drift); the system focus colour is porcelain.
- **Error:** scarlet rim, `aria-invalid`, the message in alert-text with an alert icon (mobile: scarlet rim, alert-text error style).
- **Disabled:** 60% opacity web, hairline rim mobile.
- **Amounts:** typed in taka (label "Amount (৳)", decimal keyboard, placeholder 0.00), reported in poisha.

### Notices and service alerts
- **Notice (web):** 8px radius, raised fill, 12 x 16 padding, icon then bold title then porcelain-2 body. Tone by rim: hairline neutral, porcelain ok, dashed porcelain-3 waiting, scarlet on alert ground for errors (`role="alert"`; others `role="status"`).
- **Service alert:** the backend's reason code shown as a service notice: alert icon, the words "Service alert" in alert-text, the code in mono. Web: 6px radius, scarlet 70% rim on alert ground inside the arrival board, or inline under a departure row. Mobile: `ServiceAlert`, midnight fill, 1.5dp scarlet rim, 6dp radius, live region.

### Navigation
- **Station rail (web, 1024px and up):** wordmark with the interchange mark at the top; the pages as stations on a 2px porcelain-4 vertical line. Each item is 44px, signage type, icon at 80% opacity. Inactive: a 10px station with a porcelain-3 rim, porcelain-2 text. Active: a 16px station with a 3px porcelain rim on midnight, raised fill, porcelain text, `aria-current="page"`. At the bottom, "Service status": Live (a green dot, realtime socket open) or Polling (a hollow ring), with a sentence, then the local time at 1.75rem bold tabular.
- **Top bar (web):** sticky, midnight, hairline bottom; Acting as select or identity controls, and the Developer toggle (signage, rule-strong rim, `aria-pressed`, a kbd hint for the backtick key).
- **Bottom tab bar (web, below 1024px):** fixed, panel fill, hairline top; each tab at least 64px with an icon and a 0.6875rem 600 label; the active tab is porcelain with a 32 x 3px porcelain tick at the top edge; others porcelain-3.
- **Station tab bar (mobile):** 74dp on the page colour; a 2dp hairline track runs across and each destination is a station on it. Selected: a 16dp interchange ring (3dp porcelain rim) and porcelain label at 700; others a 9dp faint ring and muted label. The ring change animates over 220ms easeOutExpo, instantly with animations off. Each tab is a 48dp-plus button with a selected state for screen readers.

### Move money tabs (web)
Three porcelain-outlined tabs (Top up, Send, Withdraw), each opening with its line's 16 x 4px ink stroke; the selected tab gets a porcelain rim, raised fill and a 3px ink bar along its bottom edge. A WAI-ARIA tablist: arrow keys, Home and End move between tabs; only the chosen form is mounted, and choosing a tab starts it afresh. The panel's rim turns scarlet when the operation on its board was refused.

### Saga line (signature)
An operation drawn as a metro line whose stations are the saga's real states.
- **Full form (web):** stations spaced evenly with 7% kept free at each end; the track ahead is a 2px porcelain-4 line, the run track a 4px stroke in the line's ink. Passed stations: 14px porcelain fill with a 3px midnight rim. Current: 22px panel-cored porcelain ring with a slow pulse (1.8s, scale to 2.1, fading). Upcoming: 14px panel core, porcelain-4 rim. Terminus: 22px, porcelain rim, ink core (panel core on the porcelain identity line). Labels sit above in station type: porcelain for current and terminus, porcelain-2 passed, porcelain-3 upcoming.
- **Train:** a 10px dot in the line's ink with a 2px midnight ring rides a full-width carriage; on a state change it travels the segment to the next station in 220ms with exponential ease-out (`cubic-bezier(0.16, 1, 0.3, 1)`) and the station fills 180ms later over 160ms.
- **Failure (web):** from the station where the saga stopped, a 3px scarlet leg drops at 45 degrees and runs on to the failure terminus (Rejected, Declined, Failed): 22px scarlet-rimmed ring with a scarlet cross; where the saga releases a hold, scarlet dashes continue to a 16px dashed scarlet "Released" station. The unreached main stations stay drawn as upcoming.
- **Failure (mobile):** the last main station becomes the scarlet-cored failure terminus on the line; when the saga compensates, a dashed scarlet branch (6 on, 4 off) drops at 45 degrees and runs to a scarlet "Released" ring.
- **Compact form:** the same line in miniature for departures rows (web 112 x 16px, no labels; mobile at 62% scale, no labels, no motion).
- **Reduced motion:** nothing travels or pulses; stations fill at once (web: `prefers-reduced-motion` collapses durations and hides the pulse; mobile: `MediaQuery.disableAnimations`). The mobile pulse is finite (six beats of 1.6s after each change).
- **Accessibility:** the whole drawing is one image named by a sentence of where the train is (`describeSaga` / `SagaState.describe`), e.g. "Withdrawal: Requested, Held, Paying out, then Failed; hold released."

### Arrival board
The status of one operation from send to terminus, with no frame of its own. In transit it sits under the form at 1.5rem headline and 2rem amount. At the terminus one outcome owns the panel: the board replaces the form (web Move money; mobile the whole operation screen), with the headline at headline size, the amount at display size, the outcome badge (Arrived, In transit, Suspended), the full saga line, the explanation, the service alert with the reason code when suspended, a footer row with the line chip, start time and short id, and one primary button to start again ("New withdrawal"; mobile "Done"). The hosting panel's rim turns scarlet on a refusal. It is one live region (`status`, or `alert` for a refusal) with nothing nested that announces on its own. It enters with a 260ms rise of 6px on the expo ease. On mobile the board status is a station-type word (13, letter-spacing 2) beside the line chip, which shows the ink only because the headline already names the operation.

### Live line (web)
A panel beside the balance showing the newest operation still in flight (or the newest at its terminus): line chip and name as the heading, amount at 1.5rem bold with the clock, outcome badge, the full saga line, and "Stopped by {code}" when refused. It never draws the operation the Move money board already shows. Empty: "Nothing on the line yet" over three dim stations.

### Departures board rows
Transfers and withdrawals as board rows, newest first, separated by hairlines: line chip, what ("Transfer sent", "Transfer received", "Withdrawal") and with whom (a known name or a short id), the compact saga line (web from 768px; mobile under the title), the amount at 1.05rem bold tabular, the status badge (a polite live region on web), and the clock (HH:MM, full date in the title). A refusal adds a service-alert line under the row. Ledger rows: When, Kind with line chip, Posting short id, Amount right-aligned; positive amounts in green with a plus sign. Short ids on web show an ellipsis and the last six characters (ids are time-ordered, so the tail tells them apart) with the full id in the title and to screen readers. "Load more" is a secondary button with an accessible name naming what it loads.

### Network map (web)
The six cases as metro lines meeting at the wallet interchange, drawn by hand on a faint street grid of hairlines. Lines are 8px with round caps and joins in their inks; the failure and rejected cases are scarlet dashes (5px, 2 on, 12 off). Stations: porcelain 7px-radius dots; termini: 10px-radius midnight cores with a 4.5px porcelain rim; Released: dashed scarlet; the wallet interchange: a 20px-radius ring with a 6px porcelain rim. Case plates are links in extra-bold uppercase (17px wide, 15px tall); hovering or focusing a case dims every other line to 22%. "You are here" is a porcelain ring with a slow pulse (2.2s). Wide: 1080 x 420; tall (below 640px): 360 x 760, max 26rem. The map is a labelled group; each plate's accessible name says where it goes.

### Developer panel
A live journal of every call the page makes and every realtime push, newest first, colour-tagged by line. Web: docked at the right on wide screens (27rem, sticky from 1280px, an overlay drawer from 1024px), a 72vh bottom sheet on phones; toggled from the top bar or the backtick key, Escape closes; filters All, HTTP, Realtime as pressed buttons; Pause and Clear. Rows are mono 0.75rem: line chip, method or PUSH or WS, path, status (alert-text for 4xx, 5xx and no response), duration; then time, route (via gateway, sandbox direct, this app, object storage), replayed, and the Idempotency-Key, X-Correlation-Id and traceparent pairs. Mobile: a draggable bottom sheet with the same journal; the line tag is a station dot in the ink, a hollow ring outside the four lines.
- **Redaction:** bodies, cookies and tokens are never recorded. Web keeps only Idempotency-Key, X-Correlation-Id, traceparent and Idempotency-Replayed, drops query strings from storage and app URLs, and keeps 200 entries in memory. Mobile keeps the same allow list, replaces any query value whose name suggests a secret (token, password, secret, code, key, otp, signature, credential) with `[redacted]`, and records Authorization only as "Bearer [redacted]".

### Brand mark
The interchange mark: a porcelain ring on midnight where four stubs meet, one per line ink, bent only at 45 and 90 degrees. It is the favicon and leads the uppercase "Digital Wallet" wordmark (36px mark full, 28px compact).

## Do's and Don'ts

### Do:
- **Do** build every screen from midnight ground, one panel tone with a hairline rim, and porcelain text.
- **Do** make porcelain the only fill of a pressable primary, with midnight text; keep one primary per form or terminus.
- **Do** keep a disabled primary as a porcelain fill at 45% opacity on web, so the main action still reads at rest.
- **Do** assign inks by what money does: green in, amber out, cobalt to the bank, porcelain identity.
- **Do** show every status as a word plus a shape (glyph, rim style); colour only reinforces.
- **Do** draw progress as a saga line whose stations are real backend states, and give it one sentence for assistive tech.
- **Do** let one outcome own the panel at the terminus, with a scarlet rim and the reason code as a service alert on a refusal.
- **Do** honour reduced motion: no travel, no pulse, stations fill at once.
- **Do** set money and clocks in tabular figures, and show the taka sign through the bundled fallback on both platforms.
- **Do** keep the accessible names the Playwright and Flutter widget tests rely on (Live line, Move money tablist and its tabs, Developer panel, Close developer panel, Journal, Transfers, Withdrawals, Load more …, Network map of the six wallet cases); change them only with the tests.
- **Do** bend lines, branches and icons only at 45 and 90 degrees.

### Don't:
- **Don't** nest a panel inside a panel.
- **Don't** put a kicker or eyebrow over a heading; the heading and the line chip name the operation.
- **Don't** use scarlet for anything but rejected, failed, declined, suspended and destructive.
- **Don't** use a line ink for focus, decoration, accents or a second meaning.
- **Don't** add a second shadow recipe, stacked elevations, gradients beyond the balance card and the shell, glass, blur or glow.
- **Don't** use a neutral grey for muted text; mix porcelain into midnight.
- **Don't** add a second display face or let a system face draw the taka sign.
- **Don't** record bodies, tokens, cookies or secret-bearing query values in the developer panel.
- **Don't** project a balance hero over a feed of rounded cards with a violet accent.
