using System;
using System.Collections.Generic;
using FortRise;
using HarmonyLib;
using Monocle;
using TowerFall;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// De quoi trancher sur le defilement des menus, plutot que de continuer a supposer.
  ///
  /// <b>Rien dans le calcul du defilement ne depend de la resolution</b>, et c'est
  /// justement ce qui bloque le diagnostic. Le jeu borne la camera d'interface a
  /// <c>MaxUICameraY</c>, que chaque ecran pose en unites de mise en page - "45 + n x 12"
  /// pour la liste des mods, "dernier Y - 180" pour les ecrans du mod Archer. Aucune de
  /// ces formules ne lit la taille de l'ecran, donc le defilement ne PEUT pas se derégler
  /// par le seul fait d'agrandir le rendu. La cause est ailleurs, dans un etat qui ne se
  /// lit pas dans le code.
  ///
  /// <b>Les deux hypotheses restantes se distinguent par une seule mesure.</b> Ou bien la
  /// camera ne bouge pas - et c'est le bornage qui est en cause - ou bien elle bouge et
  /// l'image ne suit pas, et c'est la matrice. Une ligne par mouvement demande, disant ce
  /// qu'on a demande, a quoi c'etait borne et ou la camera se trouvait, separe les deux
  /// sans rien deviner.
  ///
  /// Muet hors diagnostic : c'est une sonde, pas une fonction.
  /// </summary>
  public class HdMenuTrace : IHookable
  {
    public static void Load(IHarmony harmony)
    {
      var tween = AccessTools.DeclaredMethod(typeof(MainMenu),
          nameof(MainMenu.TweenUICameraToY));

      if (tween == null)
      {
        Logger.Error("[HD] MainMenu.TweenUICameraToY introuvable : defilement non trace");
        return;
      }

      harmony.Patch(tween, postfix: new HarmonyMethod(typeof(HdMenuTrace), nameof(Tween_post)));
    }

    /// <summary>Le dernier etat rapporte, pour ne pas repeter une ligne identique.</summary>
    private static string last;

    private static void Tween_post(MainMenu __instance, float y)
    {
      try
      {
        if (!TFModFortRiseUpscaleModule.Settings.Diagnostic || __instance == null)
        {
          return;
        }

        CameraLayer ui = __instance.UILayer;

        // La camera est lue APRES l'appel : sur le chemin direct - avant que le menu
        // n'ait commence, ou juste apres un changement d'ecran - elle est deja posee,
        // tandis que sur le chemin anime elle porte encore la valeur de depart. La
        // difference entre les deux lignes dit lequel des deux a servi.
        string line = $"[HD] menu {__instance.State} : demande y={y:0.#}"
            + $" borne={__instance.MaxUICameraY:0.#}"
            + $" camera={(ui?.Camera != null ? ui.Camera.Y : float.NaN):0.#}"
            + $" items={Items(__instance)}";

        if (line == last)
        {
          return;
        }

        last = line;
        Logger.Info(line);
      }
      catch (Exception e)
      {
        Logger.Error("HdMenuTrace.Tween_post: " + e.Message);
      }
    }

    /// <summary>
    /// Combien d'elements de menu, et jusqu'ou ils descendent.
    ///
    /// <b>C'est le nombre qui manque pour conclure.</b> Un dernier element a 600 sous une
    /// borne de 400 dit que le bornage est trop bas ; le meme a 600 sous une borne de 600
    /// dit que le bornage est juste et que le defaut est au dessin. Aucune lecture du code
    /// ne donne cette valeur, parce qu'elle depend de ce que les mods installes ont ajoute.
    /// </summary>
    private static string Items(MainMenu menu)
    {
      int count = 0;
      float low = 0f;

      foreach (KeyValuePair<int, Layer> layer in menu.Layers)
      {
        foreach (Entity entity in layer.Value.Entities)
        {
          if (entity is not MenuItem)
          {
            continue;
          }

          count++;
          low = Math.Max(low, entity.Y);
        }
      }

      return $"{count} jusqu'a y={low:0.#}";
    }
  }
}
