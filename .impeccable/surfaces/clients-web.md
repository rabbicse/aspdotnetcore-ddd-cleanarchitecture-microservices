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

OWN-WORLD: Two full themes with the same layout, chosen by the user from three pictures: Daylight (light) and Film colours (dark, the look of the promo films). A System / Light / Dark switch in both clients; System is the default. Face: Hanken Grotesk (OFL, self-hosted), sentence case everywhere, no uppercase tracked labels; Overpass Mono only for ids, keys and the developer panel; tabular figures for money. Cards 20 px radius, controls 13 px, pills full. Money colours: green in (top-up, received), amber out (transfer sent), blue to a bank (withdrawal), plum/pink identity (KYC); red only when something stopped. Every pair below was checked for AA.

| Role | Light (Daylight) | Dark (Film colours) |
|---|---|---|
| page | #EEF5F6 | #1D1640 with two soft washes: #5B2A86 top right, #124A6E bottom left |
| shell (web rail, phone header) | gradient #0B6A6E to #084A5C; text #CFEAEA, active item white with #084A5C | #170F38 to #14284F; text #CFC6EE, active item gradient #A78BFA to #F472B6 with #1B0F3A |
| card / raised / field | #FFFFFF / #E2EEF0 / #F5FAFB | #2E2558 / #3B3070 / #191233 |
| rule / control edge (3:1) | #D7E5E8 / #6C8B94 | #463A86 / #8F82D0 |
| text / secondary / muted | #0C2B33 / #3B5860 / #4F6C75 | #FBF8FF / #DDD5F5 / #BDB3E0 |
| primary action | #084A5C, white text | gradient #FFCF3F to #FF9A3D, text #2A1400 |
| balance card | 118deg #0A7F78, #0B6F9C 60%, #3257CF; white text; soft shadow | 115deg #FFD23F, #FF8A3D 55%, #FF6A80; text #2A0F16 |
| money tile in | #D3F5E5, text #064B34, icon chip #0C9F6E with white icon | gradient #3FE08F to #1FD3DC, text #0D1030 |
| money tile out | #FFE9BD, text #5C3500, icon chip #F5A524 with #3D2000 icon | gradient #FFCF3F to #FF9A3D, text #0D1030 |
| money tile bank | #DBE5FF, text #17317F, icon chip #3867F0 with white icon | gradient #5FB4FF to #A98BFF, text #0D1030 |
| money tile identity | #F1E0FA, text #4F1C73, icon chip #9A4BCB with white icon | gradient #FF9AD8 to #C49BFF, text #0D1030 |
| line (strokes) in / out / bank / identity | #0C9F6E / #D97F00 / #3867F0 / #9A4BCB | #2FE0A0 / #FFB52E / #6AACFF / #F58BD0 |
| money text in / out / bank / identity | #08744C / #8A5200 / #2B52CC / #7A34A8 | #4CF0B2 / #FFC24A / #9CC8FF / #FFA6DA |
| done pill / waiting pill | #D3F5E5 on #065F41 text / #FFE9BD on #5C3500 text | #1B5752, text #9AF7D2 / #5B3C2C, text #FFD78A |
| alert stroke / text / ground | #D92D3A / #B3202C / #FDE3E5 | #FF5F6D / #FFA3AB / #54203F |

STORY: The viewer sees a wallet they would use, boards a case (register, top up, send, withdraw), watches the saga line fill in that money's colour as Kafka-driven states arrive, and reads the outcome on a coloured board: done, or stopped with the reason and the released hold. Engineers open the developer panel and see each call and push.

FIRST VIEWPORT: Web wallet at 1440: coloured rail on the left (mark and name, pages, Live/Polling at the bottom). Top line: page title, acting-as, theme switch, Developer. Left two thirds: the balance card, the live saga line, then the history lists. Right third: Move money, three coloured tiles that are the tabs, with the form and later the outcome under them. Phone: coloured header, balance card overlapping it, three colour tiles, live line, activity; three-item bottom bar.

FORM: user-chosen from three rendered mock-ups (pictures and source kept outside the repo), seed: none (unavailable)

FINISH: unreviewed and undocumented is unfinished; this build ends with the finish review, the verdict, DESIGN.md, and every shipping raster carrying its provenance

Signature interaction: the saga line. On a state change the dot travels to the next step (220 ms, exponential ease-out) and the step fills with a check; a failure draws the branch to Released in the alert colour. Reduced motion: no travel.
