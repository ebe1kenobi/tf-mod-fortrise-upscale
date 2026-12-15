using System;
using System.IO;
using FortRise;
using Microsoft.Extensions.Logging;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// Upscale : le jeu est dessine en 320 sur 240 et etire d'un bloc jusqu'a l'ecran.
  /// Ce mod remplace cet etirement par un agrandissement qui reconstruit les
  /// diagonales.
  /// </summary>
  public class TFModFortRiseUpscaleModule : Mod
  {
    /// <summary>Le shader compile, livre avec le mod.</summary>
    private const string SHADER = "Content/Shaders/upscale.fxb";

    public static TFModFortRiseUpscaleModule Instance;

    private static Type[] Hookables = [
        typeof(MyScreen),
        typeof(HdRender),
        typeof(HdDraw),
        typeof(HdSine),
        typeof(HdReplay),
        typeof(HdMenuTrace),
        typeof(HdWideTrace),
    ];

    public static TFModFortRiseUpscaleSettings Settings =>
        Instance != null
            ? Instance.GetSettings<TFModFortRiseUpscaleSettings>()!
            : new TFModFortRiseUpscaleSettings();

    public TFModFortRiseUpscaleModule(IModContent content, IModuleContext context, ILogger logger)
        : base(content, context, logger)
    {
      Instance = this;
      TFModFortRiseUpscale.Logger.Init(logger);

      // Les octets seulement : la carte graphique n'existe pas encore a cet instant -
      // le module est construit avant la fenetre - et fabriquer l'effet ici ne
      // donnerait rien de bon. Voir Upscaler.Ready.
      try
      {
        using Stream stream = content.OpenStream(SHADER);
        Upscaler.Hold(stream);
      }
      catch (Exception e)
      {
        TFModFortRiseUpscale.Logger.Error(
            $"shader non lu ({SHADER}) : {e.InnerException?.Message ?? e.Message}");
      }

      // Les octets de l'atlas HD, pour la meme raison : le module est construit avant
      // la carte graphique, la texture ne peut pas encore etre fabriquee.
      HdAtlas.Hold(content);

      // Les versions HD des mods de contenu : on retient l'interop, on ne l'interroge
      // qu'a la premiere image, quand tous les mods sont charges.
      HdMods.Bind(context.Interop);

      foreach (var hookable in Hookables)
      {
        // Un accrochage qui echoue ne doit pas empecher le JEU de demarrer. Le prix
        // d'un filtre absent est une ligne de journal ; celui d'un jeu qui ne se lance
        // plus est la soiree.
        try
        {
          hookable.GetMethod(nameof(IHookable.Load))!.Invoke(null, [context.Harmony]);
        }
        catch (Exception e)
        {
          TFModFortRiseUpscale.Logger.Error(
              $"{hookable.Name} non accroche : {e.InnerException?.Message ?? e.Message}");
        }
      }
    }

    public override ModuleSettings CreateSettings()
    {
      return new TFModFortRiseUpscaleSettings();
    }

    /// <summary>Voir <see cref="IUpscaleHdApi"/> : la forge du mod Archer s'en sert.</summary>
    public override object GetApi()
    {
      return new UpscaleApi();
    }

    /// <summary>
    /// Ecrit les reglages sur disque tout de suite.
    ///
    /// FortRise ne les enregistre qu'en sortant du menu Options : une valeur changee
    /// juste avant de fermer le jeu resterait en memoire et serait perdue. SaveSettings
    /// est interne cote FortRise, d'ou la reflexion - le meme detour que les autres
    /// mods du depot.
    /// </summary>
    public static void SaveSettingsNow()
    {
      if (Instance == null)
      {
        return;
      }

      try
      {
        var method = typeof(Mod).GetMethod("SaveSettings",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        method?.Invoke(Instance, null);
      }
      catch (Exception e)
      {
        TFModFortRiseUpscale.Logger.Info("[Upscale] reglages non enregistres : " + e.Message);
      }
    }
  }
}
