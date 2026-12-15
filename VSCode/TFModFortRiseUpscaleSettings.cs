using System;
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

    /// <summary>
    /// Finesse du rendu interne : 2 donne 640x480, 3 donne 960x720, 6 donne 1920x1440.
    ///
    /// **Ce n'est pas le facteur de la planche HD**, qui vaut 3 dans le fichier livre.
    /// Monter au-dela lisse davantage et pose les sprites sur des fractions de pixel
    /// plus fines, mais n'invente aucun detail : pour en gagner vraiment il faut
    /// regenerer les planches a la meme mesure.
    ///
    /// Le cout est quadratique - x6 fabrique neuf fois plus de pixels que x2 - et sur
    /// une carte modeste la memoire parle avant l'oeil.
    /// </summary>
    public int Scale { get; set; } = 3;

    /// <summary>
    /// Comment les planches livrees ont ete agrandies : xbr, brut ou lisse.
    ///
    /// Aucune n'ajoute d'information - la source ne change pas - elles repartissent
    /// autrement ce qui existe. **brut** garde l'image du jeu au pixel pres et sert de
    /// base pour repeindre ; **xbr** reconstruit les diagonales ; **lisse** adoucit tout
    /// sans savoir que la source est du pixel art.
    /// </summary>
    public string Method { get; set; } = "xbr";

    /// <summary>
    /// Finesse de la PLANCHE, si on veut la decoupler du rendu. 0 = suit le rendu.
    ///
    /// **C'est le reglage qui decide du poids.** En memoire video la planche ecrase
    /// tout le reste : 302 Mo en x6 contre 75 en x3, quand la cible de rendu en x6 ne
    /// coute que 11 Mo. Une machine qui ne digere pas le x6 peut donc tres bien rendre
    /// en x6 avec une planche x3.
    ///
    /// Ce qu'on y perd : la planche ne tombe plus texel pour pixel et la carte graphique
    /// la reechantillonne, donc l'image s'adoucit un peu. Ce qu'on n'y perd pas :
    /// l'information, puisque toutes les planches viennent de la meme source.
    /// </summary>
    public int SheetScale { get; set; } = 0;

    /// <summary>
    /// Agrandir aussi l'atlas des MENUS. Eteint par defaut.
    ///
    /// Les fonds de salle et les boss suivent le jeu sans qu'on ait a le demander : les
    /// laisser en basse definition pendant que les archers sont nets donnerait un
    /// melange incoherent. Les menus sont un cas a part - ce n'est pas le jeu, c'est le
    /// titre et l'habillage, et le pixel franc d'origine s'y defend tres bien.
    /// </summary>
    public bool Menus { get; set; } = false;

    /// <summary>
    /// Rebrancher les planches agrandies. Separe du rendu, et pas seulement pour
    /// diagnostiquer.
    ///
    /// **Ce sont deux choses distinctes.** Le rendu agrandi pose les sprites sur des
    /// fractions de pixel - le mouvement et la rotation des fleches y gagnent - sans
    /// rien changer aux textures. Le reciblage, lui, remplace les textures. On peut
    /// vouloir le premier sans le second : c'est gratuit en memoire, et c'est aussi la
    /// facon de savoir laquelle des deux moities cause un defaut.
    /// </summary>
    public bool Textures { get; set; } = true;

    /// <summary>
    /// Affiche la finesse du rendu (x2 ... x6) en petit, en haut a gauche de la fenetre.
    /// Rien ne s'affiche quand le rendu agrandi n'est pas en place.
    /// </summary>
    public bool Badge { get; set; } = true;

    /// <summary>
    /// La finesse de planche effective : celle demandee, sinon celle du rendu.
    ///
    /// Une METHODE et non une propriete, volontairement : les proprietes publiques
    /// partent dans le fichier de reglages, et une valeur calculee qui s'y ecrit devient
    /// un faux reglage qu'on finira par relire comme vrai.
    /// </summary>
    public int EffectiveSheetScale()
    {
      return SheetScale > 0 ? SheetScale : Scale;
    }

    private static readonly string[] SheetNames = ["auto", "x2", "x3", "x4", "x5", "x6"];

    private static string SheetNameOf(int factor)
    {
      int index = Array.IndexOf(HdRender.Factors, factor);

      return factor > 0 && index >= 0 ? SheetNames[index + 1] : SheetNames[0];
    }

    private static string MethodNameOf(string method)
    {
      int index = Array.IndexOf(HdAtlas.Methods, method);

      return index >= 0 ? HdAtlas.MethodNames[index] : HdAtlas.MethodNames[0];
    }

    private static string ScaleNameOf(int factor)
    {
      int index = Array.IndexOf(HdRender.Factors, factor);

      return index >= 0 ? HdRender.FactorNames[index] : HdRender.FactorNames[0];
    }

    public override void Create(ISettingsCreate settings)
    {
      settings.CreateOptions("filter", NameOf(Filter), Upscaler.FilterNames,
          (x) => { Filter = x.Item2; TFModFortRiseUpscaleModule.SaveSettingsNow(); });

      settings.CreateOnOff("hd render (restart)", Hd,
          (x) => { Hd = x; TFModFortRiseUpscaleModule.SaveSettingsNow(); });

      settings.CreateOptions("hd scale (restart)", ScaleNameOf(Scale), HdRender.FactorNames,
          (x) =>
          {
            Scale = x.Item2 >= 0 && x.Item2 < HdRender.Factors.Length
                ? HdRender.Factors[x.Item2]
                : 3;

            TFModFortRiseUpscaleModule.SaveSettingsNow();
          });

      // Auto suffit a presque tout le monde. Le decouplage sert aux machines qui
      // veulent la finesse de rendu sans le poids de la planche.
      settings.CreateOptions("hd sheet (restart)", SheetNameOf(SheetScale), SheetNames,
          (x) =>
          {
            SheetScale = x.Item2 >= 1 && x.Item2 <= HdRender.Factors.Length
                ? HdRender.Factors[x.Item2 - 1]
                : 0;

            TFModFortRiseUpscaleModule.SaveSettingsNow();
          });

      settings.CreateOptions("hd texture (restart)", MethodNameOf(Method), HdAtlas.MethodNames,
          (x) =>
          {
            Method = x.Item2 >= 0 && x.Item2 < HdAtlas.Methods.Length
                ? HdAtlas.Methods[x.Item2]
                : "xbr";

            TFModFortRiseUpscaleModule.SaveSettingsNow();
          });

      settings.CreateOnOff("hd textures (restart)", Textures,
          (x) => { Textures = x; TFModFortRiseUpscaleModule.SaveSettingsNow(); });

      settings.CreateOnOff("hd menus (restart)", Menus,
          (x) => { Menus = x; TFModFortRiseUpscaleModule.SaveSettingsNow(); });

      settings.CreateOnOff("hd badge", Badge,
          (x) => { Badge = x; TFModFortRiseUpscaleModule.SaveSettingsNow(); });

      settings.CreateOnOff("diagnostic", Diagnostic,
          (x) => { Diagnostic = x; TFModFortRiseUpscaleModule.SaveSettingsNow(); });
    }

    /// <summary>
    /// Les compteurs de compensation dans le journal, a chaque capture.
    ///
    /// Ils ont trouve deux defauts que l'oeil ne voyait pas, d'ou l'interrupteur plutot
    /// que la suppression : le prochain doute les retrouve sans les reecrire.
    /// </summary>
    public bool Diagnostic { get; set; } = false;
  }
}
