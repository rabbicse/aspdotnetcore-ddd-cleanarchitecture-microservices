---
version: 1
slug: "clients-web"
primary_target: "clients/web"
related_targets: ["clients/mobile"]
---

# Surface brief: Digital Wallet clients (web + mobile)

Scope: every screen of clients/web (Next.js) and clients/mobile (Flutter). Visitor mode: Operate (the viewer watches a customer complete the six wallet cases; an engineer opens the developer panel to see the mechanism). Recorded for a walkthrough video at 1440 px desktop and 390 px phone.

Audience/job: hiring managers judge "is this a real fintech product"; engineers judge "is the saga real". Proof: live backend state only. Constraints: keep accessible names used by Playwright and Flutter widget tests (or update the tests deliberately), BDT, no new backend endpoints, WCAG AA, reduced motion.

## Direction contract

THESIS: One wallet, two lights. Every kind of money has its own colour, and that colour owns whole areas (tiles, rows, saga lines, the status board), not thin accents. Refuses the near-black page with hairline colour it replaces (user, 2026-12-20: "still full black not colorful").

OWN-WORLD: Two full themes with the same layout, in the palette B3 "Pine and mint": the user picked it on 2026-12-22 from a canvas of rendered options (option B3), replacing the earlier light/dark pair. A System / Light / Dark switch in both clients; System is the default. Face: Hanken Grotesk (OFL, self-hosted), sentence case everywhere, no uppercase tracked labels; Overpass Mono only for ids, keys and the developer panel; tabular figures for money. Cards 20 px radius, controls 13 px, pills full. Money colours: green in (top-up, received), amber out (transfer sent), blue to a bank (withdrawal), plum identity (KYC); red only when something stopped. Tiles and chips are flat (one colour each); only the balance card and the shell keep a gradient; the page is nearly flat (one very soft tint). The selected Move money tile gets a 2px ring in its chip colour. Every pair below was checked for AA. Web layout fills the window: no max width, wide screens add columns.

| Role | Light | Dark |
|---|---|---|
| page | #F1F7F4 (one soft tint #DDEFE7 top right) | #08201A (tint #0E3A2F) |
| shell (web rail, phone header) | gradient #0B4D3C to #0E6B52; text #D3EDE2, strong #FFFFFF; active item #FFFFFF with #0B4D3C | #051713 to #0A2A22; text #B5D8CA; active item #5EE6B0 with #052219 |
| bottom tab bar active pill | #D6F1E5 with #0B4D3C | #5EE6B0 with #052219 |
| card / raised / field | #FFFFFF / #E3F0EA / #F7FBF9 | #0F2E26 / #173B32 / #0A231D |
| rule / control edge (3:1) / track | #D3E5DC / #6A8C7F / #B9D3C8 | #21493E / #5F9A86 / #2C5A4D |
| text / secondary / muted | #0F2A22 / #3A5A4E / #4D6B60 | #EEFAF5 / #C0E0D3 / #8FB8A8 |
| shadow | rgb(11 77 60 / 0.10) | rgb(0 0 0 / 0.35) |
| primary action | #0B6B50, white text | #5EE6B0, text #052219 |
| balance card | 118deg #0B5E47, #0C7A66 60%, #16708C; white text | 118deg #5EE6B0, #3CCFD1 60%, #5AA9EE; text #04201A |
| money tile in | #D9F4E6, text #0B4A33, chip #10966A with white icon | #123A2E, text #9DF0C9, chip #34D39A with #062218 icon |
| money tile out | #FDEBC8, text #5A3600, chip #E59A12 with #2E1A00 icon | #3D2C10, text #FFD991, chip #F5B03A with #2A1800 icon |
| money tile bank | #DCEBFB, text #123E73, chip #2F7BD8 with white icon | #142E4F, text #A9D2FF, chip #5AA6FF with #04182F icon |
| money tile identity | #EEE3FB, text #43217A, chip #8A55D6 with white icon | #2E1F4D, text #D9C6FF, chip #B08CFF with #1A0B38 icon |
| line (strokes) in / out / bank / identity | #10966A / #C77A00 / #2F7BD8 / #8A55D6 | #34D39A / #F5B03A / #5AA6FF / #B08CFF |
| money text in / out / bank / identity | #0A7350 / #8A5300 / #1F5FB0 / #6C3BB8 | #5FE3B0 / #FFC864 / #8EC2FF / #C9AEFF |
| done pill / waiting pill | #D9F4E6 with #0B4A33 / #FDEBC8 with #5A3600 | #123A2E with #9DF0C9 / #3D2C10 with #FFD991 |
| alert stroke / text / ground | #C8283A / #B3202C / #FDE3E5 | #FF6B7A / #FFA3AB / #4A1A26 |

STORY: The viewer sees a wallet they would use, boards a case (register, top up, send, withdraw), watches the saga line fill in that money's colour as Kafka-driven states arrive, and reads the outcome on a coloured board: done, or stopped with the reason and the released hold. Engineers open the developer panel and see each call and push.

FIRST VIEWPORT: Web wallet at 1440: coloured rail on the left (mark and name, pages, Live/Polling at the bottom). Top line: page title, acting-as, theme switch, Developer. Left two thirds: the balance card, the live saga line, then the history lists. Right third: Move money, three coloured tiles that are the tabs, with the form and later the outcome under them. Phone: coloured header, balance card overlapping it, three colour tiles, live line, activity; three-item bottom bar.

FORM: user-chosen from a canvas of rendered palette options (option B3 "Pine and mint", 2026-12-22; pictures and source kept outside the repo), seed: none (unavailable)

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance

Signature interaction: the saga line. On a state change the dot travels to the next step (220 ms, exponential ease-out) and the step fills with a check; a failure draws the branch to Released in the alert colour. Reduced motion: no travel.
