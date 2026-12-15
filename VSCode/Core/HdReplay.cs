using System;
using System.Runtime.CompilerServices;
using FortRise;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;
using TowerFall;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// Le replay de fin de manche, enregistre et rejoue a la finesse du rendu agrandi.
  ///
  /// **Ce que faisait le jeu, et pourquoi cela cassait.** Chaque image, ReplayFrame.Record
  /// recopie la page dans une cible de 320x240 en passant par un lot ordinaire, et le
  /// ReplayViewer la redessine de meme. Sous le rendu agrandi, ces deux recopies
  /// dependaient de trois choses fragiles a la fois : que notre agrandissement de cible
  /// ait bien pris sur CE constructeur, que la compensation reconnaisse la cible, et
  /// qu'aucun autre mod ne touche a la matrice du lot - or WiderSet la reecrit en mode
  /// large juste apres Begin, ce qui efface l'agrandissement. Vu en jeu en x2 : le
  /// replay ne montrait qu'un quart de l'ecran, grossi.
  ///
  /// **On ne compose donc plus avec ces recopies : on les remplace.** L'enregistrement
  /// copie la page agrandie pixel pour pixel, sans matrice ni compensation (drapeau
  /// <see cref="HdRender.Raw"/>), et la lecture la repose de meme sur toute la page.
  /// Ce qui etait a l'ecran revient a l'ecran, quoi que les autres mods y aient fait.
  ///
  /// **Le jeu garde sa propre copie, a la taille logique.** GPUData reste une image de
  /// 320x240 (420 avec WiderSet), reduite depuis la page : l'export GIF du jeu, qui la
  /// relit dans un tableau de 320x240, continue de fonctionner. La copie fine vit a cote,
  /// dans une table liee a l'image du replay.
  ///
  /// **La copie fine est plafonnee a x2.** Le replay garde 210 images : 260 Mo en x2,
  /// 580 en x3, et plus de deux gigaoctets en x6, pour une sequence de trois secondes.
  /// Au-dela de x2 elle est donc reduite, et reagrandie a la lecture.
  /// </summary>
  public class HdReplay : IHookable
  {
    /// <summary>Finesse maximale de la copie fine. Voir la note sur la memoire.</summary>
    private const int MaxReplayFactor = 2;

    /// <summary>La copie fine de chaque image du replay.</summary>
    private static readonly ConditionalWeakTable<ReplayFrame, RenderTarget2D> fine = new();

    /// <summary>Cible de passage pour le mode CPU, qui relit la copie logique en memoire.</summary>
    private static RenderTarget2D cpuScratch;

    private static readonly AccessTools.FieldRef<ReplayViewer, ReplayData> DataRef =
        AccessTools.FieldRefAccess<ReplayViewer, ReplayData>("data");

    private static readonly AccessTools.FieldRef<ReplayViewer, int> MarkerRef =
        AccessTools.FieldRefAccess<ReplayViewer, int>("frameMarker");

    private static readonly AccessTools.FieldRef<ReplayViewer, float[]> LinesRef =
        AccessTools.FieldRefAccess<ReplayViewer, float[]>("lines");

    private static readonly AccessTools.FieldRef<ReplayViewer, float> LineAlphaRef =
        AccessTools.FieldRefAccess<ReplayViewer, float>("lineAlpha");

    private static bool warned;

    public static void Load(IHarmony harmony)
    {
      harmony.Patch(AccessTools.DeclaredMethod(typeof(ReplayFrame), nameof(ReplayFrame.Record)),
          prefix: new HarmonyMethod(typeof(HdReplay), nameof(Record_patch)));

      harmony.Patch(AccessTools.DeclaredMethod(typeof(ReplayFrame), nameof(ReplayFrame.Dispose)),
          postfix: new HarmonyMethod(typeof(HdReplay), nameof(Dispose_post)));

      // **En DERNIER parmi les prefixes**, et c'est voulu : WiderSet en pose un qui vide
      // la page avant le dessin du replay. Passe apres le notre, il effacerait l'image
      // qu'on vient d'y poser.
      harmony.Patch(AccessTools.DeclaredMethod(typeof(ReplayViewer), nameof(ReplayViewer.Render)),
          prefix: new HarmonyMethod(typeof(HdReplay), nameof(Render_patch)) { priority = Priority.Last });
    }

    /// <summary>Finesse de la copie fine : celle du rendu, plafonnee.</summary>
    private static int ReplayFactor => Math.Min(HdRender.Factor, MaxReplayFactor);

    /// <summary>
    /// Remplace l'enregistrement d'une image quand le rendu agrandi est en place.
    ///
    /// Le reste de la methode d'origine - temps, sons, entrees - est recopie a
    /// l'identique : on ne peut pas sauter seulement sa moitie graphique.
    /// </summary>
    private static bool Record_patch(ReplayFrame __instance, object[] __args)
    {
      if (!HdRender.Live)
      {
        return true;
      }

      try
      {
        Capture(__instance);
      }
      catch (Exception e)
      {
        if (!warned)
        {
          warned = true;
          Logger.Error("[HD] replay : capture impossible, enregistrement du jeu : " + e.Message);
        }

        return true;
      }

      __instance.TimeSinceLastFrame = __args.Length > 0 && __args[0] is float time ? time : 0f;
      __instance.TicksSinceLastFrame = __args.Length > 1 && __args[1] is long ticks ? ticks : 0L;
      __instance.ScreenOffset = Engine.Instance.Screen.Offset;
      __instance.ScreenOffsetAdd = Engine.Instance.Screen.OffsetAdd;

      __instance.SFXPlayed ??= new();
      __instance.SFXPlayed.Clear();
      __instance.SFXPlayed.AddRange(Audio.SFXPlayedList);

      __instance.SFXStopped ??= new();
      __instance.SFXStopped.Clear();
      __instance.SFXStopped.AddRange(Audio.SFXStoppedList);

      if (SaveData.Instance.Options.ShowInputDuringReplays)
      {
        // Huit places quoi qu'il arrive : WiderSet fait lire huit joueurs au replay.
        int count = Math.Max(8, TFGame.Players.Length);

        if (__instance.Input == null || __instance.Input.Length < count)
        {
          __instance.Input = new InputState[count];
        }

        for (int i = 0; i < __instance.Input.Length; i++)
        {
          bool playing = i < TFGame.Players.Length && TFGame.Players[i]
              && TFGame.PlayerInputs != null && i < TFGame.PlayerInputs.Length
              && TFGame.PlayerInputs[i] != null;

          __instance.Input[i] = playing ? TFGame.PlayerInputs[i].GetState() : default;
        }
      }

      return false;
    }

    /// <summary>Les deux copies de la page : la fine pour nous, la logique pour le jeu.</summary>
    private static void Capture(ReplayFrame frame)
    {
      GraphicsDevice device = Engine.Instance.GraphicsDevice;
      RenderTarget2D page = Engine.Instance.Screen.RenderTarget;

      int f = ReplayFactor;
      RenderTarget2D copy = Ensure(fine.TryGetValue(frame, out RenderTarget2D held) ? held : null,
          HdRender.LogicalW * f, HdRender.LogicalH * f);

      if (!ReferenceEquals(copy, held))
      {
        fine.Remove(frame);
        fine.Add(frame, copy);
      }

      bool cpu = SaveData.Instance.Options.ReplayMode == Options.ReplayModes.UseCPU;
      RenderTarget2D logical;

      if (cpu)
      {
        cpuScratch = Ensure(cpuScratch, HdRender.LogicalW, HdRender.LogicalH);
        logical = cpuScratch;
      }
      else
      {
        frame.GPUData = Ensure(frame.GPUData, HdRender.LogicalW, HdRender.LogicalH);
        logical = frame.GPUData;
      }

      // Lier une cible deplace la phase de rendu. En mode GPU on finit sur la fenetre,
      // comme l'original ; en mode CPU on est appele PENDANT l'apres-ecran, deja sur la
      // fenetre, et il faut y retrouver la phase telle qu'on l'a trouvee.
      var phase = HdRender.SavePhase();

      HdRender.Raw = true;

      try
      {
        Blit(device, page, copy);
        Blit(device, page, logical);
        device.SetRenderTarget(null);
      }
      finally
      {
        HdRender.Raw = false;

        if (phase.Bound == null)
        {
          HdRender.RestorePhase(phase);
        }
      }

      if (cpu)
      {
        int size = logical.Width * logical.Height;

        if (frame.CPUData == null || frame.CPUData.Length != size)
        {
          frame.CPUData = new Color[size];
        }

        logical.GetData(frame.CPUData);
      }
    }

    /// <summary>
    /// Une cible a la taille voulue, refaite si besoin.
    ///
    /// Par le constructeur LONG, volontairement : le court est celui que le rendu agrandi
    /// fait grandir d'office quand il recoit 320x240, et la copie logique doit garder
    /// exactement la taille demandee.
    /// </summary>
    private static RenderTarget2D Ensure(RenderTarget2D target, int width, int height)
    {
      if (target != null && !target.IsDisposed && target.Width == width && target.Height == height)
      {
        return target;
      }

      target?.Dispose();

      return new RenderTarget2D(Engine.Instance.GraphicsDevice, width, height,
          false, SurfaceFormat.Color, DepthFormat.None);
    }

    /// <summary>Recopie une cible entiere dans une autre, etiree a sa taille.</summary>
    private static void Blit(GraphicsDevice device, Texture2D from, RenderTarget2D to)
    {
      device.SetRenderTarget(to);

      // Lineaire des que les tailles different : une reduction en point sauterait des
      // colonnes entieres de pixels.
      SamplerState sampler = from.Width == to.Width && from.Height == to.Height
          ? SamplerState.PointClamp
          : SamplerState.LinearClamp;

      Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, sampler,
          DepthStencilState.None, RasterizerState.CullNone, null, Matrix.Identity);
      Draw.SpriteBatch.Draw(from, new Rectangle(0, 0, to.Width, to.Height), Color.White);
      Draw.SpriteBatch.End();
    }

    private static void Dispose_post(ReplayFrame __instance)
    {
      if (fine.TryGetValue(__instance, out RenderTarget2D copy))
      {
        fine.Remove(__instance);
        copy.Dispose();
      }
    }

    /// <summary>
    /// Repose l'image du replay sur toute la page, puis les lignes de rembobinage.
    ///
    /// Sans copie fine pour cette image - enregistree avant que le rendu ne soit en
    /// place, ou capture ratee - on rend la main au jeu.
    /// </summary>
    private static bool Render_patch(ReplayViewer __instance)
    {
      if (!HdRender.Live)
      {
        return true;
      }

      ReplayData data = DataRef(__instance);
      int marker = MarkerRef(__instance);

      if (data?.Frames == null || marker < 0 || marker >= data.Frames.Length
          || data.Frames[marker] == null
          || !fine.TryGetValue(data.Frames[marker], out RenderTarget2D copy) || copy.IsDisposed)
      {
        return true;
      }

      RenderTarget2D page = Engine.Instance.Screen.RenderTarget;
      SamplerState sampler = copy.Width == page.Width ? SamplerState.PointClamp : SamplerState.LinearClamp;

      HdRender.Raw = true;

      try
      {
        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, sampler,
            DepthStencilState.None, RasterizerState.CullNone, null, Matrix.Identity);
        Draw.SpriteBatch.Draw(copy, new Rectangle(0, 0, page.Width, page.Height), Color.White);
        Draw.SpriteBatch.End();
      }
      finally
      {
        HdRender.Raw = false;
      }

      // Les lignes du rembobinage, comme le jeu les trace : en unites logiques, sur la
      // largeur de la page - le rendu agrandi s'en charge, cette fois.
      float[] lines = LinesRef(__instance);
      float alpha = LineAlphaRef(__instance);

      if (lines != null && alpha > 0f)
      {
        Draw.SpriteBatch.Begin(SpriteSortMode.Texture, BlendState.AlphaBlend, SamplerState.PointClamp,
            DepthStencilState.None, RasterizerState.CullNone);

        foreach (float y in lines)
        {
          Draw.Rect(0f, y - 1f, HdRender.LogicalW, 2f, Color.White * 0.3f * alpha);
        }

        Draw.SpriteBatch.End();
      }

      return false;
    }
  }
}
