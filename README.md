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

The setting is under **Options > Mods > Upscale**. It is read every frame, so you can
change it mid-game and compare on the spot.

## The three settings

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
