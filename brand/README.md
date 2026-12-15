# The mark

![HKM Hospital — branch node](wordmark.png)

One square, one cross, two colours, no radius. It is `.signin-mark` from
`console.css` drawn at any size: a filled square in `--accent-deep` (`#005499`)
carrying a white glyph, with the cross geometry the favicon has always used —
arm `1/8` of the square, arms reaching from `3/16` to `13/16`.

**Square corners are a decision, not an oversight.** The console was rewritten
to Windows 10 WinForms, which sets `border-radius: 0` on everything it draws.
An icon with rounded corners would be the only curve the operator ever sees.

**Why `#005499` and not teal.** The favicon was a rounded `#15616d` square
until this work: the only curve in the product and the only colour outside the
palette, in the one image a person sees before anything else loads.

## The files

| File | What it is | Edit? |
|---|---|---|
| `mark.svg` | The master. Everything else comes from it. | **Yes** |
| `wordmark.svg` | The mark with its name, for the installer and this page. | **Yes** |
| `mark-256.png`, `mark-1024.png`, `wordmark.png` | Rasters for documents. | generated |
| `../src/Hospital.Node/Resources/hospital-node.ico` | The Windows icon compiled into the exe. | generated |
| `../installer/windows/assets/banner.bmp`, `dialog.bmp` | The two bitmaps the MSI draws. | generated |

The generated ones are **committed**, and deliberately so: the Windows build
will not compile without the `.ico` (`ApplicationIcon`) and the MSI will not
build without the BMPs. Generating them in CI would put ImageMagick and
librsvg on the critical path of every release, on three runners, for files that
change about once a year.

## Regenerating

```bash
brew install imagemagick librsvg      # or: apt-get install imagemagick librsvg2-bin
./brand/build-assets.sh
```

Then commit what falls out. The script renders **every** icon size from the
vector rather than downscaling one large raster: the cross arms are `1/8` of
the square, so at 16px they are exactly 2px — but only if the rasteriser is
told 16. A bicubic downscale from 256 smears them across three.

## Where the mark also appears, and must be changed with it

- `src/Hospital.Node/Ui/index.html` — the favicon, as an inlined data URI, so
  a browser's automatic `/favicon.ico` request never happens and never 404s in
  the node's log.
- `src/Hospital.Node/Ui/console.css` — `.signin-mark`, which draws a `+`
  character rather than the path. Same square, same colour.

## The bitmaps' safe areas

WixUI puts its own text over these, so the art has to stay out of the way:

| Bitmap | Size | Art belongs |
|---|---|---|
| `dialog.bmp` | 493×312 | left of **180px** — text starts at 135 of 370 dialog units |
| `banner.bmp` | 493×58 | the **right** edge — the dialog title is drawn at the left |

Both are 24-bit `BMP3`. The Windows Installer UI predates alpha: a 32-bit BMP
renders with a black fringe, and a PNG renders as nothing at all, with no error.
