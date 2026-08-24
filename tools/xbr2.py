"""xBR-lv2 d'apres la source de reference (Hyllian, licence MIT).

Ecrit en numpy AVANT le HLSL : une regle mal comprise se voit ici en dix secondes,
alors que dans le shader elle coute une compilation, un deploiement et un lancement
de jeu.

Ce que ma reconstruction de memoire avait manque, et qui explique la bouillie :
  - la distance se mesure sur la LUMINANCE seule, pas sur les trois canaux ;
  - le coin ne se coupe que si l'un des deux coins VOISINS ne veut pas se couper
    aussi (le terme edri) - sans quoi tout se coupe en meme temps ;
  - la coupe a 45 degres passe par 1.5 et non par 1.0, donc n'entame que la pointe.
"""
import numpy as np

Y = np.array([0.2126, 0.7152, 0.0722], np.float32)
Y_WEIGHT = 48.0
EQ_THRESHOLD = 25.0
LV2_COEF = 2.0

# Par composante : x bas-droite, y haut-droite, z haut-gauche, w bas-gauche.
Ao = np.array([1.0, -1.0, -1.0, 1.0], np.float32)
Bo = np.array([1.0, 1.0, -1.0, -1.0], np.float32)
Co = np.array([1.5, 0.5, -0.5, 0.5], np.float32)
Ax = np.array([1.0, -1.0, -1.0, 1.0], np.float32)
Bx = np.array([0.5, 2.0, -0.5, -2.0], np.float32)
Cx = np.array([1.0, 1.0, -0.5, 0.0], np.float32)
Ay = np.array([1.0, -1.0, -1.0, 1.0], np.float32)
By = np.array([2.0, 0.5, -2.0, -0.5], np.float32)
Cy = np.array([2.0, 0.0, -1.0, 0.5], np.float32)

# Voisinage de base, coin bas-droite, en (rangee, colonne) autour de E.
BASE = {
    "E": (0, 0), "B": (-1, 0), "D": (0, -1), "F": (0, 1), "H": (1, 0),
    "C": (-1, 1), "G": (1, -1), "I": (1, 1),
    "F4": (0, 2), "I4": (1, 2), "H5": (2, 0), "I5": (2, 1),
}


def turn(off, k):
    """Tourne un decalage d'un quart de tour, k fois : (r,c) -> (-c,r)."""
    r, c = off
    for _ in range(k):
        r, c = -c, r
    return r, c


def gather(plane, name, k):
    r, c = turn(BASE[name], k)
    return np.roll(np.roll(plane, -r, axis=0), -c, axis=1)


def xbr(img, zoom, metric=None):
    """img peut avoir 3 ou 4 canaux. metric : plan de distance impose (alpha compris)."""
    h, w = img.shape[:2]
    rgb = img.astype(np.float32) / 255.0
    luma = (rgb[..., :3] @ Y * Y_WEIGHT) if metric is None else metric

    d = lambda a, b: np.abs(a - b)
    eq = lambda a, b: d(a, b) < EQ_THRESHOLD

    edri = [None] * 4
    edr_raw = [None] * 4
    left_c = [None] * 4
    up_c = [None] * 4
    pick = [None] * 4
    ctx = [None] * 4

    for k in range(4):
        g = lambda n: gather(luma, n, k)
        e, b, dd, f, hh = g("E"), g("B"), g("D"), g("F"), g("H")
        c, gg, i = g("C"), g("G"), g("I")
        f4, i4, h5, i5 = g("F4"), g("I4"), g("H5"), g("I5")

        wd1 = d(e, c) + d(e, gg) + d(i, h5) + d(i, f4) + 4.0 * d(hh, f)
        wd2 = d(hh, dd) + d(hh, i5) + d(f, i4) + d(f, b) + 4.0 * d(e, i)

        lv0 = (e != f) & (e != hh)

        edri[k] = (wd1 <= wd2) & lv0
        edr_raw[k] = (wd1 < wd2) & lv0

        left_c[k] = (LV2_COEF * d(f, gg) <= d(hh, c)) & (e != gg) & (dd != gg)
        up_c[k] = (d(f, gg) >= LV2_COEF * d(hh, c)) & (e != c) & (b != c)

        pick[k] = d(e, f) <= d(e, hh)
        ctx[k] = (eq(e, c), eq(e, gg))

        # Les couleurs, elles, sont prises en RGB.
        rf = gather(rgb, "F", k)
        rh = gather(rgb, "H", k)
        pick[k] = np.where(pick[k][..., None], rf, rh)

    edr = [None] * 4
    edr_left = [None] * 4
    edr_up = [None] * 4
    for k in range(4):
        nxt, prv = (k + 1) % 4, (k - 1) % 4
        # LA garde : un coin ne se coupe que si un de ses deux voisins renonce.
        edr[k] = edr_raw[k] & (~edri[nxt] | ~edri[prv])
        edr_left[k] = left_c[k] & edr[k] & ~edri[nxt] & ctx[k][0]
        edr_up[k] = up_c[k] & edr[k] & ~edri[prv] & ctx[k][1]

    # Position dans le texel, pour chaque pixel de destination.
    u = ((np.arange(w * zoom) % zoom) + 0.5) / zoom
    v = ((np.arange(h * zoom) % zoom) + 0.5) / zoom
    fpx, fpy = np.meshgrid(u, v)

    big = lambda a: np.repeat(np.repeat(a, zoom, 0), zoom, 1)

    S = float(zoom)
    delta = 1.0 / S
    deltaL = np.array([0.5, 1.0, 0.5, 1.0], np.float32) / S
    deltaU = deltaL[[1, 0, 3, 2]]

    out = big(rgb).astype(np.float32)
    res = [out.copy(), out.copy()]

    sat = lambda x: np.clip(x, 0.0, 1.0)

    maximos = []
    for k in range(4):
        fx = Ao[k] * fpy + Bo[k] * fpx
        fxl = Ax[k] * fpy + Bx[k] * fpx
        fxu = Ay[k] * fpy + By[k] * fpx

        f45 = sat((fx + delta - Co[k]) / (2 * delta)) * big(edr[k])
        f30 = sat((fxl + deltaL[k] - Cx[k]) / (2 * deltaL[k])) * big(edr_left[k])
        f60 = sat((fxu + deltaU[k] - Cy[k]) / (2 * deltaU[k])) * big(edr_up[k])

        maximos.append(np.maximum(np.maximum(f30, f60), f45)[..., None])

    lerp = lambda a, b, t: a * (1 - t) + b * t
    # res1 prend les coins x et z, res2 les coins y et w.
    res[0] = lerp(res[0], big(pick[0]), maximos[0])
    res[0] = lerp(res[0], big(pick[2]), maximos[2])
    res[1] = lerp(res[1], big(pick[1]), maximos[1])
    res[1] = lerp(res[1], big(pick[3]), maximos[3])

    E = big(rgb).astype(np.float32)
    cdf = lambda a, b: np.abs(a - b).sum(axis=-1)
    take2 = (cdf(E, res[1]) >= cdf(E, res[0]))[..., None]
    final = np.where(take2, res[1], res[0])

    return np.clip(final * 255.0, 0, 255).astype(np.uint8)
