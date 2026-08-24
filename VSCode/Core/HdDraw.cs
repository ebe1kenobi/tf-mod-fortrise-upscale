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

    private static void VectorScale_patch(Texture2D texture, ref Vector2 origin, ref Vector2 scale)
    {
      if (!HdAtlas.IsHd(texture))
      {
        return;
      }

      origin *= F;
      scale /= F;
    }

    private static void FloatScale_patch(Texture2D texture, ref Vector2 origin, ref float scale)
    {
      if (!HdAtlas.IsHd(texture))
      {
        return;
      }

      origin *= F;
      scale /= F;
    }

    private static bool Plain_patch(SpriteBatch __instance, object[] __args)
    {
      var texture = __args[0] as Texture2D;

      if (!HdAtlas.IsHd(texture) || scaledDraw == null)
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
