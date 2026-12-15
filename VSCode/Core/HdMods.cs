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
  /// Les versions HD que livrent les mods de CONTENU - ceux qui n'ont pas de code, comme
  /// les archers exportes par la forge du mod Archer.
  ///
  /// **Un tel mod ne peut rien demander a personne** : il n'a pas de dll. Il livre donc
  /// sa version x1, que FortRise charge normalement et qui garde sa taille sans Upscale,
  /// et a cote des versions plus fines, decrites dans <c>Content/Upscale/hd.xml</c> :
  ///
  /// <code>
  /// &lt;Upscale&gt;
  ///   &lt;Set factor="2"&gt;
  ///     &lt;Texture atlas="Atlas" path="Content/Atlas/sprites/player/X.png" hd="Content/Upscale/x2/sprites/player/X.png"/&gt;
  ///     &lt;Sprite data="Main" id="X" frameWidth="28" frameHeight="34"/&gt;
  ///   &lt;/Set&gt;
  /// &lt;/Upscale&gt;
  /// </code>
  ///
  /// On retient la version la plus fine qui ne depasse pas le rendu, on met ses textures
  /// a la place des x1, on les declare avec leur facteur, et l'on reecrit les tailles
  /// d'images des sprites en texels. Les origines ne bougent pas : elles sont deja en
  /// pixels du monde dans la version x1. C'est exactement la forme qu'attend
  /// <see cref="IUpscaleHdApi.MarkHdTexture"/>.
  /// </summary>
  public static class HdMods
  {
    private const string MANIFEST = "Content/Upscale/hd.xml";

    private static IModInterop interop;

    /// <summary>Les mods traites, ou qu'on a renonce a traiter.</summary>
    private static readonly HashSet<string> done = new();

    /// <summary>Les mods dont une texture manquait, dits une seule fois.</summary>
    private static readonly HashSet<string> told = new();

    /// <summary>Vrai quand plus aucun mod n'attend : on cesse alors de regarder.</summary>
    private static bool settled;

    private static int frames;

    /// <summary>A la construction du module : aucun autre mod n'est encore joignable.</summary>
    public static void Bind(IModInterop modInterop)
    {
      interop = modInterop;
    }

    /// <summary>
    /// Appele a chaque image ; reessaie toutes les trente images tant qu'un mod attend.
    ///
    /// **Les changements de scene ne suffisaient pas.** FortRise range les textures des
    /// mods dans l'atlas par une file qui se vide APRES la premiere image : le premier
    /// passage les trouvait absentes, et la scene suivante - le menu - pouvait arriver
    /// avant que la file ne soit videe. Plus rien ne relancait alors l'essai.
    /// </summary>
    public static void Tick()
    {
      if (settled || ++frames % 30 != 0)
      {
        return;
      }

      Apply();
    }

    /// <summary>
    /// Traite les mods qui ne l'ont pas encore ete. Appele a la premiere image et a
    /// chaque changement de scene : un mod dont les textures ne sont pas encore dans
    /// l'atlas est simplement repris au passage suivant.
    /// </summary>
    public static void Apply()
    {
      if (interop == null || !HdRender.Live || Engine.Instance?.GraphicsDevice == null)
      {
        return;
      }

      IReadOnlyList<IModResource> mods;

      try
      {
        mods = interop.LoadedMods;
      }
      catch (Exception e)
      {
        Logger.Error("[HD] liste des mods illisible : " + e.Message);
        interop = null;
        return;
      }

      bool waiting = false;

      foreach (IModResource mod in mods)
      {
        string name = mod?.Metadata?.Name;

        if (name == null || done.Contains(name))
        {
          continue;
        }

        try
        {
          Treat(mod, name);
        }
        catch (Exception e)
        {
          done.Add(name);
          Logger.Error($"[HD] {name} : versions HD inutilisables, " + e.Message);
        }

        waiting |= !done.Contains(name);
      }

      settled = !waiting;
    }

    private static void Treat(IModResource mod, string name)
    {
      IModContent content = mod.Content;

      if (content == null || !content.TryGetResource(MANIFEST, out IResourceInfo info))
      {
        done.Add(name);
        return;
      }

      XmlElement set = Best(info.Xml, HdRender.Factor, out int factor);

      if (set == null)
      {
        done.Add(name);
        Logger.Info($"[HD] {name} : aucune version HD ne tient dans un rendu x{HdRender.Factor}");
        return;
      }

      // Tout trouver AVANT de toucher a quoi que ce soit : une texture remplacee ne se
      // remplace pas deux fois, alors qu'un mod a moitie traite ne se reprend pas.
      var textures = new List<(Subtexture Sub, IResourceInfo Hd)>();

      foreach (XmlElement texture in set.GetElementsByTagName("Texture"))
      {
        Atlas atlas = AtlasOf(texture.GetAttribute("atlas"));
        string path = texture.GetAttribute("path");
        Subtexture sub = Find(atlas, name, path);

        if (sub == null)
        {
          // Une fois par mod, mais avec de quoi trancher : si l'atlas ne contient encore
          // RIEN de ce mod, c'est trop tot ; s'il en contient sous d'autres cles, c'est la
          // cle qui est fausse, et les exemples disent laquelle.
          if (told.Add(name))
          {
            Logger.Info($"[HD] {name} : {path} absente de l'atlas, on reessaiera. "
                + Sample(atlas, name));
          }

          return;
        }

        if (!content.TryGetResource(texture.GetAttribute("hd"), out IResourceInfo hd))
        {
          done.Add(name);
          Logger.Error($"[HD] {name} : fichier {texture.GetAttribute("hd")} introuvable, laisse en x1");
          return;
        }

        textures.Add((sub, hd));
      }

      foreach ((Subtexture sub, IResourceInfo hd) in textures)
      {
        Texture2D fine;

        using (Stream stream = hd.Stream)
        {
          fine = Texture2D.FromStream(Engine.Instance.GraphicsDevice, stream);
        }

        Premultiply(fine);

        // Un nouvel objet Texture, comme pour les planches du jeu : la sous-texture est
        // rebranchee, jamais l'ancienne texture remplie d'autre chose.
        sub.Rect = new Rectangle(0, 0, fine.Width, fine.Height);

        using (var data = DynamicData.For(sub))
        {
          data.Set("Texture", new Monocle.Texture(fine));
        }

        HdAtlas.MarkModTexture(fine, factor);
      }

      int sprites = 0;

      foreach (XmlElement sprite in set.GetElementsByTagName("Sprite"))
      {
        if (Resize(DataOf(sprite.GetAttribute("data")), name, sprite))
        {
          sprites++;
        }
      }

      done.Add(name);
      Logger.Info($"[HD] {name} : version x{factor} en place, "
          + $"{textures.Count} textures et {sprites} sprites");
    }

    /// <summary>
    /// Passe une texture en alpha premultiplie, comme FortRise le fait pour la version
    /// x1 et comme le jeu le suppose au melange.
    ///
    /// **Sans cela, tout pixel translucide sortait trop clair** : un PNG porte sa couleur
    /// entiere, et le melange du jeu l'ajoutait sans la ponderer. Le faisceau d'un
    /// projecteur a 20 % d'opacite s'affichait blanc plein. Les archers exportes ne le
    /// montraient pas : ils n'ont presque aucun pixel translucide.
    /// </summary>
    private static void Premultiply(Texture2D texture)
    {
      var data = new Color[texture.Width * texture.Height];
      texture.GetData(data);

      for (int k = 0; k < data.Length; k++)
      {
        Color c = data[k];

        if (c.A < 255)
        {
          data[k] = new Color(c.R * c.A / 255, c.G * c.A / 255, c.B * c.A / 255, c.A);
        }
      }

      texture.SetData(data);
    }

    /// <summary>La version la plus fine qui ne depasse pas le rendu, ou null.</summary>
    private static XmlElement Best(XmlDocument xml, int limit, out int factor)
    {
      XmlElement best = null;
      factor = 0;

      if (xml == null)
      {
        return null;
      }

      foreach (XmlElement set in xml.GetElementsByTagName("Set"))
      {
        if (int.TryParse(set.GetAttribute("factor"), out int f) && f >= 2 && f <= limit && f > factor)
        {
          best = set;
          factor = f;
        }
      }

      return best;
    }

    /// <summary>
    /// La sous-texture d'un fichier du mod. FortRise la range sous
    /// <c>nom du mod/chemin</c> ; a defaut, on cherche une cle du meme mod qui finit par
    /// ce chemin, pour ne pas dependre du detail de ce prefixe.
    /// </summary>
    private static Subtexture Find(Atlas atlas, string mod, string path)
    {
      if (atlas?.SubTextures == null || string.IsNullOrEmpty(path))
      {
        return null;
      }

      if (atlas.SubTextures.TryGetValue(mod + "/" + path, out Subtexture direct))
      {
        return direct;
      }

      foreach (KeyValuePair<string, Subtexture> pair in atlas.SubTextures)
      {
        if (pair.Key.StartsWith(mod + "/", StringComparison.Ordinal)
            && pair.Key.EndsWith("/" + path, StringComparison.Ordinal))
        {
          return pair.Value;
        }
      }

      return null;
    }

    /// <summary>Ce que l'atlas contient deja de ce mod : le compte, et trois cles.</summary>
    private static string Sample(Atlas atlas, string mod)
    {
      if (atlas?.SubTextures == null)
      {
        return "Atlas absent.";
      }

      var keys = new List<string>();
      int count = 0;

      foreach (string key in atlas.SubTextures.Keys)
      {
        if (key.StartsWith(mod + "/", StringComparison.Ordinal))
        {
          if (++count <= 3)
          {
            keys.Add(key);
          }
        }
      }

      return $"L'atlas en compte {count} de ce mod ({atlas.SubTextures.Count} en tout)"
          + (keys.Count > 0 ? " : " + string.Join(" | ", keys) : ".");
    }

    /// <summary>Met les tailles d'images d'un sprite en texels de la version HD.</summary>
    private static bool Resize(SpriteData data, string mod, XmlElement sprite)
    {
      Dictionary<string, XmlElement> defs = data?.GetSprites();
      string id = sprite.GetAttribute("id");

      if (defs == null || string.IsNullOrEmpty(id)
          || !(defs.TryGetValue(mod + "/" + id, out XmlElement xml) || defs.TryGetValue(id, out xml)))
      {
        Logger.Info($"[HD] {mod} : sprite {id} introuvable, laisse en x1");
        return false;
      }

      Set(xml, "FrameWidth", sprite.GetAttribute("frameWidth"));
      Set(xml, "FrameHeight", sprite.GetAttribute("frameHeight"));
      return true;
    }

    private static void Set(XmlElement xml, string tag, string value)
    {
      XmlElement child = xml[tag];

      if (child != null && !string.IsNullOrEmpty(value))
      {
        child.InnerText = value;
      }
    }

    private static Atlas AtlasOf(string name)
    {
      return name switch
      {
        "MenuAtlas" => TFGame.MenuAtlas,
        "BGAtlas" => TFGame.BGAtlas,
        "BossAtlas" => TFGame.BossAtlas,
        _ => TFGame.Atlas
      };
    }

    private static SpriteData DataOf(string name)
    {
      return name switch
      {
        "Corpse" => TFGame.CorpseSpriteData,
        "Menu" => TFGame.MenuSpriteData,
        _ => TFGame.SpriteData
      };
    }
  }
}
