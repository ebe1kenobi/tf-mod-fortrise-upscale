using System;
using System.Reflection;
using FortRise;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// Les dessins en TRANCHES : <c>Draw.SineTextureV</c>, <c>SineTextureH</c> et
  /// <c>TextureBannerV</c>.
  ///
  /// **Le seul endroit ou une origine melange deux unites.** Ces fonctions decoupent la
  /// texture en bandes de <c>sliceSize</c> texels, et posent chaque bande en decalant
  /// l'ORIGINE de <c>sliceSize x n</c>. Chez le jeu, texel et pixel se confondent. Sur
  /// une planche agrandie, la bande reste mesuree en texels - un pixel en x2 - alors que
  /// le decalage, passe par l'origine, est multiplie par <see cref="HdDraw"/> comme toute
  /// origine : deux pixels. D'ou une bande d'un pixel suivie d'un trou d'un pixel - le
  /// crane de fumee au-dessus des morts (un SineSprite a tranches de deux), les
  /// tentacules du miasma.
  ///
  /// La reponse est de refaire la boucle en comptant la bande en texels
  /// (<c>sliceSize x facteur</c>) et le decalage en pixels LOGIQUES, la mesure que
  /// HdDraw attend dans une origine. L'ondulation garde alors exactement sa forme
  /// d'origine : des bandes de deux pixels, decalees d'un pixel entier.
  ///
  /// Hors planche agrandie, rien ne change : on laisse la fonction du jeu travailler.
  /// </summary>
  public class HdSine : IHookable
  {
    /// <summary>La surcharge complete, celle ou finissent toutes les autres.</summary>
    private static readonly Type[] Full =
    [
      typeof(Monocle.Texture), typeof(Rectangle), typeof(Vector2), typeof(Vector2),
      typeof(Vector2), typeof(float), typeof(Color), typeof(SpriteEffects), typeof(float),
      typeof(float), typeof(int), typeof(float),
    ];

    private static bool reported;

    public static void Load(IHarmony harmony)
    {
      Hook(harmony, nameof(Draw.SineTextureV), nameof(SineV_patch));
      Hook(harmony, nameof(Draw.SineTextureH), nameof(SineH_patch));
      Hook(harmony, nameof(Draw.TextureBannerV), nameof(BannerV_patch));
    }

    /// <summary>Chaque accroche pour elle-meme : une qui manque ne coute pas les autres.</summary>
    private static void Hook(IHarmony harmony, string name, string patch)
    {
      try
      {
        MethodInfo method = AccessTools.Method(typeof(Draw), name, Full);

        if (method == null)
        {
          Logger.Error($"[HD] Draw.{name} introuvable : ses tranches restent espacees");
          return;
        }

        harmony.Patch(method, prefix: new HarmonyMethod(typeof(HdSine), patch));
      }
      catch (Exception e)
      {
        Logger.Error($"[HD] Draw.{name} non accroche : {e.Message}");
      }
    }

    private static bool SineV_patch(Monocle.Texture texture, Rectangle clipRect, Vector2 position,
        Vector2 origin, Vector2 scale, float rotation, Color color, SpriteEffects effects,
        float sineCounter, float amplitude, int sliceSize, float sliceAdd)
    {
      return Slices(texture, clipRect, position, origin, scale, rotation, color, effects,
          sineCounter, amplitude, sliceSize, sliceAdd, true, false);
    }

    private static bool SineH_patch(Monocle.Texture texture, Rectangle clipRect, Vector2 position,
        Vector2 origin, Vector2 scale, float rotation, Color color, SpriteEffects effects,
        float sineCounter, float amplitude, int sliceSize, float sliceAdd)
    {
      return Slices(texture, clipRect, position, origin, scale, rotation, color, effects,
          sineCounter, amplitude, sliceSize, sliceAdd, false, false);
    }

    private static bool BannerV_patch(Monocle.Texture texture, Rectangle clipRect, Vector2 position,
        Vector2 origin, Vector2 scale, float rotation, Color color, SpriteEffects effects,
        float sineCounter, float amplitude, int sliceSize, float sliceAdd)
    {
      return Slices(texture, clipRect, position, origin, scale, rotation, color, effects,
          sineCounter, amplitude, sliceSize, sliceAdd, true, true);
    }

    /// <summary>
    /// La boucle du jeu, a la bonne mesure. Rend vrai pour laisser l'original dessiner.
    /// </summary>
    /// <param name="vertical">Bandes horizontales empilees (V) ou colonnes (H).</param>
    /// <param name="banner">
    /// La banniere : l'ondulation croit du haut vers le bas, fixee a sa hampe.
    /// </param>
    private static bool Slices(Monocle.Texture texture, Rectangle clip, Vector2 position,
        Vector2 origin, Vector2 scale, float rotation, Color color, SpriteEffects effects,
        float counter, float amplitude, int sliceSize, float sliceAdd, bool vertical, bool banner)
    {
      int d = texture != null ? HdDraw.FactorOf(texture.Texture2D) : 0;

      if (d <= 1 || sliceSize <= 0)
      {
        return true;
      }

      try
      {
        position = new Vector2((float)Math.Floor(position.X), (float)Math.Floor(position.Y));

        // La bande en TEXELS : sliceSize pixels logiques de la planche agrandie.
        int step = sliceSize * d;
        int span = vertical ? clip.Height : clip.Width;

        for (int at = 0, n = 0; at < span; at += step, n++)
        {
          int size = Math.Min(step, span - at);

          Rectangle band = vertical
              ? new Rectangle(clip.X, clip.Y + at, clip.Width, size)
              : new Rectangle(clip.X + at, clip.Y, size, clip.Height);

          double wave = Math.Sin(counter + sliceAdd * n) * amplitude;

          if (banner)
          {
            wave *= at / (double)span;
          }

          // Le decalage en PIXELS LOGIQUES, comme toute origine que HdDraw recoit : il la
          // multipliera par le facteur, et la bande tombera juste sous la precedente.
          float across = (float)Math.Round(wave);
          float along = at / (float)d;

          Vector2 shift = vertical ? new Vector2(across, along) : new Vector2(along, across);

          Draw.SpriteBatch.Draw(texture.Texture2D, position, band, color, rotation,
              origin - shift, scale, effects, 0f);
        }

        return false;
      }
      catch (Exception e)
      {
        if (!reported)
        {
          reported = true;
          Logger.Error("[HD] trace en tranches : " + e.Message);
        }

        return true;
      }
    }
  }
}
