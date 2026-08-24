using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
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
  /// Les planches agrandies, branchees UNE FOIS sur les sous-textures du jeu.
  ///
  /// **Le jeu a PLUSIEURS atlas, et n'en recibler qu'un se voit.** Pendant longtemps ce
  /// systeme ne touchait que l'atlas principal : les archers, les tuiles et les fleches
  /// passaient en HD, mais le menu restait en gros blocs, parce qu'il puise dans un
  /// atlas separe. Mesure sur deux captures de meme taille : 86 % de plages multiples du
  /// facteur au menu - la signature d'un agrandissement par blocs - contre 24 % en
  /// match. On les recible donc tous.
  ///
  /// **C'est ce systeme qui marche, et c'est mesure.** Une refonte a essaye de
  /// substituer la planche au moment du dessin, pour pouvoir basculer a chaud : plus
  /// elegant sur le papier, et le detail fin cessait d'atteindre l'ecran.
  ///
  /// **Le prix a payer : le choix se fait au lancement.** Un sprite fige ses decoupes a
  /// sa naissance, donc on ne peut pas rebrancher en cours de partie sans laisser
  /// derriere soi des graphiques qui lisent aux anciennes coordonnees.
  ///
  /// **Le reciblage se fait par NOM.** FortRise repacke l'atlas pour y coudre les
  /// textures des mods : 'player/Blue_Alt' est en 1,939 dans le fichier et en 1705,481
  /// en memoire. Multiplier les coordonnees du jeu par le facteur lirait n'importe ou.
  /// </summary>
  public class HdAtlas
  {
    private const string FOLDER = "Content/AtlasHD/";

    /// <summary>
    /// Les atlas du jeu qu'on sait agrandir, par leur nom de fichier.
    ///
    /// Ils sont retrouves cote jeu par REFLEXION, sans supposer de nom de champ : on
    /// cherche les membres statiques de TFGame qui sont des Atlas et l'on compare les
    /// noms sans tenir compte de la casse. 'bgAtlas' tombe ainsi sur 'BGAtlas', qu'une
    /// simple minuscule initiale aurait manque.
    /// </summary>
    private static readonly string[] Candidates = ["atlas", "bgAtlas", "bossAtlas"];

    /// <summary>
    /// L'atlas des menus, a part parce que le choix est esthetique et non technique.
    ///
    /// Les fonds de salle et les boss appartiennent au JEU : les laisser en basse
    /// definition pendant que les archers sont nets ferait un melange incoherent. Les
    /// menus, eux, ne sont pas le jeu - beaucoup preferent y garder le pixel franc
    /// d'origine, et c'est le titre du jeu qui s'y affiche en grand.
    /// </summary>
    private const string MENUS = "menuAtlas";

    /// <summary>Une planche agrandie et ses coordonnees.</summary>
    private class Plate
    {
      public string Name;
      public string Stem;
      public byte[] Png;
      public Dictionary<string, Rectangle> Rects;
      public int Factor = 3;
      public Monocle.Texture Sheet;
    }

    private static readonly List<Plate> plates = new List<Plate>();

    private static readonly HashSet<Texture2D> hdRaw = new HashSet<Texture2D>();
    private static readonly HashSet<Monocle.Texture> hdWrapped = new HashSet<Monocle.Texture>();

    private static bool tried;

    /// <summary>L'enveloppe de l'atlas principal, pour le diagnostic.</summary>
    public static Monocle.Texture Sheet { get; private set; }

    /// <summary>Vrai une fois les sous-textures rebranchees.</summary>
    public static bool Live { get; private set; }

    /// <summary>
    /// De combien les sous-textures livrees ont ete agrandies.
    ///
    /// **A ne pas confondre avec <see cref="HdRender.Factor"/>**, la finesse du rendu.
    /// Celle-ci se regle librement ; celui-la est une propriete du FICHIER, et s'en
    /// ecarter decoupe a cote. Il se lit sur la racine du XML, que le generateur
    /// renseigne ; a defaut on garde 3, la valeur des planches livrees jusqu'ici.
    /// </summary>
    public static int SheetFactor { get; private set; } = 3;

    /// <summary>Les facons d'agrandir, et leur libelle dans les reglages.</summary>
    public static readonly string[] Methods = ["xbr", "brut", "lisse"];

    public static readonly string[] MethodNames = ["xbr", "brut (jeu exact)", "lisse (flou)"];

    /// <summary>Ce graphique lit-il une planche agrandie.</summary>
    public static bool IsHd(Monocle.Texture texture)
    {
      return Live && texture != null && hdWrapped.Contains(texture);
    }

    /// <summary>Idem, cote Texture2D, pour la compensation au dessin.</summary>
    public static bool IsHd(Texture2D texture)
    {
      return Live && texture != null && hdRaw.Contains(texture);
    }

    /// <summary>
    /// Retient les octets et les coordonnees de chaque atlas. A la construction du module.
    ///
    /// **La planche se choisit sur les reglages.** Les mesures coexistent (atlas_x3_xbr,
    /// atlas_x4_brut, ...) parce que les regenerer prend plusieurs minutes et que
    /// l'ancienne etait perdue a chaque essai. Changer les reglages et relancer suffit.
    /// </summary>
    public static void Hold(IModContent content)
    {
      int wanted = TFModFortRiseUpscaleModule.Settings.EffectiveSheetScale();
      string method = TFModFortRiseUpscaleModule.Settings.Method;

      var names = new List<string>(Candidates);

      if (TFModFortRiseUpscaleModule.Settings.Menus)
      {
        names.Add(MENUS);
      }

      foreach (string name in names)
      {
        Plate plate = Load(content, name, wanted, method);

        if (plate != null)
        {
          plates.Add(plate);

          if (name == "atlas")
          {
            SheetFactor = plate.Factor;
          }
        }
      }

      if (plates.Count == 0)
      {
        Logger.Error($"[HD] aucune planche trouvee dans {FOLDER} : HD indisponible");
        return;
      }

      Logger.Info($"[HD] planches retenues : {plates.Count} "
          + $"({string.Join(", ", plates.ConvertAll(p => p.Stem))}), agrandies x{SheetFactor}");

      // L'atlas principal est le seul indispensable : sans lui rien du jeu ne passe en
      // HD, et son absence merite d'etre dite plutot que devinee a l'ecran.
      if (plates.Find(p => p.Name == "atlas") == null)
      {
        Logger.Error("[HD] l'atlas principal manque : le jeu restera en basse definition");
      }
    }

    private static Plate Load(IModContent content, string name, int wanted, string method)
    {
      string stem = Pick(content, name, wanted, method);

      if (stem == null)
      {
        return null;
      }

      try
      {
        var plate = new Plate { Name = name, Stem = stem, Rects = new Dictionary<string, Rectangle>() };

        using (Stream stream = content.OpenStream(FOLDER + stem + ".png"))
        using (var memory = new MemoryStream())
        {
          stream.CopyTo(memory);
          plate.Png = memory.ToArray();
        }

        var document = new XmlDocument();

        using (Stream stream = content.OpenStream(FOLDER + stem + ".xml"))
        {
          document.Load(stream);
        }

        XmlAttribute declared = document.DocumentElement?.Attributes?["factor"];

        if (declared != null && int.TryParse(declared.Value, out int f) && f >= 1 && f <= 8)
        {
          plate.Factor = f;
        }

        foreach (XmlNode node in document.GetElementsByTagName("SubTexture"))
        {
          XmlAttributeCollection a = node.Attributes;

          plate.Rects[a["name"].Value] = new Rectangle(
              Convert.ToInt32(a["x"].Value), Convert.ToInt32(a["y"].Value),
              Convert.ToInt32(a["width"].Value), Convert.ToInt32(a["height"].Value));
        }

        if (stem != $"{name}_x{wanted}_{method}")
        {
          Logger.Error($"[HD] demande : {name} en x{wanted} {method}, obtenu : {stem}. "
              + $"Ajoute {name}_x{wanted}_{method}.png et .xml dans {FOLDER}, "
              + "ou aligne les reglages sur ce qui est livre.");
        }

        return plate;
      }
      catch (Exception e)
      {
        Logger.Error($"[HD] {stem} non lue : " + (e.InnerException?.Message ?? e.Message));
        return null;
      }
    }

    /// <summary>
    /// La premiere planche disponible : celle demandee, puis les replis.
    ///
    /// On redescend d'abord de METHODE a finesse egale - une finesse absente change
    /// l'echelle du detail bien plus qu'une methode absente ne change l'aspect - puis de
    /// finesse, puis sur l'ancien nom sans suffixe.
    /// </summary>
    private static string Pick(IModContent content, string name, int wanted, string method)
    {
      var tries = new List<string> { $"{name}_x{wanted}_{method}" };

      foreach (string other in Methods)
      {
        tries.Add($"{name}_x{wanted}_{other}");
      }

      tries.Add($"{name}_x3_{method}");
      tries.Add($"{name}_x3_xbr");
      tries.Add(name);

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
    /// Les atlas du jeu, trouves par reflexion et ranges par nom en minuscules.
    /// </summary>
    private static Dictionary<string, Atlas> GameAtlases()
    {
      var found = new Dictionary<string, Atlas>();

      const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

      foreach (FieldInfo field in typeof(TFGame).GetFields(Flags))
      {
        if (field.FieldType == typeof(Atlas) && field.GetValue(null) is Atlas atlas)
        {
          found[field.Name.ToLowerInvariant()] = atlas;
        }
      }

      foreach (PropertyInfo property in typeof(TFGame).GetProperties(Flags))
      {
        if (property.PropertyType != typeof(Atlas) || property.GetMethod == null)
        {
          continue;
        }

        try
        {
          if (property.GetValue(null) is Atlas atlas)
          {
            found[property.Name.ToLowerInvariant()] = atlas;
          }
        }
        catch (Exception)
        {
          // Une propriete qui refuse d'etre lue n'est pas un atlas exploitable.
        }
      }

      return found;
    }

    /// <summary>
    /// Rebranche les sous-textures. Appele une fois, quand la carte graphique existe.
    ///
    /// On cree un NOUVEL objet Texture au lieu de remplacer le contenu de celui du jeu :
    /// tout ce qui referencait deja l'ancien continue de s'afficher normalement, au lieu
    /// de se mettre d'un coup a lire des coordonnees d'une autre echelle.
    ///
    /// Ne touche que les noms presents dans NOS planches : les sous-textures ajoutees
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

      if (plates.Count == 0)
      {
        return false;
      }

      Dictionary<string, Atlas> game;

      try
      {
        game = GameAtlases();
      }
      catch (Exception e)
      {
        Logger.Error("[HD] atlas du jeu introuvables : " + e.Message);
        return false;
      }

      int total = 0;

      foreach (Plate plate in plates)
      {
        if (!game.TryGetValue(plate.Name.ToLowerInvariant(), out Atlas target) || target == null)
        {
          Logger.Error($"[HD] {plate.Name} : aucun atlas de ce nom cote jeu, planche ignoree");
          continue;
        }

        total += Bind(plate, target);
      }

      Live = total > 0;

      Logger.Info($"[HD] branchement : {total} sous-textures reciblees sur "
          + $"{plates.Count} planche(s)");

      return Live;
    }

    private static int Bind(Plate plate, Atlas target)
    {
      try
      {
        using var stream = new MemoryStream(plate.Png);

        Texture2D texture = Texture2D.FromStream(Engine.Instance.GraphicsDevice, stream);

        plate.Sheet = new Monocle.Texture(1, 1, Color.White);

        using (var data = DynamicData.For(plate.Sheet))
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
        Texture2D inside = plate.Sheet.Texture2D;

        if (inside == null || inside.Width != texture.Width)
        {
          Logger.Error($"[HD] {plate.Stem} : l'enveloppe n'a pas recu la planche, elle contient "
              + $"{(inside == null ? "rien" : inside.Width + "x" + inside.Height)}"
              + $" au lieu de {texture.Width}x{texture.Height}");
          return 0;
        }

        int moved = 0;

        foreach (KeyValuePair<string, Subtexture> pair in target.SubTextures)
        {
          if (pair.Value == null || !plate.Rects.TryGetValue(pair.Key, out Rectangle rect))
          {
            continue;
          }

          pair.Value.Rect = rect;

          using (var data = DynamicData.For(pair.Value))
          {
            data.Set("Texture", plate.Sheet);
          }

          moved++;
        }

        if (moved > 0)
        {
          hdRaw.Add(texture);
          hdWrapped.Add(plate.Sheet);

          if (plate.Name == "atlas")
          {
            Sheet = plate.Sheet;
          }
        }

        Logger.Info($"[HD] {plate.Stem} branchee : {texture.Width}x{texture.Height}, "
            + $"{moved} sous-textures reciblees");

        return moved;
      }
      catch (Exception e)
      {
        Logger.Error($"[HD] {plate.Stem} : branchement impossible, " + e.Message);
        return 0;
      }
    }
  }
}
