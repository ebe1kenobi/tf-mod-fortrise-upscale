using System;
using FortRise;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;
using TowerFall;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// Le seul accrochage du mod : une ligne avant l'etirement final.
  ///
  /// **Un prefixe qui laisse passer l'original.** Il ne remplace rien : il pose l'effet
  /// et les dimensions, puis le rendu du jeu se deroule exactement comme d'habitude -
  /// y compris le dessin en quatre exemplaires qui fait le tremblement d'ecran, qu'il
  /// aurait fallu recopier si l'on avait remplace la methode. Le mod est donc aveugle
  /// a tout ce que le jeu fait de son image, et c'est ce qui le rend sur.
  /// </summary>
  public class MyScreen : IHookable
  {
    public static void Load(IHarmony harmony)
    {
      harmony.Patch(
          AccessTools.DeclaredMethod(typeof(Screen), nameof(Screen.Render)),
          prefix: new HarmonyMethod(typeof(MyScreen), nameof(Render_patch)),
          postfix: new HarmonyMethod(typeof(MyScreen), nameof(Render_post)));

      // PadRender dessine les panneaux ornementaux sur les cotes, APRES Render et
      // directement dans la fenetre. Mesure a l'ecran : sans cette garde ils sortaient
      // trois fois trop larges et recouvraient le jeu jusqu'au milieu de l'image.
      var pad = AccessTools.DeclaredMethod(typeof(Screen), nameof(Screen.PadRender));

      if (pad != null)
      {
        harmony.Patch(pad,
            prefix: new HarmonyMethod(typeof(MyScreen), nameof(Pad_patch)),
            postfix: new HarmonyMethod(typeof(MyScreen), nameof(Pad_post)));
      }
    }

    public static void Render_patch(Screen __instance)
    {
      try
      {
        // Le rendu agrandi se met en place ici, a la premiere image : la carte
        // graphique existe, ce qui n'etait pas le cas a la construction du module.
        if (TFModFortRiseUpscaleModule.Settings.Hd)
        {
          HdRender.Apply(__instance);

          // Le reciblage des planches est separable du rendu agrandi : voir le reglage.
          if (TFModFortRiseUpscaleModule.Settings.Textures)
          {
            HdAtlas.Apply();
            WatchScene();
          }

          // Les versions fines livrees par les mods de contenu ne dependent PAS de ce
          // reglage : elles ne coutent presque rien en memoire, contrairement aux
          // planches du jeu, et une tour dessinee en x3 doit l'etre meme planches
          // du jeu eteintes.
          HdMods.Tick();
        }

        // La capture comparative se fait ICI : la cible du jeu est complete, et rien
        // n'est encore parti vers la fenetre.
        if (TFModFortRiseUpscaleModule.Settings.Hd)
        {
          HdShot.Tick(__instance);
        }

        HdWideTrace.Tick(__instance);

        // L'etirement final va de la cible vers la fenetre : la matrice du rendu
        // agrandi ne doit pas s'y appliquer une seconde fois.
        HdRender.BeginBlit();

        // Mais l'echelle qu'il LIT, pour le tremblement, reste la logique : voir
        // HdRender.InScreenRender. Rabaisse par Render_post.
        HdRender.InScreenRender = true;

        Upscaler.Attach(__instance);
      }
      catch (Exception e)
      {
        Logger.Error("MyScreen.Render_patch: " + e.Message);
      }
    }

    /// <summary>La scene vue au passage precedent, pour reperer un changement de salle.</summary>
    private static Scene lastScene;

    /// <summary>
    /// Rebranche les planches quand on change de scene.
    ///
    /// **Un seul reciblage au lancement ne suffit pas.** Ce qui naît plus tard - a
    /// l'entree d'un match, quand le jeu refabrique ses sous-textures a partir de
    /// l'atlas d'origine - n'a jamais ete vu par notre passage unique.
    ///
    /// On surveille la SCENE plutot que d'accrocher le chargement de niveau : c'est
    /// gratuit, cela ne depend d'aucune methode interne susceptible d'etre renommee, et
    /// cela couvre tous les chemins d'entree - versus, entrainement, coop - sans avoir a
    /// les connaitre.
    /// </summary>
    private static void WatchScene()
    {
      Scene now = Engine.Instance?.Scene;

      if (ReferenceEquals(now, lastScene))
      {
        return;
      }

      lastScene = now;
      HdAtlas.Refresh();

      // A chaque scene et non une seule fois : un mod dont les textures n'etaient pas
      // encore dans l'atlas a la premiere image est repris ici.
      HdMods.Apply();
    }

    private static readonly AccessTools.FieldRef<Screen, float> ScaleField =
        AccessTools.FieldRefAccess<Screen, float>("scale");

    // L'echelle privee de l'ecran, telle qu'on l'a trouvee avant PadRender.
    private static float padScale;

    /// <summary>
    /// Les panneaux lateraux se dessinent en pixels d'ecran, pas en monde.
    ///
    /// PadRender fait aussi glisser les panneaux de PadOffset x le CHAMP scale - celui
    /// qu'on a divise par le facteur pour que la cible agrandie remplisse la fenetre. Le
    /// glissement etait donc F fois trop court. On lui rend l'echelle reelle le temps de
    /// ce dessin, et Pad_post remet la divisee.
    /// </summary>
    public static void Pad_patch(Screen __instance)
    {
      HdWideTrace.Pad(__instance);
      HdRender.BeginBlit();

      padScale = 0f;
      if (HdRender.Live && __instance.PadOffset != 0f)
      {
        padScale = ScaleField(__instance);
        ScaleField(__instance) = padScale * HdRender.Factor;
      }
    }

    public static void Pad_post(Screen __instance)
    {
      if (padScale > 0f)
      {
        ScaleField(__instance) = padScale;
        padScale = 0f;
      }

      // Apres les panneaux, dernier dessin de l'image : rien ne le recouvre.
      Badge(__instance);

      Render_post();
    }

    /// <summary>
    /// La finesse du rendu agrandi, en petit dans le coin superieur gauche de la fenetre.
    /// Rien quand le rendu agrandi n'est pas en place.
    ///
    /// En pixels de FENETRE : on est entre l'etirement final et la remise de la matrice,
    /// rien n'est agrandi ni compense. Les lettres ont la taille d'un texte du jeu :
    /// un pixel de police par pixel du jeu a l'ecran (hauteur / 240).
    /// </summary>
    private static void Badge(Screen screen)
    {
      if (!HdRender.Live || !TFModFortRiseUpscaleModule.Settings.Badge)
      {
        return;
      }

      try
      {
        // Une lettre a la taille d'un texte du jeu : un pixel de la police = un pixel du
        // jeu a l'ecran (hauteur de l'image / 240), quels que soient la fenetre et le
        // facteur. L'ancienne regle (hauteur / 480) donnait 8 px en 900 de haut : Eric le
        // trouvait illisible en x3 (2026-12-10).
        // Hauteur de la FENETRE (tampon d'affichage) : DrawRect est faussee par la
        // division d'echelle du rendu agrandi et rendait toujours 1 (vu en jeu en x3).
        int high = Draw.SpriteBatch.GraphicsDevice.PresentationParameters.BackBufferHeight;
        float size = Math.Max(1, (float)Math.Round((high > 0 ? high : screen.DrawRect.Height) / 240f));

        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend,
            SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);

        Draw.OutlineTextJustify(TFGame.Font, "x" + HdRender.Factor,
            new Vector2(4f * size, 3f * size), Color.White * 0.85f, Color.Black * 0.85f,
            Vector2.Zero, size);

        Draw.SpriteBatch.End();
      }
      catch (Exception e)
      {
        Logger.Error("MyScreen.Badge: " + e.Message);
      }
    }

    public static void Render_post()
    {
      // Le message AVANT de rendre la matrice : il se dessine en coordonnees de
      // fenetre, comme l'etirement qui vient de se produire.
      if (TFModFortRiseUpscaleModule.Settings.Hd)
      {
        HdShot.Notice();
      }

      HdRender.InScreenRender = false;
      HdRender.EndBlit();
    }
  }
}
