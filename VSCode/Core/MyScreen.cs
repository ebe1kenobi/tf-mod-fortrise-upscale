using System;
using FortRise;
using HarmonyLib;
using Monocle;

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
            postfix: new HarmonyMethod(typeof(MyScreen), nameof(Render_post)));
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
            HdMods.Tick();
          }
        }

        // La capture comparative se fait ICI : la cible du jeu est complete, et rien
        // n'est encore parti vers la fenetre.
        if (TFModFortRiseUpscaleModule.Settings.Hd)
        {
          HdShot.Tick(__instance);
        }

        // L'etirement final va de la cible vers la fenetre : la matrice du rendu
        // agrandi ne doit pas s'y appliquer une seconde fois.
        HdRender.BeginBlit();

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

    /// <summary>Les panneaux lateraux se dessinent en pixels d'ecran, pas en monde.</summary>
    public static void Pad_patch()
    {
      HdRender.BeginBlit();
    }

    public static void Render_post()
    {
      // Le message AVANT de rendre la matrice : il se dessine en coordonnees de
      // fenetre, comme l'etirement qui vient de se produire.
      if (TFModFortRiseUpscaleModule.Settings.Hd)
      {
        HdShot.Notice();
      }

      HdRender.EndBlit();
    }
  }
}
