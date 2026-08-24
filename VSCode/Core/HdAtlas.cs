using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using FortRise;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;
using MonoMod.Utils;
using TowerFall;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// La planche agrandie, branchee UNE FOIS sur les sous-textures du jeu.
  ///
  /// **C'est ce systeme qui marche, et c'est mesure.** Une refonte ulterieure a essaye
  /// de substituer la planche au moment du dessin, pour pouvoir basculer a chaud : plus
  /// elegant sur le papier, et le detail fin cessait d'atteindre l'ecran. Photos de
  /// fenetre a echelle egale : 46 % de plages d'un ou deux pixels avec ce systeme, 0 %
  /// avec l'autre, 0 % sans HD. On garde donc celui-ci.
  ///
  /// **Le prix a payer : le choix se fait au lancement.** Un sprite fige ses decoupes a
  /// sa naissance, donc on ne peut pas rebrancher la planche en cours de partie sans
  /// laisser derriere soi des graphiques qui lisent aux anciennes coordonnees.
  ///
  /// **Le reciblage se fait par NOM.** FortRise repacke l'atlas pour y coudre les
  /// textures des mods : 'player/Blue_Alt' est en 1,939 dans le fichier et en 1705,481
  /// en memoire. Multiplier les coordonnees du jeu par le facteur lirait n'importe ou.
  /// </summary>
  public class HdAtlas
  {
    private const string FOLDER = "Content/AtlasHD/";

    private static byte[] png;
    private static Dictionary<string, Rectangle> rects;
    private static bool tried;

    /// <summary>L'enveloppe Monocle de la planche agrandie.</summary>
    public static Monocle.Texture Sheet { get; private set; }

    /// <summary>
    /// De combien les sous-textures livrees ont ete agrandies.
    ///
    /// **A ne pas confondre avec <see cref="HdRender.Factor"/>**, la finesse du rendu.
    /// Celle-ci se regle librement ; celui-la est une propriete du FICHIER, et s'en
    /// ecarter decoupe a cote. Il se lit sur la racine du XML, que le generateur
    /// renseigne ; a defaut on garde 3, la valeur des planches livrees jusqu'ici.
    /// </summary>
    public static int SheetFactor { get; private set; } = 3;

    /// <summary>Vrai une fois les sous-textures rebranchees.</summary>
    public static bool Live { get; private set; }

    /// <summary>Ce graphique lit-il la planche agrandie.</summary>
    public static bool IsHd(Monocle.Texture texture)
    {
      return Live && texture != null && ReferenceEquals(texture, Sheet);
    }

    /// <summary>Idem, cote Texture2D, pour la compensation au dessin.</summary>
    public static bool IsHd(Texture2D texture)
    {
      return Live && texture != null && Sheet != null
          && ReferenceEquals(texture, Sheet.Texture2D);
    }

    /// <summary>
    /// Retient les octets et les coordonnees. Appele a la construction du module.
    ///
    /// **La planche se choisit sur le reglage de finesse.** Les mesures coexistent
    /// (atlas_x3, atlas_x4, ...) parce que les regenerer prend plusieurs minutes et que
    /// l'ancienne etait perdue a chaque essai. Changer la finesse et relancer suffit
    /// desormais.
    ///
    /// Si la planche demandee manque, on retombe sur x3 en le DISANT : une planche
    /// absente donnerait sinon un jeu sans HD, sans que rien n'explique pourquoi.
    /// </summary>
    public static void Hold(IModContent content)
    {
      try
      {
        int wanted = TFModFortRiseUpscaleModule.Settings.EffectiveSheetScale;
        string method = TFModFortRiseUpscaleModule.Settings.Method;
        string stem = Pick(content, wanted, method);

        if (stem == null)
        {
          Logger.Error($"[HD] aucune planche trouvee dans {FOLDER} : HD indisponible");
          png = null;
          return;
        }

        using (Stream stream = content.OpenStream(FOLDER + stem + ".png"))
        using (var memory = new MemoryStream())
        {
          stream.CopyTo(memory);
          png = memory.ToArray();
        }

        rects = new Dictionary<string, Rectangle>();

        var document = new XmlDocument();

        using (Stream stream = content.OpenStream(FOLDER + stem + ".xml"))
        {
          document.Load(stream);
        }

        XmlAttribute declared = document.DocumentElement?.Attributes?["factor"];

        if (declared != null && int.TryParse(declared.Value, out int f) && f >= 1 && f <= 8)
        {
          SheetFactor = f;
        }

        foreach (XmlNode node in document.GetElementsByTagName("SubTexture"))
        {
          XmlAttributeCollection a = node.Attributes;

          rects[a["name"].Value] = new Rectangle(
              Convert.ToInt32(a["x"].Value), Convert.ToInt32(a["y"].Value),
              Convert.ToInt32(a["width"].Value), Convert.ToInt32(a["height"].Value));
        }

        Logger.Info($"[HD] planche retenue : {stem}, {png.Length / 1000} ko, "
            + $"{rects.Count} sous-textures, agrandie x{SheetFactor}");

        if (stem != $"atlas_x{wanted}_{method}")
        {
          Logger.Error($"[HD] demande : x{wanted} en {method}, obtenu : {stem}. "
              + $"Ajoute atlas_x{wanted}_{method}.png et .xml dans {FOLDER}, "
              + "ou aligne les reglages sur ce qui est livre.");
        }
      }
      catch (Exception e)
      {
        Logger.Error("[HD] planche non lue : " + (e.InnerException?.Message ?? e.Message));
        png = null;
      }
    }

    /// <summary>Les facons d'agrandir, et leur libelle dans les reglages.</summary>
    public static readonly string[] Methods = ["xbr", "brut", "lisse"];

    public static readonly string[] MethodNames = ["xbr", "brut (jeu exact)", "lisse (flou)"];

    /// <summary>
    /// La premiere planche disponible : celle demandee, puis les replis.
    ///
    /// On redescend d'abord de METHODE a finesse egale - une finesse absente change
    /// l'aspect bien plus qu'une methode absente - puis de finesse, puis sur l'ancien
    /// nom sans suffixe, pour les installations d'avant ce decoupage.
    /// </summary>
    private static string Pick(IModContent content, int wanted, string method)
    {
      var tries = new List<string> { $"atlas_x{wanted}_{method}" };

      foreach (string other in Methods)
      {
        tries.Add($"atlas_x{wanted}_{other}");
      }

      tries.Add($"atlas_x3_{method}");
      tries.Add("atlas_x3_xbr");
      tries.Add("atlas");

      foreach (string stem in tries)
      {
        try
        {
          using Stream probe = content.OpenStream(FOLDER + stem + ".xml");

          if (probe != null)
          {
            return stem;
          }
        }
        catch (Exception)
        {
          // Absente : on essaie la suivante.
        }
      }

      return null;
    }

    /// <summary>
    /// Rebranche les sous-textures. Appele une fois, quand la carte graphique existe.
    ///
    /// On cree un NOUVEL objet Texture au lieu de remplacer le contenu de celui du jeu :
    /// tout ce qui referencait deja l'ancien continue de s'afficher normalement, au lieu
    /// de se mettre d'un coup a lire des coordonnees d'une autre echelle.
    ///
    /// Ne touche que les noms presents dans NOTRE planche : les sous-textures ajoutees
    /// par les autres mods vivent dans le meme dictionnaire et doivent rester ou elles
    /// sont.
    /// </summary>
    public static bool Apply()
    {
      if (Live || tried)
      {
        return Live;
      }

      tried = true;

      if (png == null || rects == null || TFGame.Atlas == null)
      {
        return false;
      }

      try
      {
        using var stream = new MemoryStream(png);

        Texture2D texture = Texture2D.FromStream(Engine.Instance.GraphicsDevice, stream);

        Sheet = new Monocle.Texture(1, 1, Color.White);

        using (var data = DynamicData.For(Sheet))
        {
          data.Set("Texture2D", texture);
          data.Set("Rect", new Rectangle(0, 0, texture.Width, texture.Height));
        }

        // VERIFICATION : l'enveloppe a-t-elle vraiment recu la planche ?
        //
        // On la fabrique avec un carre blanc de 1x1 - le seul constructeur public qui
        // n'aille pas lire un fichier - puis on remplace son contenu par reflexion. Si
        // ce remplacement echoue en silence, tout le jeu dessine un pixel blanc etire,
        // ce qui donne exactement les aplats flous observes a l'ecran.
        Texture2D inside = Sheet.Texture2D;

        if (inside == null || inside.Width != texture.Width)
        {
          Logger.Error($"[HD] l'enveloppe n'a pas recu la planche : elle contient "
              + $"{(inside == null ? "rien" : inside.Width + "x" + inside.Height)}"
              + $" au lieu de {texture.Width}x{texture.Height}");
          return false;
        }

        int moved = 0;

        foreach (KeyValuePair<string, Subtexture> pair in TFGame.Atlas.SubTextures)
        {
          if (pair.Value == null || !rects.TryGetValue(pair.Key, out Rectangle rect))
          {
            continue;
          }

          pair.Value.Rect = rect;

          using (var data = DynamicData.For(pair.Value))
          {
            data.Set("Texture", Sheet);
          }

          moved++;
        }

        Live = moved > 0;

        Logger.Info($"[HD] planche branchee : {texture.Width}x{texture.Height}, "
            + $"{moved} sous-textures reciblees");

        return Live;
      }
      catch (Exception e)
      {
        Logger.Error("[HD] branchement impossible : " + e);
        return false;
      }
    }
  }
}
