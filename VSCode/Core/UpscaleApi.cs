using Microsoft.Xna.Framework.Graphics;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// Ce qu'Upscale offre aux autres mods : la finesse du rendu, et le moyen de lui
  /// confier des textures deja fines.
  ///
  /// **Le probleme qu'elle resout** : un mod qui fabrique ses propres images - la forge
  /// du mod Archer - peut les dessiner deux ou trois fois plus fines qu'un sprite du jeu.
  /// Sans rien dire, Upscale les traite comme n'importe quelle texture : un texel pour un
  /// pixel du monde, donc un personnage deux ou trois fois trop grand. Ici le mod dit de
  /// combien sa texture est fine, et la compensation au dessin la ramene a sa place.
  ///
  /// Les appelants gardent leur propre copie de l'interface : l'interop de FortRise
  /// construit son proxy sur la FORME des membres. Toute addition ira donc dans une
  /// interface separee, jamais dans celle-ci.
  /// </summary>
  public interface IUpscaleHdApi
  {
    /// <summary>
    /// La finesse du rendu en service - 2, 3, 4... - ou 0 quand le rendu HD n'est pas
    /// en place. C'est la finesse de la CIBLE, pas celle de la planche du jeu.
    /// </summary>
    int GetHdFactor();

    /// <summary>
    /// Declare qu'une texture porte <paramref name="factor"/> texels par pixel du monde.
    ///
    /// Les tailles d'images de ses sprites doivent alors etre donnees en TEXELS, et
    /// leurs origines en pixels du MONDE : Upscale ne redecoupe rien, il divise l'echelle
    /// et multiplie l'origine au moment du dessin.
    /// </summary>
    void MarkHdTexture(Texture2D texture, int factor);
  }

  /// <summary>
  /// De combien une texture est agrandie. Interface SEPAREE de la precedente : un
  /// appelant qui la reclamerait a une version d'Upscale qui ne l'a pas perdrait sinon
  /// les deux.
  ///
  /// **Pour ceux qui LISENT l'atlas du jeu.** Une fois les planches rebranchees, une
  /// sous-texture comme player/bow0 vit dans une planche agrandie : ses pixels lus tels
  /// quels donnent une image deux ou trois fois trop grande. La forge du mod Archer y
  /// prend l'arc, le viseur et la gemme, et les ramene en x1 grace a ce facteur.
  /// </summary>
  public interface IUpscaleTextureApi
  {
    /// <summary>Texels par pixel du monde : 1 pour une texture ordinaire.</summary>
    int GetTextureFactor(Texture2D texture);
  }

  public class UpscaleApi : IUpscaleHdApi, IUpscaleTextureApi
  {
    public int GetTextureFactor(Texture2D texture)
    {
      if (HdAtlas.IsHd(texture))
      {
        return HdAtlas.SheetFactor;
      }

      int mod = HdAtlas.ModFactor(texture);
      return mod > 0 ? mod : 1;
    }

    public int GetHdFactor()
    {
      return HdRender.Live ? HdRender.Factor : 0;
    }

    public void MarkHdTexture(Texture2D texture, int factor)
    {
      HdAtlas.MarkModTexture(texture, factor);
    }
  }
}
