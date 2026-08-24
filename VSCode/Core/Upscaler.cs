using System;
using System.IO;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// Le filtre, et le moment ou on le branche.
  ///
  /// **Il travaille sur l'image COMPOSEE, pas sur les fichiers.** Le jeu dessine tout
  /// dans une cible de 320 sur 240 puis l'etire d'un bloc jusqu'a la fenetre ; c'est cet
  /// etirement, et lui seul, qui fabrique les escaliers. En s'y branchant on traite d'un
  /// coup le decor, les archers, les fleches, les particules et l'interface - y compris
  /// ce que les autres mods dessinent, qui n'existe dans aucun atlas.
  ///
  /// **Aucune texture n'est agrandie sur le disque.** Doubler les atlas obligerait a
  /// doubler chaque rectangle source et chaque position du jeu, c'est-a-dire a reecrire
  /// tout ce qui dessine. Le resultat a l'ecran est le meme, pour une ligne de code au
  /// lieu de mille.
  ///
  /// **La cible n'existe qu'au lancement du jeu.** Le module est construit avant que la
  /// carte graphique ne soit la : on retient donc les octets du shader, et l'effet n'est
  /// fabrique qu'a la premiere image.
  /// </summary>
  public static class Upscaler
  {
    /// <summary>Aucun filtre : le jeu tel qu'il est.</summary>
    public const int FilterOff = 0;

    /// <summary>L'image d'origine au pixel pres, frontieres adoucies.</summary>
    public const int FilterSharp = 1;

    /// <summary>Scale2x : les diagonales sont reconstruites.</summary>
    public const int FilterScale2x = 2;

    /// <summary>xBR : les pentes douces aussi, au prix de coins plus arrondis.</summary>
    public const int FilterXbr = 3;

    public static readonly string[] FilterNames = ["off", "sharp", "scale2x", "xbr"];

    private static byte[] bytecode;
    private static Effect effect;
    private static bool broken;

    private static EffectParameter sourceSize;
    private static EffectParameter destSize;

    private static SamplerState previousSampler;
    private static int applied = -1;

    /// <summary>Retient les octets du shader. Appele a la construction du module.</summary>
    public static void Hold(Stream stream)
    {
      using var memory = new MemoryStream();
      stream.CopyTo(memory);
      bytecode = memory.ToArray();

      Logger.Info($"[Upscale] shader retenu, {bytecode.Length} octets");
    }

    /// <summary>
    /// Pose le filtre sur l'ecran pour l'image qui vient.
    ///
    /// Les deux dimensions sont relues a CHAQUE image : la source change de largeur si
    /// un mod elargit le jeu, et la destination change des qu'on passe en plein ecran ou
    /// qu'on redimensionne. Un shader qui les suppose fixes se decale au premier de ces
    /// evenements, et le defaut est invisible tant qu'on ne touche a rien.
    /// </summary>
    public static void Attach(Screen screen)
    {
      int wanted = TFModFortRiseUpscaleModule.Settings.Filter;

      if (broken || screen == null)
      {
        return;
      }

      if (wanted == FilterOff)
      {
        Detach(screen);
        return;
      }

      if (!Ready())
      {
        return;
      }

      Technique(wanted);

      RenderTarget2D target = screen.RenderTarget;

      if (target == null)
      {
        return;
      }

      sourceSize?.SetValue(new Vector2(target.Width, target.Height));
      destSize?.SetValue(new Vector2(
          Math.Max(1, screen.DrawRect.Width),
          Math.Max(1, screen.DrawRect.Height)));

      if (applied == FilterOff)
      {
        // On garde l'echantillonnage d'origine pour pouvoir le rendre : le filtre est
        // reglable en cours de partie, et un mod qui laisse le jeu different de comme
        // il l'a trouve est un mod qu'on n'ose plus desactiver.
        previousSampler = screen.SamplerState;
      }

      // Echantillonnage LINEAIRE, et c'est le shader qui decide ou melanger. Au plus
      // proche, la rampe d'un pixel de large qui adoucit les frontieres n'aurait aucun
      // effet ; les couleurs pleines, elles, sont lues au centre exact du texel et
      // ressortent donc intactes.
      screen.SamplerState = SamplerState.LinearClamp;
      screen.Effect = effect;
      applied = wanted;
    }

    /// <summary>Rend l'ecran tel qu'on l'a trouve.</summary>
    private static void Detach(Screen screen)
    {
      if (applied == FilterOff)
      {
        return;
      }

      screen.Effect = null;
      screen.SamplerState = previousSampler ?? SamplerState.PointClamp;
      applied = FilterOff;
    }

    private static bool Ready()
    {
      if (effect != null)
      {
        return true;
      }

      if (bytecode == null || bytecode.Length == 0)
      {
        Fail("aucun bytecode charge");
        return false;
      }

      GraphicsDevice device = Engine.Instance != null ? Engine.Instance.GraphicsDevice : null;

      if (device == null)
      {
        return false;
      }

      try
      {
        effect = new Effect(device, bytecode);
        sourceSize = effect.Parameters["SourceSize"];
        destSize = effect.Parameters["DestSize"];

        Logger.Info("[Upscale] effet compile et pret");
        return true;
      }
      catch (Exception e)
      {
        Fail(e.Message);
        return false;
      }
    }

    private static void Technique(int filter)
    {
      string name = filter == FilterXbr ? "Xbr"
          : filter == FilterScale2x ? "Scale2x"
          : "Sharp";

      EffectTechnique technique = effect.Techniques[name];

      if (technique != null && effect.CurrentTechnique != technique)
      {
        effect.CurrentTechnique = technique;
      }
    }

    /// <summary>
    /// Renonce definitivement, une fois, en le disant.
    ///
    /// Un shader qui ne se charge pas ne doit pas etre retente soixante fois par
    /// seconde : on aurait un jeu qui rame sans image ni message pour dire pourquoi.
    /// </summary>
    private static void Fail(string reason)
    {
      broken = true;
      Logger.Error("[Upscale] filtre indisponible : " + reason);
    }
  }
}
