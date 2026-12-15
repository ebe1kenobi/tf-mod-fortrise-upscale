using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using FortRise;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// SONDE TEMPORAIRE : WiderSet en mode Standard sous le rendu agrandi.
  ///
  /// Releve, sans rien changer, ce que WiderSet fait de l'ecran : la geometrie de la
  /// fenetre (zone de dessin, panneaux, matrice d'ecran) a chaque recalcul, et toutes les
  /// ouvertures de lot d'une image choisie - matrice recue, matrice posee, cible liee,
  /// ciseaux. Muette hors diagnostic.
  /// </summary>
  public class HdWideTrace : IHookable
  {
    private static readonly FieldInfo viewportF = AccessTools.Field(typeof(Screen), "viewport");
    private static readonly FieldInfo leftPadF = AccessTools.Field(typeof(Screen), "leftPadDrawRect");
    private static readonly FieldInfo rightPadF = AccessTools.Field(typeof(Screen), "rightPadDrawRect");
    private static readonly FieldInfo scaleF = AccessTools.Field(typeof(Screen), "scale");
    private static readonly FieldInfo widthF = AccessTools.Field(typeof(Screen), "width");
    private static readonly FieldInfo screenRectF = AccessTools.Field(typeof(Screen), "screenRect");

    private static bool On => TFModFortRiseUpscaleModule.Settings.Diagnostic;

    public static void Load(IHarmony harmony)
    {
      foreach (MethodInfo m in AccessTools.GetDeclaredMethods(typeof(Screen)))
      {
        if (m.Name is "SetWindowSize" or "DisableFullscreen" or "EnableFullscreen"
            or "set_Scale" or "HandleFullscreenViewport")
        {
          try
          {
            harmony.Patch(m, postfix: new HarmonyMethod(typeof(HdWideTrace), nameof(Geometry_post)));
          }
          catch (Exception e)
          {
            Logger.Info($"[WIDE] {m.Name} non accroche : {e.Message}");
          }
        }
      }

      MethodInfo scissor = AccessTools.DeclaredPropertySetter(typeof(GraphicsDevice),
          nameof(GraphicsDevice.ScissorRectangle));

      if (scissor != null)
      {
        harmony.Patch(scissor, prefix: new HarmonyMethod(typeof(HdWideTrace), nameof(Scissor_patch)));
      }
    }

    private static int geometryLines;

    private static void Geometry_post(Screen __instance, MethodBase __originalMethod)
    {
      if (!On || geometryLines >= 40)
      {
        return;
      }

      geometryLines++;
      Logger.Info($"[WIDE] apres {__originalMethod.Name} : {Describe(__instance)}"
          + $"\n    appele par {Callers(3)}");
    }

    private static void Scissor_patch(Rectangle value)
    {
      if (Armed)
      {
        Logger.Info($"[WIDE]   ciseaux <- {value} cible {Bound()}");
      }
    }

    /// <summary>Etat complet de l'ecran, champs prives compris.</summary>
    public static string Describe(Screen s)
    {
      if (s == null)
      {
        return "ecran nul";
      }

      try
      {
        var vp = (Viewport)viewportF.GetValue(s);
        var l = (Rectangle)leftPadF.GetValue(s);
        var r = (Rectangle)rightPadF.GetValue(s);
        PresentationParameters pp = Engine.Instance?.GraphicsDevice?.PresentationParameters;

        return $"live={HdRender.Live} large={IsWide()} rendu={s.RenderTarget?.Width}x{s.RenderTarget?.Height}"
            + $" screenRect={screenRectF.GetValue(s)} width={widthF.GetValue(s)}"
            + $" scale(champ)={(float)scaleF.GetValue(s):0.###} Scale={s.Scale:0.###}"
            + $" DrawRect={s.DrawRect} viewport={vp.X},{vp.Y} {vp.Width}x{vp.Height}"
            + $" padG={l} padD={r} PadOffset={s.PadOffset:0.##}"
            + $" gauche={Screen.LeftImage?.Width}x{Screen.LeftImage?.Height}"
            + $" droite={Screen.RightImage?.Width}x{Screen.RightImage?.Height}"
            + $" Matrix={M(s.Matrix)} tampon={pp?.BackBufferWidth}x{pp?.BackBufferHeight}";
      }
      catch (Exception e)
      {
        return "illisible : " + e.Message;
      }
    }

    private static Type wideType;

    private static string IsWide()
    {
      try
      {
        wideType ??= AppDomain.CurrentDomain.GetAssemblies()
            .Select(a => a.GetType("Teuria.WiderSet.WiderSetModule", false))
            .FirstOrDefault(t => t != null);

        return wideType?.GetProperty("IsWide")?.GetValue(null)?.ToString() ?? "?";
      }
      catch
      {
        return "?";
      }
    }

    public static string M(Matrix m)
    {
      return $"[e{m.M11:0.###},{m.M22:0.###} t{m.M41:0.#},{m.M42:0.#}]";
    }

    private static string Bound()
    {
      RenderTargetBinding[] b = Engine.Instance?.GraphicsDevice?.GetRenderTargets();

      if (b == null || b.Length == 0)
      {
        return "fenetre";
      }

      var t = b[0].RenderTarget as Texture2D;
      return t == null ? "?" : $"{t.Width}x{t.Height}";
    }

    private static string Callers(int count)
    {
      StackFrame[] frames = new StackTrace(2, false).GetFrames();

      return string.Join(" < ", frames
          .Select(f => f.GetMethod())
          .Where(m => m != null && m.DeclaringType != typeof(HdWideTrace)
              && m.DeclaringType != typeof(HdRender)
              && m.DeclaringType?.Namespace != "HarmonyLib")
          .Take(count)
          .Select(m => $"{m.DeclaringType?.Name}.{m.Name}"));
    }

    // ---- Le releve d'une image entiere ----

    /// <summary>Vrai pendant l'image relevee.</summary>
    public static bool Armed { get; private set; }

    private static Scene scene;
    private static int frames, traces, begins;

    /// <summary>
    /// Appele a chaque etirement final. Arme le releve a quelques instants choisis
    /// apres chaque changement de scene : il couvre alors PostScreen et les panneaux de
    /// cette image, puis toute la scene de l'image suivante.
    /// </summary>
    public static void Tick(Screen screen)
    {
      if (!On)
      {
        Armed = false;
        return;
      }

      if (Armed)
      {
        Armed = false;
        Logger.Info("[WIDE] ---- fin du releve ----");
      }

      Scene now = Engine.Instance?.Scene;

      if (!ReferenceEquals(now, scene))
      {
        scene = now;
        frames = 0;
      }

      frames++;

      if (traces < 12 && (frames == 45 || frames == 400))
      {
        traces++;
        begins = 0;
        Armed = true;
        Logger.Info($"[WIDE] ---- releve, scene {now?.GetType().Name} image {frames} ----"
            + $"\n    {Describe(screen)}");
      }
    }

    /// <summary>Une ouverture de lot pendant l'image relevee.</summary>
    public static void Begin(Matrix received, Matrix posed, bool scaling, bool inPost)
    {
      if (!Armed || begins >= 60)
      {
        return;
      }

      begins++;

      Logger.Info($"[WIDE]   Begin {begins} cible {Bound()} agrandi={scaling} post={inPost}"
          + $" recu {M(received)} pose {M(posed)} | {Callers(3)}");
    }

    public static void Pad(Screen screen)
    {
      if (Armed)
      {
        Logger.Info($"[WIDE]   panneaux : {Describe(screen)}");
      }
    }
  }
}
