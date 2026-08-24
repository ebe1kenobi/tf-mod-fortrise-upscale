"""Engendre les atlas HD du jeu, sous-texture par sous-texture.

**Chaque sous-texture est agrandie SEULE, et c'est obligatoire.** Un atlas est un
damier de sprites sans rapport entre eux, colles les uns aux autres. Agrandir l'image
entiere d'un coup ferait deborder chaque sprite sur son voisin : xBR verrait une arete
la ou il n'y a qu'une frontiere de rangement, et l'on retrouverait des morceaux d'arc
dans le casque d'a cote.

**La disposition est conservee telle quelle, multipliee par le facteur.** Un sprite
qui etait en (841, 1030) passe en (2523, 3090) : aucun repackage, donc le XML se
regenere par une simple multiplication et les deux fichiers restent lisibles cote a
cote quand on voudra en retoucher un a la main.

**L'alpha du jeu est PREMULTIPLIE** (verifie : aucun pixel n'a RGB > A dans les
atlas). C'est precisement l'espace ou le melange lineaire est correct, donc xBR peut
travailler sur les quatre canaux sans fabriquer de halo noir autour des sprites - ce
qui serait arrive en alpha droit, ou les pixels transparents portent du noir.

Usage :  python make_hd_atlas.py [facteur] [--xbr|--brut|--lisse] [nom_atlas ...]

Ecrit <nom>_x<facteur>_<methode>.png et .xml, pour que toutes les combinaisons
coexistent : le mod choisit la sienne sur ses reglages, sans rien reconstruire.

  --xbr   : defaut. Reconstruit les diagonales et invente des couleurs
            intermediaires. Le plus joli en mouvement, le plus lent a produire.

  --brut  : au plus proche. Chaque pixel devient un bloc, donc l'image reste
            RIGOUREUSEMENT celle du jeu. C'est le meilleur test de transparence du
            pipeline - si le jeu change d'aspect, c'est le pipeline qui ment - et la
            meilleure base pour repeindre a la main, puisque rien n'est invente.

  --lisse : Lanczos, le reechantillonnage photo classique. Doux, un peu flou, sans
            escalier. Utile comme point de comparaison : c'est ce que donne un
            agrandissement qui ignore que la source est du pixel art.

AUCUNE de ces methodes n'ajoute d'information : la source ne change pas. Mesure a
l'appui, entre x3 et x4 en xBR, la densite de detail par pixel source BAISSE (0,314
contre 0,275) - on gagne du lissage, pas de la finesse. Seule une famille par
apprentissage inventerait vraiment du detail.
"""
import os
import sys
import xml.etree.ElementTree as ET

import numpy as np
from PIL import Image

GAME = r"C:\Program Files (x86)\Steam\steamapps\common\TowerFall\Content\Atlas"
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)),
                   "..", "ModFile", "Content", "AtlasHD")

# Marge lue autour de chaque sous-texture avant l'agrandissement. xBR regarde a deux
# cases ; sans marge, les bords du sprite seraient calcules contre du vide et
# perdraient leur contour.
PAD = 2


def metric_of(rgba):
    """
    Distance percue, alpha compris.

    La luminance seule ne suffit pas ici. Les sprites de TowerFall ont des contours
    NOIRS, et en alpha premultiplie un pixel noir opaque et un pixel transparent ont
    tous deux une luminance nulle : xBR ne verrait aucune arete la ou se trouve
    justement le contour du personnage. On melange donc luminance et opacite.
    """
    c = rgba.astype(np.float32) / 255.0
    luma = c[..., :3] @ np.array([0.2126, 0.7152, 0.0722], np.float32)
    return 48.0 * (0.5 * luma + 0.5 * c[..., 3])


def grow(region, zoom, method, xbr):
    """Agrandit une sous-texture, bords repliques, sans deborder sur les voisines."""
    if method == "brut":
        return np.repeat(np.repeat(region, zoom, axis=0), zoom, axis=1)

    padded = np.pad(region, ((PAD, PAD), (PAD, PAD), (0, 0)), mode="edge")

    if method == "lisse":
        # Lanczos travaille sur les quatre canaux d'un coup. C'est correct ICI et
        # nulle part ailleurs : l'alpha du jeu est premultiplie, donc l'espace est
        # deja lineaire. En alpha droit, le meme calcul melangerait le noir des
        # pixels transparents et cernerait chaque sprite d'un halo sombre.
        h, w = padded.shape[:2]
        big = np.array(Image.fromarray(padded).resize(
            (w * zoom, h * zoom), Image.LANCZOS))
    else:
        big = xbr(padded, zoom, metric=metric_of(padded))

    cut = PAD * zoom
    return big[cut:big.shape[0] - cut, cut:big.shape[1] - cut]


def convert(name, zoom, method, xbr):
    png = os.path.join(GAME, name + ".png")
    xml = os.path.join(GAME, name + ".xml")

    src = np.array(Image.open(png).convert("RGBA"))
    tree = ET.parse(xml)
    root = tree.getroot()

    h, w = src.shape[:2]
    dst = np.zeros((h * zoom, w * zoom, 4), np.uint8)

    nodes = root.findall(".//SubTexture")
    print(f"{name} : {w}x{h} -> {w * zoom}x{h * zoom}, {len(nodes)} sous-textures")

    for n, node in enumerate(nodes):
        x = int(node.get("x"))
        y = int(node.get("y"))
        sw = int(node.get("width"))
        sh = int(node.get("height"))

        if sw <= 0 or sh <= 0:
            continue

        region = src[y:y + sh, x:x + sw]

        if region.shape[0] != sh or region.shape[1] != sw:
            print(f"  ! {node.get('name')} deborde de l'image, ignoree")
            continue

        dst[y * zoom:(y + sh) * zoom, x * zoom:(x + sw) * zoom] = grow(region, zoom, method, xbr)

        node.set("x", str(x * zoom))
        node.set("y", str(y * zoom))
        node.set("width", str(sw * zoom))
        node.set("height", str(sh * zoom))

        if (n + 1) % 100 == 0:
            print(f"  {n + 1}/{len(nodes)}")

    # La planche annonce son propre facteur : c'est lui qui dit au mod combien de texels
    # occupe une image. Sans cette marque il suppose 3, et une planche x4 se decouperait
    # au trois quarts.
    root.set("factor", str(zoom))

    # **Le facteur est dans le NOM, pour que les mesures coexistent.** Une seule planche
    # a la fois obligeait a regenerer - plusieurs minutes - a chaque essai, et la
    # precedente etait perdue. Les nommer separement permet de changer de finesse dans
    # les reglages et de relancer, sans rien reconstruire.
    stem = f"{name}_x{zoom}_{method}"

    os.makedirs(OUT, exist_ok=True)
    Image.fromarray(dst).save(os.path.join(OUT, stem + ".png"), optimize=True)
    tree.write(os.path.join(OUT, stem + ".xml"), encoding="UTF-8", xml_declaration=True)

    size = os.path.getsize(os.path.join(OUT, stem + ".png")) / 1e6
    print(f"  ecrit : {stem}.png ({size:.1f} Mo) et {stem}.xml")


def main():
    args = sys.argv[1:]

    method = "xbr"

    for flag, name in (("--brut", "brut"), ("--lisse", "lisse"), ("--xbr", "xbr")):
        if flag in args:
            method = name
            args = [a for a in args if a != flag]

    zoom = int(args[0]) if args else 3
    names = args[1:] or ["atlas", "bossAtlas", "bgAtlas", "menuAtlas"]

    grower = None

    if method == "xbr":
        import xbr2   # meme algorithme que le shader, cote CPU
        grower = xbr2.xbr

    print(f"agrandissement {method.upper()} x{zoom}")

    for name in names:
        convert(name, zoom, method, grower)


if __name__ == "__main__":
    main()
