# Share cards (分享戰績)

A one-click image of the user's usage for a day, week, month, year or whole career, made to be pasted into chats and
posted on social media. Everything is computed and drawn on the user's machine; nothing is sent anywhere unless the
user shares the image. macOS is the reference implementation (`macos/Sources/AgentSpeed/Share`).

## 1. Cards and periods

| Kind | Covers | Navigation |
| --- | --- | --- |
| `day` | one calendar day | ‹ › by day; `share.period.day.0/1` for today and yesterday, else the date |
| `week` | seven days from the region's first weekday (as the history window) | ‹ › by week |
| `month` | a calendar month | ‹ › by month |
| `year` | a calendar year | ‹ › by year |
| `career` | the first day with usage through today | an overview card, then one card per agent with usage (most tokens first) |

A period may run past today; only days up to today count. ‹ is disabled once the period starts on or before the first
day with usage, › at the current period. The window remembers the last kind (`shareKind`).

## 2. Report

Summed over every host from the stored daily usage (METRICS 8), for every agent or, on a per-agent career card, one:

- tokens = input + output (`TokenTotals.total`), output, requests, API-equivalent cost of every source (subscription
  marks do not apply: the card states what the work is worth at API prices), measured output and time (average speed
  = Σ measured output ÷ Σ measured time), active days (days with usage), first and last day.
- per agent: tokens, output, requests, cost, active days; per model: output, requests, cost (history keeps no input
  per model); per vendor (the model's vendor as CHARACTERS 7 resolves it): cost and output.

## 3. Champion, title and motto

The champion is the agent with the highest API-equivalent cost, then the most tokens; a per-agent card's champion is
its agent. The champion is awarded a random honorary title with its own motto from `spec/assets/share-titles.json`
(`{"format": "agent-speed-share-titles", "version": 1, "titles": {"zh-Hant": [[title, motto], ...], ...}}`; a
language without a pool uses `en`). Each card draws once per window session; `share.action.reroll` draws again. Draws
never repeat one of the last ⌊pool ÷ 2⌋ draws of that language (stored per user as `shareRecentTitles.<language>`).

## 4. Character

The card shows the character of the vendor with the highest model cost, then output; vendors without a character are
skipped; the champion's source vendor is tried last. An installed pack is used at once. A pack that is not installed,
not set aside and in the catalog is downloaded and checked like any pack (CHARACTERS 2); sharing is disabled meanwhile
and the window shows `share.character.loading`. A failed download moves on to the next vendor. No character: the
card keeps its layout and glow.

The still is the idle rig at rest (CHARACTERS 3, every parameter at its default), composed at the rig's full canvas
resolution: each visible part copies its atlas pixels, clipped to its triangles, at the one offset that maps its UVs
to its rest vertices, then the result is cropped to pixels with alpha above 8/255. A part that does not keep that
offset (within 0.75 px) falls back to the pack's `preview.png`.

Caption under the figure: the character's name only (`name` in the app language). The card names no artist,
author or license: those credits stay where the project already shows them (Settings, README).

## 5. Numbers and text

- Big figure: three significant digits in the reader's units, zh-Hant 萬/億/兆, zh-Hans 万/亿/万亿, ja 万/億/兆,
  en K/M/B/T; a value that rounds up to the next step uses it (`99,995,000` → `1.00 億`); below the first step the
  integer with grouping. The exact count follows with grouping (`share.card.exact`).
- Money: DESIGN 9 *Amount* in the display currency; `share.showCost` (default on, `shareShowsCost`) hides every amount.
- Rows: every agent by tokens (per-agent card: every model by output), at most four; with more, three and
  `share.card.others`. When a two-line title and motto leave too little room, the card shows at most three, then two
  rows (the rest merged into `share.card.others`) rather than shrinking any text. Bars show the share of the whole.
- Stats: day — requests, output, average speed; week/month/year — requests, active days `n/d` (d = counted days),
  average speed; career — active days, requests, average speed. Speed is left out without measured time.
- Dates follow the history window's formats; career: `share.card.since` (first day, day count including today).
- Footer: `share.card.footer` with the app icon, and `github.com/zoefix/agent-speed`.

## 6. Layout

Designed at 540 × 675 pt and exported at 2× (1080 × 1350 px PNG, 4:5, opaque). Dark only.

- Backdrop: vertical gradient `#0E0F17` → `#06070B`; radial glows (alpha falling to 0): the champion's source color
  α 0.2, Ø 520 at (30, 10); the character's accent (else the champion's color) α 0.5 (0.36 without a character),
  Ø 640 at (400, 300); a floor glow α 0.32, Ø 300 squashed to 16 % at (400, 600). A 36-tick 270° dial (ticks 13 pt,
  3.2 pt round caps, Ø 300 at (410, 262)), the first 80 % lit in the accent at α 0.08 → 0.5, the rest white α 0.06,
  and a white α 0.035 inner ring. Grain: 5 200 dots of 0.7 pt, white α 0.018–0.053, from a fixed seed.
- Panel: inset 18, radius 28 (continuous), fill white α 0.05 → 0.012 → 0.03, 1 pt border white α 0.2 → 0.04 → 0.1.
- Figure: fitted into 220 × 452, feet at y 590, centered at x 400 unless its right edge would pass 514; shadow black
  α 0.45, radius 18, y 10.
- Left column at x 44, width 236, from y 40: kind pill (12 pt bold, accent mixed 55 % toward white, pill accent α 0.17,
  border α 0.4) and range (12 pt medium), one line at their natural width even past the column; after 22 pt the hero: eyebrow (10.5 pt semibold, tracking 1.4, α 0.5), figure
  78 pt bold tracking −2.6 white → 80 % white with its unit 28 pt semibold, exact count 11.5 pt, cost 14.5 pt semibold
  in the accent mixed 60 % toward white. Then, sharing the slack evenly (at least 18 / 14 / 14 pt): champion block
  (2.5 pt accent bar; eyebrow; source dot and name 14.5 pt; title 24 pt heavy, accent 35 % toward white → white; motto
  12.5 pt α 0.66, at most two lines), rows (eyebrow; name 12.5 pt medium and value 12.5 pt semibold; 3 pt bars of one
  length, 78 pt shorter than the column when amounts show; amount 10 pt α 0.5), stats (15.5 pt semibold values,
  10 pt labels, hairline dividers), ending 76 pt above the bottom. Rows sit 8 pt apart.
- Footer: 44 pt margins, 34 pt from the bottom: the character's name 8.5 pt right-aligned, hairline white α 0.09, then icon 17 pt,
  footer text 10.5 pt medium α 0.66 and the address 10.5 pt monospaced α 0.66.
- Text is always white at α ≥ 0.5 on the dark backdrop (≥ 4.5 : 1).

## 7. Window and export

Entries (each `share.menu` with the share symbol, and a submenu or section of the five kinds — `share.kind.*`, career
as `share.card.career` after a separator — that opens the window on that kind): the menu bar's quick menu (right
after the dashboard item), the orb's and the board's context menus (first item after their header), a right-click
anywhere in the dashboard's content, and a share icon button in the dashboard footer before Settings (opens the window
on the last kind; right-click for the kinds).

One window (`share.window.title`): kind picker,
period navigator or career chips, the card at up to 125 %, and `share.action.reroll`, `share.showCost`,
`share.action.save`, `share.action.share`, `share.action.copy` (default). Shortcuts: ⌘C copy, ⌘S save, ⌘R reroll,
← → periods. Copy puts PNG data and an image object on the clipboard and confirms with `share.copied`; Save writes a
PNG; Share offers a PNG file to the system share menu. The suggested file name is `share.file` (kind or agent, then
the period's first day, or today for a career), with path separators and control characters replaced. Export and
reroll are disabled for an empty period (`share.empty`).
