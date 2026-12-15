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
  /// deux choses a corriger, et aucune ne peut manquer : l'echelle, divisee pour que le
  /// sprite occupe la meme place dans le monde, et l'origine, exprimee en texels donc
  /// multipliee d'autant. Oublier l'echelle donne un sprite trop grand ; oublier
  /// l'origine le decale d'une fraction de sa taille.
  ///
  /// **Le jeu ne dessine pas que des Image** : la classe Draw appelle SpriteBatch
  /// soixante-huit fois directement. C'est pourquoi la compensation vit ici, et non sur
  /// les constructeurs d'Image ou elle laissait passer tout le decor.
  /// </summary>
  public class HdDraw : IHookable
  {
    private static MethodInfo scaledDraw;

    private static int seen, matched;
    private static string firstMiss;

    /// <summary>Combien de dessins ont ete vus, combien reconnus. Muet hors diagnostic.</summary>
    public static void Report()
    {
      if (!TFModFortRiseUpscaleModule.Settings.Diagnostic)
      {
        return;
      }

      Logger.Info($"[HD] compensation : {seen} dessins vus, {matched} reconnus"
          + $" | rendu x{HdRender.Factor}, planche x{HdAtlas.SheetFactor}"
          + $" | premier ecart : {firstMiss ?? "aucun"}");

      seen = matched = 0;
      firstMiss = null;
    }

    /// <summary>
    /// De combien ce dessin doit redescendre, ou zero s'il ne doit pas bouger.
    ///
    /// **Deux familles, et deux diviseurs differents.** La planche agrandie redescend de
    /// SON propre facteur, celui du fichier : c'est lui qui dit combien de texels occupe
    /// une image. Les cibles intermediaires, elles, redescendent du facteur de RENDU,
    /// puisque c'est la matrice qui les a agrandies. Confondre les deux ne se voit pas
    /// tant que les deux valent trois.
    ///
    /// La seconde famille est facile a oublier : Level.CoreRender peint tout le jeu dans
    /// un avant-plan de la taille d'une salle, puis RECOPIE cette cible dans la page
    /// principale. Cette recopie est un dessin comme un autre, donc la matrice
    /// l'agrandit une seconde fois - une image deja en 960x720 posee en 2880x2160 dans
    /// une cible de 960x720, soit un neuvieme de la salle grossi trois fois.
    /// </summary>
    private static int Divisor(Texture2D texture)
    {
      seen++;

      // Un controle bon marche, de loin en loin : les coordonnees qu'on a posees sur les
      // sous-textures d'archer y sont-elles restees. Le champ est public, donc reecrire
      // par-dessus ne coute rien a personne et ne previent pas.
      if ((seen & 0xFFFF) == 0)
      {
        HdAtlas.CheckDrift();
      }

      return FactorOf(texture, true);
    }

    /// <summary>
    /// Le diviseur de <see cref="Divisor"/>, sans rien compter : pour qui doit le
    /// connaitre AVANT de dessiner - le trace en tranches, voir HdSine.
    /// </summary>
    public static int FactorOf(Texture2D texture)
    {
      return FactorOf(texture, false);
    }

    private static int FactorOf(Texture2D texture, bool count)
    {
      // La compensation ne fait qu'annuler la matrice : la ou celle-ci ne s'applique
      // pas, il n'y a rien a annuler. L'etirement final vers la fenetre dessine la page
      // principale, qui a exactement la taille d'une cible agrandie - la compenser la
      // afficherait le jeu au tiers de la fenetre.
      if (!HdRender.Scaling)
      {
        return 0;
      }

      if (HdAtlas.IsHd(texture))
      {
        if (count) { matched++; }
        return HdAtlas.SheetFactor;
      }

      // Une texture qu'un autre mod a declaree fine redescend de SON facteur : un
      // dessin en x2 reste en x2 meme quand le rendu est en x3.
      int mod = HdAtlas.ModFactor(texture);

      if (mod > 0 && HdRender.Live)
      {
        if (count) { matched++; }
        return mod;
      }

      if (HdRender.IsTripled(texture))
      {
        if (count) { matched++; }
        return HdRender.Factor;
      }

      if (count && firstMiss == null && texture != null && HdAtlas.Sheet != null)
      {
        firstMiss = $"{texture.Width}x{texture.Height}";
      }

      return 0;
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

    private static int traced, outside, culprit, regridded;

    /// <summary>
    /// Remet a l'echelle une decoupe restee a la mesure du jeu sur une planche agrandie.
    ///
    /// **Corriger AU DESSIN, apres avoir cherche en vain qui pose ces decoupes.** Le
    /// decoupage n'est presente qu'une fois par session, SwapSubtexture n'est jamais
    /// appele, et les cases arrivent pourtant a douze texels dans une planche qui en
    /// reserve trente-six. Peu importe desormais d'ou elles viennent : le dessin est le
    /// seul endroit par ou tout passe.
    ///
    /// **Le critere est EXACT, et c'est ce qui le distingue des precedents.** On agrandit
    /// la lecture autour de l'origine de sa case, puis l'on regarde si elle tient encore
    /// dedans. Une decoupe restee a la mesure du jeu couvre un tiers de la case : la
    /// tripler la fait tenir tout juste. Une decoupe deja juste couvre toute la case :
    /// la tripler la ferait deborder, et l'on n'y touche pas. Aucun seuil, aucune
    /// divisibilite, aucun pari - la case elle-meme rend le verdict.
    /// </summary>
    private static void Regrid(Texture2D texture, ref Rectangle? sourceRectangle)
    {
      if (!sourceRectangle.HasValue || !HdAtlas.RectAt(texture, sourceRectangle.Value, out Rectangle home))
      {
        return;
      }

      int f = HdAtlas.SheetFactor;
      Rectangle s = sourceRectangle.Value;

      var grown = new Rectangle(
          home.X + (s.X - home.X) * f,
          home.Y + (s.Y - home.Y) * f,
          s.Width * f,
          s.Height * f);

      if (grown.Right > home.Right || grown.Bottom > home.Bottom
          || grown.X < home.X || grown.Y < home.Y)
      {
        return;
      }

      sourceRectangle = grown;

      if (regridded < 4 && TFModFortRiseUpscaleModule.Settings.Diagnostic)
      {
        regridded++;
        Logger.Info($"[HD] decoupe remise a l'echelle : {s.Width}x{s.Height} en {s.X},{s.Y} "
            + $"-> {grown.Width}x{grown.Height} en {grown.X},{grown.Y} "
            + $"(case {home.Width}x{home.Height} en {home.X},{home.Y})");
      }
    }

    private static int playerDraws, ticks, shown;

    /// <summary>
    /// Compte les lectures qui visent une case d'archer, et le dit chaque seconde.
    ///
    /// **C'est la question qu'aucune des huit tentatives n'avait posee.** On a cherche
    /// pourquoi l'archer lisait au mauvais endroit, sans jamais verifier qu'il lisait.
    /// Un sprite invisible peut aussi bien viser du vide que ne pas etre dessine du
    /// tout, et ce sont deux pannes sans rapport - l'une est un probleme de
    /// coordonnees, l'autre un probleme d'entite ou de visibilite.
    ///
    /// Un chiffre par seconde suffit a trancher : beaucoup au premier match, zero au
    /// second, et l'on saura enfin de quel cote chercher.
    /// </summary>
    private static void CountPlayers(Texture2D texture, Rectangle? source,
        Vector2 position, Vector2 origin, Vector2 scale)
    {
      if (!TFModFortRiseUpscaleModule.Settings.Diagnostic || !source.HasValue)
      {
        return;
      }

      if (HdAtlas.LooksLikePlayer(texture, source.Value))
      {
        playerDraws++;

        // **Les parametres exacts d'un dessin de corps, deux par intervalle.**
        //
        // Le compteur a montre que l'archer EST dessine au second match, au bon endroit
        // de la bonne planche - donc ce n'est pas une affaire de coordonnees de source.
        // Restent la position, l'echelle et l'origine : un sprite compense deux fois
        // sortirait a un neuvieme de sa taille, ce qui donnerait exactement les menus
        // debris decrits a hauteur de tete. Ces trois nombres tranchent.
        if (shown < 2)
        {
          shown++;

          Rectangle s = source.Value;

          Logger.Info($"[HD] corps : pos {position.X:0.#},{position.Y:0.#} "
              + $"source {s.X},{s.Y} {s.Width}x{s.Height} "
              + $"origine {origin.X:0.#},{origin.Y:0.#} echelle {scale.X:0.###}");
        }
      }

      // Soixante images : une ligne par seconde, quel que soit le nombre de dessins.
      if (++ticks < 60 * 400)
      {
        return;
      }

      ticks = 0;
      shown = 0;
      Logger.Info($"[HD] archers dessines : {playerDraws} lectures sur une case d'archer");
      playerDraws = 0;
    }

    /// <summary>
    /// Detecte le SYMPTOME plutot qu'une cause supposee : une lecture hors planche.
    ///
    /// Un sprite invisible est un sprite dont le rectangle source sort de sa texture -
    /// quelle qu'en soit la raison. Apres quatre hypotheses fausses sur le mecanisme,
    /// c'est le fait lui-meme qu'il faut observer : les nombres diront ce qu'aucune
    /// deduction n'a su trouver.
    /// </summary>
    private static void CheckBounds(Texture2D texture, Rectangle? source)
    {
      if (texture == null || !source.HasValue || outside >= 8
          || !TFModFortRiseUpscaleModule.Settings.Diagnostic)
      {
        return;
      }

      Rectangle s = source.Value;

      // La zone ou les archers vont lire par erreur, relevee sur la planche temoin :
      // corpses/pink_alt/normal, en 2298,4389. On demande la pile d'appel LA, une fois.
      if (culprit == 0 && HdAtlas.IsHd(texture)
          && s.X >= 2298 && s.X < 2514 && s.Y >= 4389 && s.Y < 4449)
      {
        culprit = 1;
        Logger.Error($"[HD] QUI dessine dans les cadavres : source {s.X},{s.Y} "
            + $"{s.Width}x{s.Height}\n{Environment.StackTrace}");
      }

      bool inside = s.Left >= 0 && s.Top >= 0
          && s.Right <= texture.Width && s.Bottom <= texture.Height;

      // Dans la planche ne suffit pas : encore faut-il tomber sur une image ATTRIBUEE.
      bool onSprite = !HdAtlas.IsHd(texture) || HdAtlas.Attributed(texture, s);

      if (inside && onSprite)
      {
        return;
      }

      outside++;

      // Une seule pile d'appel suffit, et elle coute cher : c'est elle qui nomme le
      // code fautif au lieu de nous laisser deviner quel mecanisme est en cause.
      if (outside == 1)
      {
        Logger.Error("[HD] pile d'appel de la premiere lecture fautive :\n"
            + Environment.StackTrace);
      }

      Logger.Error($"[HD] LECTURE VIDE ({outside}) : source {s.X},{s.Y} {s.Width}x{s.Height}"
          + $" dans une texture {texture.Width}x{texture.Height}"
          + $" | dans les bords={inside} sur une image={onSprite}"
          + $" | planche HD={HdAtlas.IsHd(texture)}");
    }

    private static void VectorScale_patch(Texture2D texture, ref Vector2 position,
        ref Rectangle? sourceRectangle, ref Vector2 origin, ref Vector2 scale)
    {
      CheckBounds(texture, sourceRectangle);
      CountPlayers(texture, sourceRectangle, position, origin, scale);

      int d = Divisor(texture);

      if (d == 0)
      {
        return;
      }

      // Ce qui se dessine PAR-DESSUS le jeu, dans la fenetre, est invisible aux
      // captures : c'est la seule facon de l'observer.
      if (traced < 8 && HdRender.InPost && sourceRectangle.HasValue
          && TFModFortRiseUpscaleModule.Settings.Diagnostic)
      {
        traced++;

        Monocle.Screen screen = Monocle.Engine.Instance?.Screen;
        Rectangle s = sourceRectangle.Value;

        Logger.Info($"[HD] post : pos {position.X:0.#},{position.Y:0.#}"
            + $" source {s.Width}x{s.Height} origine {origin.X:0.#},{origin.Y:0.#}"
            + $" echelle {scale.X:0.##} | ecran largeur {screen?.Width} "
            + $"echelle {screen?.Scale:0.##} zone {screen?.DrawRect}");
      }

      origin *= d;
      scale /= d;
    }

    private static void FloatScale_patch(Texture2D texture, ref Vector2 origin, ref float scale)
    {
      int d = Divisor(texture);

      if (d == 0)
      {
        return;
      }

      origin *= d;
      scale /= d;
    }

    /// <summary>
    /// Les surcharges sans echelle, renvoyees vers la surcharge complete.
    ///
    /// La recopie de l'avant-plan passe justement par ici : Level.CoreRender appelle
    /// Draw.Texture(cible, Vector2.Zero, Color.White), soit la surcharge a trois
    /// arguments. C'est le dessin qui grossissait toute l'image.
    /// </summary>
    private static bool Plain_patch(SpriteBatch __instance, object[] __args)
    {
      var texture = __args[0] as Texture2D;

      // On ne compte pas ce passage : la surcharge complete verra le meme dessin, et
      // le compter deux fois fausserait le compteur d'un facteur deux.
      if (scaledDraw == null
          || !HdAtlas.IsHd(texture) && !HdRender.IsTripled(texture) && HdAtlas.ModFactor(texture) == 0)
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
