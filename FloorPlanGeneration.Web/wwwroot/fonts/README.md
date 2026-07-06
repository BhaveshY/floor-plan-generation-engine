# Fonts

The studio UI can be themed with the **EBA (Eike Becker_Architekten) corporate identity**,
which uses the **Akkurat Std** typeface (sans) and **Akkurat Mono Std** (mono).

## Akkurat is not committed

Akkurat is a **commercially licensed** typeface (Lineto). It is intentionally **not**
checked into this repository (see the `.gitignore` entry). At boot, `app.js` asks
`GET /api/fonts` which font files actually exist in this directory and registers only
those via the FontFace API — so a machine without the license never requests a
missing font file (zero 404s), and the UI **gracefully falls back** to the shipped
`InterVariable.woff2` (declared in `styles.css`) and then the system sans stack.

## To enable EBA branding locally

If you hold a valid Akkurat license, drop these `.otf` files into this directory:

```
AkkuratStd-Light.otf
AkkuratStd-LightItalic.otf
AkkuratStd-Regular.otf
AkkuratStd-Italic.otf
AkkuratStd-Bold.otf
AkkuratStd-BoldItalic.otf
AkkuratMonoStd.otf
```

Then hard-refresh the browser (Cmd/Ctrl+Shift+R). No rebuild is required — these are
static assets served from `wwwroot/`, and the `/api/fonts` manifest picks them up on
the next page load.

`InterVariable.woff2` (open-licensed) ships with the repo as the guaranteed webfont
fallback ahead of the system stack.
