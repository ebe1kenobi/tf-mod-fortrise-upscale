using FortRise;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// Un seul reglage, parce qu'il n'y a qu'une decision a prendre.
  ///
  /// Le choix se fait a l'oeil et se change en cours de partie : chaque image relit le
  /// reglage, il n'y a donc rien a relancer pour comparer.
  /// </summary>
  public class TFModFortRiseUpscaleSettings : ModuleSettings
  {
    /// <summary>0 aucun, 1 net, 2 scale2x. Voir <see cref="Upscaler"/>.</summary>
    public int Filter { get; set; } = Upscaler.FilterScale2x;

    private static string NameOf(int index)
    {
      return index >= 0 && index < Upscaler.FilterNames.Length
          ? Upscaler.FilterNames[index]
          : Upscaler.FilterNames[0];
    }

    /// <summary>
    /// Rendu interne agrandi (960x720 au lieu de 320x240).
    ///
    /// **Eteint par defaut, et volontairement.** Il touche au rendu du jeu ENTIER et de
    /// tous les autres mods installes ; tant qu'il n'a pas fait ses preuves, il ne doit
    /// pas s'inviter chez ceux qui n'ont installe ce mod que pour le filtre. Il ne
    /// s'applique qu'au lancement du jeu.
    /// </summary>
    public bool Hd { get; set; } = false;

    public override void Create(ISettingsCreate settings)
    {
      settings.CreateOptions("filter", NameOf(Filter), Upscaler.FilterNames,
          (x) => { Filter = x.Item2; TFModFortRiseUpscaleModule.SaveSettingsNow(); });

      settings.CreateOnOff("hd render (restart)", Hd,
          (x) => { Hd = x; TFModFortRiseUpscaleModule.SaveSettingsNow(); });
    }
  }
}
