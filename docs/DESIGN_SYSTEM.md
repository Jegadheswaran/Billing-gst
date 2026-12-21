# Design System

The values live in `src/Billing.App/Theme.xaml`, the parts in `Kit.cs`, `Charts.cs`, `Tables.cs` and `Dialog.cs`. If this document and the code differ, the code is right and this document needs correcting. The reasons behind the choices are in `UI_UX_RESEARCH.md`.

## The idea

Two things from the workshop give the program its look:

- **The drawing's title block.** Details sit in ruled cells with the label inside, as on an engineering drawing. Used for invoice details, filters, customer facts and the monthly figures.
- **Cut metal.** One corner is cut at 45 degrees on the main button, status tags, the invoice total and the bars of the charts. Nothing else is decorated.

Gold is the cutting line. It marks where you are and the edge of a window. It is never a fill behind text.

## Colour

| Name | Value | Use |
|---|---|---|
| Navy | `#011446` | Side rail, dialog heading, invoice total |
| Royal | `#0046C8` | Main action, links, selection, "billed" in charts |
| Gold | `#F5C518` | Thin lines only, and text on navy |
| GoldDeep | `#D99A00` | "Received" in charts |
| Steel | `#AEB6C4` | Third edge of the login and loading pictures, scroll bars |
| Ink, InkSoft | `#0B1C4A`, `#52607F` | Text and values; labels and secondary text |
| Line, LineMid, LineSoft | `#8893AB`, `#BCC5D6`, `#DDE3ED` | Field borders; sheets and cells; table rows |
| Ground, Surface, Wash | `#E8ECF3`, `#F3F5F9`, `#E3ECFC` | Window; table headings and hover; selected row |
| Error, Success, Warn | `#A61B1B`, `#136339`, `#7A4D00`, each on its own pale fill | States only, always with words |

Ages of debt run from pale to dark blue in four steps, because older is "more". They are not red and green, since age is an amount and not a state.

The blue and gold chart pair was checked with a colour-vision script. Gold has low contrast on white, so every chart also has a legend, labels and figures on hover.

## Type

| Style | Font and size | Use |
|---|---|---|
| Title | Bahnschrift 24 | One per page |
| Figure | Bahnschrift 21 | Amounts that matter most |
| Heading | Bahnschrift 16 | Parts of a page |
| Strong | Segoe UI 13.5 semibold | Values, names |
| Body | Segoe UI 13 | Sentences |
| Labels, small text | Segoe UI 12 to 12.5 | Field labels, table headings |

Both fonts come with Windows. Bahnschrift is based on the DIN lettering used on drawings and signs. Amounts use Indian grouping, are right-aligned, and always show two decimals.

## Size and spacing

- Fields are 34 high, main buttons 36, table rows 34.
- Corners are square. Fields have a 2-unit radius.
- Sheets have a one-unit line and no shadow.
- Smallest window 1000 × 600, usual 1400 × 820.

## Parts

| Part | Rules |
|---|---|
| Main button | One per page or dialog: blue, cut corner |
| Second button | White with a line, for other common actions |
| Quiet button | Icon with words. An icon alone only in table rows and the narrow rail, and then with a tooltip and a spoken name. |
| Title block | Label above value, inside the cell. The whole cell takes the focus line. |
| Table | Sort by clicking a heading, hover and selected rows, Enter or double-click to open, totals for all pages below |
| Tag | Colour with a word, never colour alone |
| Dialog | Navy heading with a gold line. Escape closes it. |
| Notice | Appears in the page, next to the work. A windowed message is used only when a decision is needed. |
| Sheet drawing | Drawn to scale from the length and width typed, with dimension lines |
| Icons | Segoe Fluent Icons only, in one weight |
| Key figure card | White sheet with a 3-unit rule in its own colour on top: royal for billed, navy for invoices, green for paid, amber for pending. Notched icon tile, title, large figure, one supporting line, a small trend or bar, and one line of comparison or warning. The whole card opens the invoices behind it. |
| Comparison | Shown only when the records reach back to the start of the earlier period. Otherwise it says "No earlier records to compare". Up is green, down red, always with an arrow and words. |
| Large chart | One axis. Billed royal, received amber, in that order. Days before the period are drawn faded behind a dashed line. A tip with all figures follows the pointer or the arrow keys, and a click opens that day's, week's or month's invoices. |
| Top bar menus | Alerts and the account open below their button, with a gold top line and a soft shadow. They close on a click elsewhere. |

## Motion

Between 120 and 420 milliseconds, slowing to a stop. On the dashboard, figures count up to a new value, small trends draw in, and cards rise 2 units under the pointer. The line on the login takes 900 and runs once: the rail marker slides, pages settle, bars grow once, and the sheet's outline is traced. Nothing repeats and nothing has to finish before you can type. All of it is off when animation effects are off in Windows.

## Window sizes

- Below 1180 units the rail shows icons only. On wide pages, such as billing and invoices, this happens below 1420.
- The invoice list shows the paper beside it when there is room, otherwise it opens the invoice on its own page.
- On a small window each bill line uses two rows, so descriptions and amounts stay readable.
- The sales register has twelve columns. On the smallest window it scrolls sideways.

## Wording

- Buttons say what happens: "Save invoice", "Record payment".
- The same thing has the same name everywhere: invoice, customer, balance, received.
- Errors say what to do next, beside the field they concern.

## Keyboard

| Keys | Action |
|---|---|
| `Ctrl+N` | New invoice |
| `/` or `Ctrl+F` | Search |
| `Alt+1` to `Alt+6` | Main screens |
| `Ctrl+S`, `F11`, `Ctrl+P` | Save, save and print, preview (while billing) |
| `Enter`, `Esc` | Open the selected row, close a dialog |

## Not included

There is no dark mode. The printed invoice is white, and the program follows it.
