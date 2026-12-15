# Upscale

TowerFall draws everything into a 320×240 buffer and then stretches that buffer to your
screen in blocks. At full screen that is roughly a 4.5× blow-up, so every diagonal
becomes a staircase and every curve becomes a set of steps.

**Upscale** replaces that final stretch with a filter that rebuilds the diagonals.

![before and after](preview.png)

A mod for **FortRise 5** (>= 5.3.3).

## Installation

1. Install FortRise 5 and start the game through `FortRise.exe`.
2. Copy `release/Ebe1.Upscale` into `<TowerFall>/FortRise/Mods/`.
3. Optional, for the HD render's enlarged textures: the HD atlases are not shipped, since
   they are made from the game's own. Build them into `ModFile/Content/AtlasHD` with
   `python tools/make_hd_atlas.py 3 --xbr` (factor 2 to 6; `--brut` and `--lisse` are the
   other methods), then copy that folder into the installed mod's `Content`. Without them
   the screen filter works as usual and the HD render keeps the game's textures.

The settings are under **Options > Mods > Upscale**. The filter is read every frame, so
you can change it mid-game and compare on the spot; the HD render settings apply at the
next launch.

## The filter

| Filter | What it does |
|--------|--------------|
| `off` | The game as shipped. |
| `sharp` | The original image, pixel for pixel, with the boundary between two pixels softened over exactly one screen pixel. Nothing is invented. At a whole-number zoom this is identical to `off` — it only earns its keep at fractional scales, which is what full screen usually is (1080 ÷ 240 = 4.5). |
| `scale2x` | Corners are rounded where the neighbourhood says a real diagonal was intended. Default. |
| `xbr` | Weighs two competing diagonals over a 5×5 neighbourhood and cuts along whichever one continues an edge. Unlike `scale2x` it straightens **shallow slopes** — the 2-across-1-down diagonals of wings and bows — which no amount of corner-rounding can fix. It also rounds small features more, so on a 3-pixel plank it is a matter of taste. Costs about four times as many texture reads. |

## How it works, and why it is not "upscaled textures"

The filter runs **on the composed frame**, once per frame, not on the files on disk.

That is a deliberate choice, and the better one. Enlarging the atlases would mean
doubling every source rectangle and every draw position in the game — that is, rewriting
everything that draws. Working on the final frame gets the same result on screen for one
line of code instead of a thousand, and it covers things no atlas contains: particles,
the HUD, the lighting layer, and whatever the other installed mods draw.

The thousand lines were eventually written, as an opt-in: see [HD render](#hd-render-optional).
The filter on its own stays the default, and works without it.

Scale2x's rule is what keeps the art intact. A corner is only rounded when its two
neighbours share a colour *and* the opposite diagonal does not:

```
if (B != H && D != F) { E0 = (D == B) ? D : E; ... }
```

That test is what separates a real diagonal from a deliberate checker or a single-pixel
highlight. Flat areas — the wood planks, the stone faces — come out untouched.

## Where it plugs in

`Monocle.Screen` has two public fields the game never fills: `Effect` and
`SamplerState`. A Harmony **prefix** on `Screen.Render` sets both and then lets the
original run untouched — including the four-copy draw that produces the screen shake,
which would have had to be reimplemented had the method been replaced instead.

Sampling is switched to `LinearClamp`, and the shader decides where any blending
happens. Under point sampling the one-pixel-wide ramp that softens boundaries would do
nothing at all; flat colours are read at the exact texel centre either way, so they come
out unchanged.

## HD render (optional)

The filter works on a 320×240 frame. The **HD render** goes further: the game is drawn
into a target two to six times finer (640×480 at x2, 960×720 at x3, 1920×1440 at x6),
while the world stays 320×240 - physics, collisions and the game's hard-coded
coordinates do not move. Sprites land on fractions of a pixel, so movement and rotating
arrows get smoother, and the game's atlases (sprites, backgrounds, bosses, and menus if
asked) are swapped for enlarged copies shipped with the mod.

It is **off by default**: it touches the rendering of the whole game and of every other
installed mod, and whoever installed Upscale only for the filter should not get it
uninvited. Every `(restart)` setting applies at the next launch.

| Setting | Effect |
|---------|--------|
| `filter` | the filter above, read every frame |
| `hd render (restart)` | turns the enlarged render on |
| `hd scale (restart)` | render scale, `x2` to `x6` (default `x3`). The cost is quadratic: x6 makes nine times the pixels of x2 |
| `hd sheet (restart)` | scale of the enlarged atlases: `auto` follows the render; a smaller one saves video memory (the x6 atlas weighs about 300 MB, the x3 one 75 MB) at the price of a slightly softer image |
| `hd texture (restart)` | how the atlases were enlarged: `xbr` rebuilds the diagonals, `brut` keeps the game's pixels exactly (a base to repaint), `lisse` softens everything |
| `hd textures (restart)` | plug the enlarged atlases in. Off, the render stays fine but the textures are the game's own - free in memory, and a way to tell which half causes a defect |
| `hd menus (restart)` | enlarge the menu atlas too. Off by default: the title screen's crisp pixels hold up well |
| `hd badge` | shows the render scale (`x2` ... `x6`) in the top-left corner, as large as the game's own text, while the HD render is in place |
| `diagnostic` | writes the compensation counters to the log at each capture |

No new detail is invented: the enlarged atlases are all made from the game's own by
`tools/make_hd_atlas.py`. To really gain detail, repaint them at the same scale.

What it takes care of, so that nothing else has to:

- `Screen.Width` / `Height` keep answering the **logical** size, to the game and to
  other mods;
- one scale matrix on every `SpriteBatch.Begin`, compensated on enlarged textures and on
  the room-size targets the mod enlarges itself (foreground, light, tiles);
- the screen shake and the slice-drawn effects (the death skull, the miasma's tentacles)
  are drawn at the logical scale, and no longer split into one-pixel gaps;
- the end-of-round **replay**: the game records it into a 320×240 copy, which showed a
  quarter of the screen blown up. Upscale records its own copy, capped at x2 (210 frames
  are 260 MB at x2, over 2 GB at x6), and keeps the logical one for the game's GIF export.

### For other mods

```csharp
context.Interop.GetApi<IUpscaleHdApi>("Upscale");
context.Interop.GetApi<IUpscaleTextureApi>("Upscale");
```

| Interface | Member | |
|---|---|---|
| `IUpscaleHdApi` | `GetHdFactor()` | render scale in use, or 0 when the HD render is off |
| | `MarkHdTexture(Texture2D, int)` | declares a texture N texels per world pixel: frame sizes in texels, origins in world pixels. Upscale divides the scale and multiplies the origin when drawing it |
| `IUpscaleTextureApi` | `GetTextureFactor(Texture2D)` | how much a texture is enlarged - for mods that **read** pixels from the game's atlas, which lives in an enlarged sheet once the HD render is on |

The Archer mod's forge uses both (its `ART SCALE`). Mods with no code - archers exported
by the forge - ship finer versions under `Content/Upscale/x{N}/`, described in
`Content/Upscale/hd.xml`; Upscale picks the finest that does not exceed its render. Their
textures only reach the game's atlas some fifteen seconds after the first frame, so
Upscale retries every 30 frames until they are there.

The same goes for towers: a content tower (Ocean Drive) can ship fine tilesets and
background layers. Upscale cuts a fine mod tileset with that mod's factor, brings the wrap
of a fine `ScrollLayer` back to 320, and premultiplies the alpha of every fine version, as
FortRise does for the original. Fine versions from mods load whenever the HD render is on,
even with `textures` off: they cost almost no memory.

## With WiderSet in Standard mode

WiderSet makes the screen 420 wide and, in Standard mode, sets its own geometry: the
two side panels pulled inside the screen, the after-screen matrix shifted by the 50
units of the side band, and scissor rectangles (in target pixels) that clip the
background to the 320-wide room. The HD render used to break all three:

- setting the divided `Screen.Scale` re-ran the game's own framing, which put the panels
  back off screen and dropped the 50-unit shift (the round intro sat at 160 instead of
  210). The window geometry is now saved before and restored after, the matrix losing
  only the render factor;
- scissor rectangles set while painting into an enlarged target are multiplied by the
  factor (the background used to show in a quarter of the room, top left);
- the panels' slide (`PadOffset`) uses the real scale again;
- the room-size targets WiderSet leaves at 320 x 240 (foreground, tiles, light) are
  recognised as enlarged ones, so what is drawn into them is scaled and their copy is
  compensated (the whole room used to come out twice too big, cropped on the right).

Verified in game on 2026-09-27 at x2. Not handled: switching between full screen and
window during a session.

## Credit

The `xbr` filter is a port of **Hyllian's xBR-lv2 shader** (MIT licence), from the
libretro shader collection. The algorithm — the weighted-distance test, the `edri`
neighbour guard, the Ao/Bo/Co cut constants and the four-rotation packing — is his; only
the HLSL translation and the screen-scale handling are ours.

Three details are what separate a working xBR from mush, and all three are easy to get
wrong from memory:

- distance is measured on **luminance alone**, not on the three channels;
- a corner is only cut if one of its two **neighbouring corners declines** to cut
  (the `edri` term) — without it all four fire together and any textured shape melts;
- the 45° cut line passes through 1.5, not 1.0, so it only takes the very tip.

Verified against synthetic cases before shipping: a 45° staircase becomes a clean
straight line, a 2:1 slope becomes a clean straight line, and a filled rectangle keeps
perfectly straight edges with only its corners rounded.

## Rebuilding the shader

The mod ships compiled bytecode, not source. After editing `shader/upscale.fx`, run
`shader/build.bat` — it calls the Windows SDK's `fxc.exe` with the `fx_2_0` profile,
which is what MojoShader (FNA's shader backend) reads.

```bash
fxc /T fx_2_0 /Fo ModFile/Content/Shaders/upscale.fxb shader/upscale.fx
```

The `Effects deprecated for D3DCompiler_47` warning is expected and harmless.
