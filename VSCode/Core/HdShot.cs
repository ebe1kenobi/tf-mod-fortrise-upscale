using System;
using System.IO;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Monocle;
using MonoMod.Utils;
using TowerFall;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// La touche P : une capture de l'image du jeu, telle qu'elle est.
  ///
  /// **Elle ne bascule plus rien, et c'est une correction.** La premiere version prenait
  /// deux images en echangeant la planche entre les deux ; cela paraissait plus malin,
  /// mais le decor d'une salle est cuit une seule fois au chargement, donc la seconde
  /// image ne montrait le changement que sur les entites - et forcer la recuisson en
  /// pleine image liait une cible de rendu que le jeu ne relachait plus, ce qui le
  /// faisait tomber. Le choix HD ou non se fait desormais avant la manche, dans les
  /// variantes.
  ///
  /// **Le nom du fichier porte le niveau source et le mode.** Sans eux, une salle de
  /// pierre ressemble a une autre salle de pierre, et deux captures ne se comparent
  /// plus. Le chemin du .oel identifie la salle sans ambiguite, y compris pour les
  /// tours des mods.
  /// </summary>
  public class HdShot
  {
    /// <summary>Ou se rangent les captures.</summary>
    private const string FOLDER = "Shots";

    /// <summary>Images pendant lesquelles le message reste affiche.</summary>
    private const float NOTICE = 180f;

    private static KeyboardState previous;
    private static string notice;
    private static float noticeLeft;

    /// <summary>
    /// Appele juste avant que l'image ne parte vers la fenetre : la cible est complete
    /// et n'est plus liee, donc elle peut etre relue sans gener l'affichage.
    /// </summary>
    public static void Tick(Screen screen)
    {
      try
      {
        KeyboardState now = Keyboard.GetState();
        bool pressed = now.IsKeyDown(Keys.P) && !previous.IsKeyDown(Keys.P);
        previous = now;

        if (pressed)
        {
          Save(screen);
        }
      }
      catch (Exception e)
      {
        Say("CAPTURE IMPOSSIBLE");
        Logger.Error("[Shot] " + e.Message);
      }
    }

    private static void Save(Screen screen)
    {
      RenderTarget2D target = screen?.RenderTarget;

      if (target == null)
      {
        return;
      }

      string name = Stem() + (HdAtlas.Live ? "__hd.png" : "__sd.png");
      string folder = Path.Combine(
          AppDomain.CurrentDomain.BaseDirectory, "Saves", "Upscale", FOLDER);

      Directory.CreateDirectory(folder);

      using (FileStream file = File.Create(Path.Combine(folder, name)))
      {
        target.SaveAsPng(file, target.Width, target.Height);
      }

      HdDraw.Report();
      Say(HdAtlas.Live ? "CAPTURE HD" : "CAPTURE SD");
      Logger.Info("[Shot] " + name);
    }

    /// <summary>Le chemin complet du niveau, rendu utilisable comme nom de fichier.</summary>
    private static string Stem()
    {
      string level = LevelPath() ?? "niveau-inconnu";
      var clean = new StringBuilder();

      foreach (char c in level)
      {
        clean.Append(c == '\\' || c == '/' || c == ':' ? '_' : c);
      }

      string name = clean.ToString();

      // Windows borne la longueur d'un chemin : on garde la FIN, qui porte la tour et la
      // salle, plutot que le debut, qui ne porte que le disque.
      if (name.Length > 140)
      {
        name = name.Substring(name.Length - 140);
      }

      return DateTime.Now.ToString("HHmmss") + "__" + name;
    }

    private static string LevelPath()
    {
      try
      {
        Session session = (Engine.Instance.Scene as Level)?.Session;
        LevelSystem system = session?.MatchSettings?.LevelSystem;

        if (system == null)
        {
          return null;
        }

        using var data = DynamicData.For(system);
        return data.Get<string>("lastLevel");
      }
      catch (Exception)
      {
        return null;
      }
    }

    private static void Say(string message)
    {
      notice = message;
      noticeLeft = NOTICE;
    }

    /// <summary>
    /// Le message de confirmation, dessine APRES l'image, donc absent des captures.
    ///
    /// Sans retour a l'ecran, on appuie sur une touche et rien ne dit si elle a ete lue.
    /// Le journal repond, mais ailleurs et apres coup - trop tard pour enchainer les
    /// salles.
    /// </summary>
    public static void Notice()
    {
      if (noticeLeft <= 0f || notice == null)
      {
        return;
      }

      noticeLeft -= Engine.TimeMult;

      try
      {
        Monocle.Screen screen = Engine.Instance.Screen;
        float middle = screen.DrawRect.X + screen.DrawRect.Width / 2f;

        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend,
            SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);

        Draw.OutlineTextCentered(TFGame.Font, notice,
            new Vector2(middle, screen.DrawRect.Y + 24f), Calc.HexToColor("FFEC5E"), 2f);

        Draw.SpriteBatch.End();
      }
      catch (Exception)
      {
        noticeLeft = 0f;
      }
    }
  }
}
