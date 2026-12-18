---
name: Digital Wallet
description: Midnight Transit Line, the design system of the Digital Wallet showcase clients (web Next.js, mobile Flutter). Money moves like a metro network.
colors:
  midnight: "#070C22"
  panel: "#0B1230"
  panel-raised: "#101A3F"
  rule: "#1B2550"
  rule-strong: "#2B3870"
  control: "#5A6190"
  porcelain: "#F4F1EA"
  porcelain-2: "#AFB1B7"
  porcelain-3: "#878B98"
  porcelain-4: "#464E64"
  muted: "#A9ACB9"
  faint: "#7F849C"
  ink-in: "#22B14C"
  ink-out: "#FFC20E"
  ink-bank: "#2F6BFF"
  alert: "#E21D2D"
  alert-text: "#FF6B6B"
  alert-text-mobile: "#FF5A5F"
  alert-ground: "#281B34"
typography:
  display:
    fontFamily: "Overpass, Noto Sans Bengali (U+09F3 only), ui-sans-serif, system-ui, sans-serif"
    fontSize: "3rem"
    fontWeight: 800
    lineHeight: 1
    letterSpacing: "-0.025em"
    fontFeature: "tnum"
  headline:
    fontFamily: "Overpass, Noto Sans Bengali (U+09F3 only), ui-sans-serif, system-ui, sans-serif"
    fontSize: "2rem"
    fontWeight: 800
    lineHeight: 1.25
    letterSpacing: "-0.025em"
    fontFeature: "tnum"
  title:
    fontFamily: "Overpass, ui-sans-serif, system-ui, sans-serif"
    fontSize: "1.25rem"
    fontWeight: 700
    lineHeight: 1.25
    fontFeature: "tnum"
  body:
    fontFamily: "Overpass, Noto Sans Bengali (U+09F3 only), ui-sans-serif, system-ui, sans-serif"
    fontSize: "0.95rem"
    fontWeight: 400
    lineHeight: 1.625
    fontFeature: "tnum"
  signage:
    fontFamily: "Overpass, ui-sans-serif, system-ui, sans-serif"
    fontSize: "0.8125rem"
    fontWeight: 700
    lineHeight: 1
    letterSpacing: "0.09em"
  station-label:
    fontFamily: "Overpass, ui-sans-serif, system-ui, sans-serif"
    fontSize: "0.6875rem"
    fontWeight: 700
    lineHeight: 1
    letterSpacing: "0.09em"
  money-row:
    fontFamily: "Overpass, Noto Sans Bengali (U+09F3 only), ui-sans-serif, system-ui, sans-serif"
    fontSize: "1.05rem"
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
    backgroundColor: "{colors.porcelain}"
    textColor: "{colors.midnight}"
    typography: "{typography.signage}"
    rounded: "{rounded.md}"
    padding: "0 16px"
    height: "40px"
  button-primary-hover:
    backgroundColor: "{colors.porcelain-2}"
    textColor: "{colors.midnight}"
  button-secondary:
    backgroundColor: "transparent"
    textColor: "{colors.porcelain}"
    typography: "{typography.signage}"
    rounded: "{rounded.md}"
    padding: "0 16px"
    height: "40px"
  button-secondary-hover:
    backgroundColor: "{colors.panel-raised}"
    textColor: "{colors.porcelain}"
  button-danger:
    backgroundColor: "transparent"
    textColor: "{colors.alert-text}"
    typography: "{typography.signage}"
    rounded: "{rounded.md}"
    padding: "0 16px"
    height: "40px"
  button-danger-hover:
    backgroundColor: "{colors.alert-ground}"
    textColor: "{colors.alert-text}"
  button-ghost:
    backgroundColor: "transparent"
    textColor: "{colors.porcelain-2}"
    typography: "{typography.signage}"
    rounded: "{rounded.md}"
    padding: "0 16px"
    height: "40px"
  input:
    backgroundColor: "{colors.midnight}"
    textColor: "{colors.porcelain}"
    typography: "{typography.body}"
    rounded: "{rounded.md}"
    padding: "0 12px"
    height: "44px"
  panel:
    backgroundColor: "{colors.panel}"
    textColor: "{colors.porcelain}"
    rounded: "{rounded.xl}"
    padding: "24px"
  badge-arrived:
    backgroundColor: "transparent"
    textColor: "{colors.porcelain}"
    rounded: "{rounded.full}"
    padding: "2px 10px"
  badge-in-transit:
    backgroundColor: "transparent"
    textColor: "{colors.porcelain-2}"
    rounded: "{rounded.full}"
    padding: "2px 10px"
  badge-suspended:
    backgroundColor: "{colors.alert-ground}"
    textColor: "{colors.alert-text}"
    rounded: "{rounded.full}"
    padding: "2px 10px"
  tab-move-money-selected:
    backgroundColor: "{colors.panel-raised}"
    textColor: "{colors.porcelain}"
    typography: "{typography.signage}"
    rounded: "{rounded.md}"
    height: "44px"
  rail-station-active:
    backgroundColor: "{colors.panel-raised}"
    textColor: "{colors.porcelain}"
    typography: "{typography.signage}"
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

The surface is flat enamel: a near-black navy page, one panel tone with a hairline outline, porcelain for text and for the one action colour. Colour is earned. Four line inks are strictly assigned to what money does, and scarlet appears only when something stopped. Type is Overpass, a Highway Gothic descendant, used for everything; uppercase tracked signage names stations, sections and buttons. Density is a departures board: rows of chip, route, miniature line, amount, status and clock.

The theme is dark only, pinned by the product (PRODUCT.md). Web and mobile share the world, the inks, the type and the saga line; they differ where the platform asks (navigation, sheet versus dock, Material roles) and in a few recorded drifts (see Do's and Don'ts and the platform notes in Components).

**Key Characteristics:**
- Midnight enamel ground, one panel tone, hairline rules; no gradients, no glass, no glow, no shadows.
- Porcelain is text, station ticks and the only action colour.
- Four line inks with fixed meanings; scarlet for alerts only.
- Overpass everywhere, uppercase tracked signage, tabular figures wherever money or time appears.
- Lines bend only at 45 and 90 degrees; stations are porcelain-rimmed circles, interchanges are larger rings.
- One outcome owns the panel at the terminus.

## Colors

A midnight-and-porcelain enamel palette with four strictly assigned line inks and one alert scarlet.

### Primary
- **Porcelain** (porcelain): body and heading text, station rims and filled stations, focus outlines, text selection, and the fill of every primary button (with midnight text). The only action colour.

### Secondary (the line inks; meaning is fixed)
- **Signal Green** (ink-in): money in. Top-up line, transfer received, positive ledger amounts.
- **Signal Amber** (ink-out): transfer out. The sent-transfer line and its chips.
- **Signal Cobalt** (ink-bank): withdrawal to a bank. The withdrawal line and its chips.
- **Porcelain line** (porcelain): identity (KYC). The identity line is porcelain, and a porcelain terminus keeps a panel-coloured core so it stays visible.

### Tertiary
- **Alert Scarlet** (alert): strokes and fills for rejected, failed, declined, suspended and destructive only: failure branches, suspended badge borders, the refused panel's outline, danger buttons.
- **Alert Scarlet Text** (alert-text on web, alert-text-mobile on Flutter): the same hue lifted for small text on midnight (the pure ink is too low for text).
- **Alert Ground** (alert-ground; web canonical `color-mix(in oklab, #E21D2D 14%, #0B1230)`): the quiet fill behind suspended badges, service alerts and danger hover.

### Neutral
- **Midnight** (midnight): the page, the top bar, input fills on web, the knock-out ring around stations and the train.
- **Enamel Panel** (panel): every panel, the station rail, the bottom tab bar on web, the developer panel, sheets and dialogs on mobile.
- **Raised Enamel** (panel-raised; mobile `#101A3E`): hover and selected states inside a panel (rail item, selected tab, ledger row hover), notices on web, snack bars and the date picker header on mobile.
- **Hairline** (rule): panel outlines, dividers, row rules, the top bar's bottom edge.
- **Strong Rule** (rule-strong, web): unselected tab outlines, developer controls, neutral badge rims, scrollbar thumb.
- **Control Boundary** (control, mobile): input and control outlines, dialog and sheet rims; 3:1 against the page.
- **Porcelain tints** (web: porcelain-2, porcelain-3, porcelain-4, canonical `color-mix(in oklab, #F4F1EA 74% / 58% / 30%, #0B1230)`): secondary text, tertiary text and captions, and quiet track or disabled rims. Muted text is porcelain mixed into midnight, never a neutral grey.
- **Muted / Faint** (mobile muted, faint): the Flutter equivalents of porcelain-2 and porcelain-3 (secondary text 8:1, tertiary 5:1 on the panel).

### Named Rules
**The Strict Ink Rule.** Green is money in, amber is transfer out, cobalt is withdrawal to a bank, porcelain is identity. An ink never decorates, never marks focus and never means something else.

**The Scarlet Means Stopped Rule.** Scarlet appears only for rejected, failed, declined, suspended and destructive. Never for emphasis, never for a count, never for a brand moment.

**The One Action Colour Rule.** Porcelain is the only colour of a pressable primary. Inks and scarlet colour lines and states, not buttons (the danger button is an outlined alert, not a fill).

## Typography

**Display Font:** Overpass (self-hosted; web via next/font, mobile bundled at 400/500/600/700)
**Body Font:** Overpass
**Label/Mono Font:** Overpass Mono (ids, keys, reason codes, paths, the developer panel)
**Taka fallback:** Overpass has no taka sign (U+09F3). Web: a self-hosted Noto Sans Bengali subset with only that glyph (400/700/800, `unicode-range: U+09F3`) sits second in the sans stack. Mobile: the bundled `TakaSign` family (400/600) is the `fontFamilyFallback` of every style.

**Character:** Highway signage lettering: square-shouldered, legible at a glance, at home in uppercase. One family carries everything, so hierarchy comes from size, weight and tracking, not from a second voice.

### Hierarchy
- **Display** (800, 3rem rising to 3.75rem at 640px, line-height 1, tight tracking): the available balance; terminus amounts on the arrival board (2.75rem to 3.25rem, 700). Mobile: `displayMedium` 44, 700.
- **Headline** (800, 2rem rising to 2.5rem, line-height 1.25, tight tracking): page titles; arrival board headlines at the terminus (scarlet text when suspended). Mobile: `headlineSmall` 22, 700 for screen headings and board headlines.
- **Title** (700, 1.25rem): the live line's operation name; secondary figures (1.25rem 700) for Balance and On hold. Mobile: `titleLarge` 20/600, `titleMedium` 16/600 for board row titles.
- **Body** (400, 0.95rem, relaxed 1.625, max 68ch): page descriptions and board detail. Supporting text 0.875rem; captions 0.8125rem in porcelain-3. Mobile: `bodyLarge` 16, `bodyMedium` 14 muted, `bodySmall` 12 faint.
- **Signage** (700, 0.8125rem, uppercase, 0.09em tracking): buttons, tabs, rail stations, panel titles (0.875rem).
- **Station label** (700, 0.6875rem, uppercase, 0.09em): saga station names, small captions under the clock, table heads, developer filters. On a saga line narrower than 26rem the labels drop to 0.625rem and 0.03em. Mobile: `TransitText.station` 11, 600, letter-spacing 1.4, caller passes capitals via `stationCase` and keeps the readable text for semantics.
- **Mono** (400, 0.75rem, Overpass Mono): ids (`ShortId`), Idempotency-Key, X-Correlation-Id, traceparent, reason codes, kbd hints. Mobile `TransitText.mono` 12 with ligatures and contextual alternates off.

### Named Rules
**The Tabular Everywhere Rule.** Tabular figures are on globally (web `body { font-feature-settings: "tnum" }`, mobile every TextTheme role carries `tabularFigures`). Money and clocks never jitter as they update.

**The Read-It-Letter-By-Letter Rule.** Mono text is read character by character: on Flutter it always disables `liga` and `calt`, so `ff` in `offset` stays two letters.

**The One Family Rule.** Overpass carries display, body and signage; Overpass Mono only for machine strings. No second display face, no system display face.

## Layout

**Web.** A left station rail (15.5rem, panel, hairline right edge) at 1024px and up; below that a sticky top bar with the compact wordmark and a fixed bottom tab bar. The main column is centred at a max width of 84rem with 16px side padding (32px from 640px) and 32px to 40px vertical padding. Panels stack with a 24px gap. The main column is a container: at 60rem of container width the wallet's balance panel and live line sit side by side (0.9fr / 1.1fr), as do the overview's journey and case list (0.85fr / 1.15fr). The departures board row is a three-column grid on phones and a six-column grid (chip, route, compact line, amount 8rem, status 8.5rem, clock 4rem) from 768px. The network map swaps from the wide 1080 x 420 drawing to the tall 360 x 760 drawing below 640px, where the map panel also goes full bleed.

**Mobile.** Single column with 16px list padding and 20px panel padding. On tablets, every screen's content is held to a centred readable column of 720dp (`ContentWidth`); on a phone it changes nothing. The developer panel is a draggable bottom sheet.

**Rhythm.** 4px base; the reused steps are 4, 8, 12, 16, 24 and 32px. Touch targets are at least 40px for web buttons, 44px for web tabs, inputs and rail items, 64px for web bottom tabs, and 48dp on mobile.

### Named Rules
**The Readable Column Rule.** Content never stretches past 84rem on web or 720dp on a Flutter tablet; prose stays under 68ch.

## Elevation & Depth

Flat by doctrine. There are no shadows on either platform (Flutter sets elevation 0 and a transparent surface tint everywhere). Depth is tonal: midnight page, panel, raised panel, separated by hairline rules. The only overlapping layers are the docked developer panel, the bottom sheet, dialogs and the sticky bars, and each is separated by a rule, not a shadow. Motion, not depth, signals change.

### Named Rules
**The Flat Enamel Rule.** No box shadows, no gradients, no blur, no glow. If a layer needs separating, draw a hairline.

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
- **Shadow Strategy:** none (Elevation & Depth).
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
- **Do** keep tabular figures on for money and clocks, and show the taka sign through the bundled fallback on both platforms.
- **Do** keep the accessible names the Playwright and Flutter widget tests rely on (Live line, Move money tablist and its tabs, Developer panel, Close developer panel, Journal, Transfers, Withdrawals, Load more …, Network map of the six wallet cases); change them only with the tests.
- **Do** bend lines, branches and icons only at 45 and 90 degrees.

### Don't:
- **Don't** nest a panel inside a panel.
- **Don't** put a kicker or eyebrow over a heading; the heading and the line chip name the operation.
- **Don't** use scarlet for anything but rejected, failed, declined, suspended and destructive.
- **Don't** use a line ink for focus, decoration, accents or a second meaning.
- **Don't** add shadows, gradients, glass, blur or glow.
- **Don't** use a neutral grey for muted text; mix porcelain into midnight.
- **Don't** add a second display face or let a system face draw the taka sign.
- **Don't** record bodies, tokens, cookies or secret-bearing query values in the developer panel.
- **Don't** project a balance hero over a feed of rounded cards with a violet accent.
