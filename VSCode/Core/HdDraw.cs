using System;
using System.Reflection;
using FortRise;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// La compensation d'echelle, au seul endroit par ou tout passe : le dessin.
  ///
  /// **Les sous-textures portent deja les coordonnees agrandies** - c'est le
  /// rebranchement qui s'en est charge - donc il n'y a rien a traduire ici. Il reste
  /// deux choses a corriger, et aucune ne peut manquer : l'echelle, divisee par le
  /// facteur pour que le sprite occupe la meme place dans le monde, et l'origine,
  /// exprimee en texels donc multipliee d'autant. Oublier l'echelle donne un sprite
  /// trois fois trop grand ; oublier l'origine le decale d'un tiers de sa taille.
  ///
  /// **Le jeu ne dessine pas que des Image** : la classe Draw appelle SpriteBatch
  /// soixante-huit fois directement. C'est pourquoi la compensation vit ici, et non sur
  /// les constructeurs d'Image ou elle laissait passer tout le decor.
  /// </summary>
  public class HdDraw : IHookable
  {
    private const int F = HdRender.FACTOR;

    private static MethodInfo scaledDraw;

    private static int seen, matched;
    private static string firstMiss;

    /// <summary>Combien de dessins ont ete vus, combien reconnus comme HD.</summary>
    public static void Report()
    {
      Logger.Info($"[HD] compensation : {seen} dessins vus, {matched} reconnus"
          + $" | Live={HdAtlas.Live} | premier ecart : {firstMiss ?? "aucun"}");
      seen = matched = 0;
      firstMiss = null;
    }

    /// <summary>
    /// Ce dessin doit-il etre ramene a l'echelle du monde.
    ///
    /// **Deux familles, pas une.** La planche agrandie, evidemment. Mais aussi les
    /// cibles intermediaires qu'on a triplees : Level.CoreRender peint tout le jeu dans
    /// un avant-plan de la taille d'une salle, puis RECOPIE cette cible dans la page
    /// principale. Cette recopie est un dessin comme un autre, donc la matrice
    /// l'agrandit une seconde fois - une image deja en 960x720 posee en 2880x2160 dans
    /// une cible de 960x720, soit un neuvieme de la salle grossi trois fois. C'est le
    /// symptome observe a l'ecran, et il ne se voyait pas dans le compteur parce que
    /// cette texture n'est pas la planche.
    /// </summary>
    private static bool Recognised(Texture2D texture)
    {
      seen++;

      // La compensation ne fait qu'annuler la matrice : la ou celle-ci ne s'applique
      // pas, il n'y a rien a annuler. L'etirement final vers la fenetre dessine la page
      // principale, qui a exactement la taille d'une cible triplee - la compenser la
      // afficherait le jeu au tiers de la fenetre.
      if (!HdRender.Scaling)
      {
        return false;
      }

      if (HdAtlas.IsHd(texture) || HdRender.IsTripled(texture))
      {
        matched++;
        return true;
      }

      if (firstMiss == null && texture != null && HdAtlas.Sheet != null)
      {
        Texture2D sheet = HdAtlas.Sheet.Texture2D;
        firstMiss = $"dessine {texture.Width}x{texture.Height}#{texture.GetHashCode():X}"
            + $" vs planche {(sheet == null ? "nulle" : sheet.Width + "x" + sheet.Height + "#" + sheet.GetHashCode().ToString("X"))}";
      }

      return false;
    }

    public static void Load(IHarmony harmony)
    {
      MethodInfo vectorScale = null;
      MethodInfo floatScale = null;
      MethodInfo plain = null;
      MethodInfo plainClipped = null;

      foreach (MethodInfo method in typeof(SpriteBatch).GetMethods(
          BindingFlags.Public | BindingFlags.Instance))
      {
        if (method.Name != "Draw")
        {
          continue;
        }

        ParameterInfo[] p = method.GetParameters();

        // Seules les surcharges qui posent l'image par sa POSITION : celles qui donnent
        // un rectangle de destination fixent deja leur taille en clair.
        if (p.Length < 2 || p[1].ParameterType != typeof(Vector2))
        {
          continue;
        }

        if (p.Length == 9 && p[6].ParameterType == typeof(Vector2))
        {
          vectorScale = method;
        }
        else if (p.Length == 9 && p[6].ParameterType == typeof(float))
        {
          floatScale = method;
        }
        else if (p.Length == 3)
        {
          plain = method;
        }
        else if (p.Length == 4)
        {
          plainClipped = method;
        }
      }

      scaledDraw = vectorScale;

      if (vectorScale != null)
      {
        harmony.Patch(vectorScale, prefix: new HarmonyMethod(typeof(HdDraw), nameof(VectorScale_patch)));
      }

      if (floatScale != null)
      {
        harmony.Patch(floatScale, prefix: new HarmonyMethod(typeof(HdDraw), nameof(FloatScale_patch)));
      }

      // Sans echelle ni origine il n'y a rien a compenser : on redirige vers la
      // surcharge complete, qui sera compensee a son tour - une seule fois.
      foreach (MethodInfo method in new[] { plain, plainClipped })
      {
        if (method != null && scaledDraw != null)
        {
          harmony.Patch(method, prefix: new HarmonyMethod(typeof(HdDraw), nameof(Plain_patch)));
        }
      }

      Logger.Info($"[HD] Draw : vecteur={vectorScale != null} flottante={floatScale != null} "
          + $"brutes={(plain != null ? 1 : 0) + (plainClipped != null ? 1 : 0)}");
    }

    /// <summary>Les quelques premiers dessins de tuile, en clair, une seule fois.</summary>
    private static int traced;

    private static void VectorScale_patch(Texture2D texture, ref Vector2 position,
        ref Rectangle? sourceRectangle, ref Color color, ref float rotation,
        ref Vector2 origin, ref Vector2 scale)
    {
      if (!Recognised(texture))
      {
        return;
      }

      // Une tuile agrandie mesure 30 texels de source : c'est a elle qu'on s'interesse.
      if (traced < 4 && sourceRectangle.HasValue && sourceRectangle.Value.Width == 30)
      {
        traced++;
        Logger.Info($"[HD] tuile dessinee : pos {position.X},{position.Y}"
            + $" source {sourceRectangle.Value.Width}x{sourceRectangle.Value.Height}"
            + $" echelle {scale.X} -> {scale.X / F}");
      }

      origin *= F;
      scale /= F;
    }

    private static void FloatScale_patch(Texture2D texture, ref Vector2 origin, ref float scale)
    {
      if (!Recognised(texture))
      {
        return;
      }

      origin *= F;
      scale /= F;
    }

    private static bool Plain_patch(SpriteBatch __instance, object[] __args)
    {
      var texture = __args[0] as Texture2D;

      // La recopie de l'avant-plan passe justement par ici : Level.CoreRender appelle
      // Draw.Texture(cible, Vector2.Zero, Color.White), soit la surcharge a trois
      // arguments. C'est le dessin qui grossissait toute l'image.
      if (!Recognised(texture) || scaledDraw == null)
      {
        return true;
      }

      try
      {
        object source = __args.Length >= 4 ? __args[2] : null;
        object color = __args[__args.Length - 1];

        // Echelle neutre : c'est le patche de la surcharge complete qui divisera.
        scaledDraw.Invoke(__instance, new object[]
        {
          texture, __args[1], source, color, 0f, Vector2.Zero,
          Vector2.One, SpriteEffects.None, 0f
        });

        return false;
      }
      catch (Exception e)
      {
        Logger.Error("[HD] redirection Draw impossible : " + e.Message);
        return true;
      }
    }
  }
}
