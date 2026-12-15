using System;
using System.Collections.Generic;
using System.Reflection;
using FortRise;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;
using MonoMod.Utils;

namespace TFModFortRiseUpscale
{
  /// <summary>
  /// Le rendu en interne agrandi : le jeu raisonne toujours en 320x240, mais il se
  /// dessine dans une cible trois fois plus fine.
  ///
  /// **Le monde ne bouge pas d'un pixel.** Physique, collisions, positions, tailles de
  /// salle : tout reste en 320x240. Les 345 constantes codees en dur du jeu restent donc
  /// vraies, et c'est ce qui separe ce chantier de celui de WiderSet, qui avait du
  /// toutes les reprendre pour passer de 320 a 420.
  ///
  /// **Seules trois choses changent** : la cible de rendu, la matrice des couches, et
  /// ce que <c>Screen.Width</c> raconte. Cette derniere est la cle - elle rend
  /// <c>RenderTarget.Width</c>, donc agrandir la cible ferait croire a TOUT le jeu et a
  /// tous les autres mods que l'ecran fait 960 de large. On la ramene a 320.
  ///
  /// **Ce que ca donne sans textures HD** : exactement l'image d'aujourd'hui, mais les
  /// sprites peuvent se poser sur des tiers de pixel. Le mouvement et surtout la
  /// ROTATION des fleches y gagnent, et aucun filtre d'ecran ne sait fabriquer ca.
  /// </summary>
  public class HdRender : IHookable
  {
    /// <summary>Les finesses proposees, et leur libelle dans les reglages.</summary>
    public static readonly int[] Factors = [2, 3, 4, 5, 6];

    public static readonly string[] FactorNames = ["x2", "x3", "x4", "x5", "x6"];

    /// <summary>
    /// Finesse du rendu : 2 donne 640x480 en interne, 3 donne 960x720, 6 donne 1920x1440.
    ///
    /// **Ce n'est PAS le facteur de la planche HD.** Les deux se ressemblent et les
    /// confondre coute cher. Celui-ci fixe la finesse de la cible ; celui de la planche,
    /// <see cref="HdAtlas.SheetFactor"/>, dit de combien les sous-textures livrees ont
    /// ete agrandies. Monter celui-ci au-dela de la planche lisse davantage et pose les
    /// sprites sur des fractions de pixel plus fines, mais n'invente aucun detail.
    ///
    /// Fige au lancement : les sprites figent leurs decoupes a leur naissance.
    /// </summary>
    public static int Factor { get; private set; } = 3;

    /// <summary>
    /// La taille de salle que le jeu croit avoir, et qu'il gardera.
    ///
    /// **Elle se LIT, elle ne se suppose pas.** Le premier essai la codait en 320x240 et
    /// affichait le jeu tronque : avec le mod WiderSet installe, l'ecran fait 420x240 et
    /// tout le decor deborde de la cible. La bonne valeur est celle que la cible du jeu
    /// annonce au moment ou l'on s'en saisit.
    /// </summary>
    private static int logicalW = 320;
    private static int logicalH = 240;

    /// <summary>Vrai quand le rendu agrandi est en place.</summary>
    public static bool Live { get; private set; }

    /// <summary>Vrai pendant la passe de scene, faux pendant l'etirement final.</summary>
    public static bool Scaling => scaling && !Raw;

    /// <summary>
    /// Vrai le temps d'une recopie PIXEL POUR PIXEL entre deux cibles agrandies : ni
    /// matrice, ni compensation. Voir <see cref="HdReplay"/>, qui s'en sert pour copier
    /// l'ecran tel qu'il est, quelle que soit la cible liee.
    /// </summary>
    public static bool Raw { get; set; }

    /// <summary>Dimensions de la cible agrandie : une pleine page de jeu, en x3.</summary>
    public static int TargetW => logicalW * Factor;
    public static int TargetH => logicalH * Factor;

    /// <summary>La taille de page que le jeu croit avoir : 320x240, ou 420x240 avec WiderSet.</summary>
    public static int LogicalW => logicalW;
    public static int LogicalH => logicalH;

    /// <summary>
    /// La phase courante, pour qui doit lier une cible au milieu d'une autre phase et
    /// la retrouver ensuite : lier une cible recalcule l'agrandissement et rabaisse
    /// l'apres-ecran (voir <see cref="Target_post"/>).
    /// </summary>
    internal static (bool Scaling, bool InPost, RenderTarget2D Bound) SavePhase()
    {
      return (scaling, InPost, bound);
    }

    internal static void RestorePhase((bool Scaling, bool InPost, RenderTarget2D Bound) phase)
    {
      scaling = phase.Scaling;
      InPost = phase.InPost;
      bound = phase.Bound;
    }

    /// <summary>
    /// Faux pendant l'etirement final vers la fenetre.
    ///
    /// Ce dernier dessin va de la cible agrandie vers l'ecran : lui appliquer la
    /// matrice l'agrandirait une seconde fois.
    /// </summary>
    private static bool scaling = true;

    /// <summary>Posee au lancement, une fois la finesse connue.</summary>
    private static Matrix Blowup = Matrix.CreateScale(3f, 3f, 1f);

    public static void Load(IHarmony harmony)
    {
      // Ce que Screen.Width raconte au reste du monde.
      foreach (string name in new[] { nameof(Screen.Width), nameof(Screen.Height) })
      {
        PropertyInfo property = AccessTools.DeclaredProperty(typeof(Screen), name);

        if (property?.GetMethod != null)
        {
          harmony.Patch(property.GetMethod,
              postfix: new HarmonyMethod(typeof(HdRender), nameof(Logical_patch)));
        }
      }

      // **L'ECHELLE aussi doit mentir, pour la meme raison que la largeur.**
      //
      // On la divise par le facteur pour que la cible agrandie remplisse la meme
      // fenetre. Mais le jeu s'en sert pour calculer des tailles en pixels de fenetre,
      // par Screen.Width x Screen.Scale - le motif existe jusque dans FortRise. Un menu
      // qui borne son defilement ainsi obtient 400 au lieu de 1200 et s'arrete bien trop
      // tot : vu sur la liste des mods, dont les quatorze derniers devenaient
      // inatteignables alors que le curseur, lui, continuait de descendre.
      //
      // On rend donc l'echelle d'ORIGINE partout, sauf pendant l'etirement final - le
      // seul endroit qui a besoin de la vraie. C'est exactement le traitement applique a
      // Screen.Width.
      PropertyInfo scaleProp = AccessTools.DeclaredProperty(typeof(Screen), nameof(Screen.Scale));

      if (scaleProp?.GetMethod != null)
      {
        harmony.Patch(scaleProp.GetMethod,
            postfix: new HarmonyMethod(typeof(HdRender), nameof(Scale_patch)));
      }

      PatchBegin(harmony);

      // LE commutateur : la matrice ne vaut que pour la cible principale.
      //
      // Le jeu dessine dans des canevas intermediaires - les tuiles, la lumiere,
      // l'avant-plan - qui sont restes a la taille logique. Y appliquer l'agrandissement
      // ferait sortir leur contenu du cadre. On suit donc la cible liee : agrandissement
      // seulement quand on peint dans la page principale.
      var setTarget = AccessTools.DeclaredMethod(typeof(GraphicsDevice),
          nameof(GraphicsDevice.SetRenderTarget), [typeof(RenderTarget2D)]);

      if (setTarget != null)
      {
        harmony.Patch(setTarget, postfix: new HarmonyMethod(typeof(HdRender), nameof(Target_post)));
      }

      // Les zones de decoupe se donnent en pixels de CIBLE, pas en coordonnees de
      // monde : la matrice ne les touche pas. WiderSet en pose en dur - (50, 0, 320, 240)
      // pour borner le fond a la salle en mode Standard - et sur une cible agrandie elles
      // ne couvraient plus qu'un coin : le fond sortait en petit, en haut a gauche.
      var scissor = AccessTools.DeclaredPropertySetter(typeof(GraphicsDevice), nameof(GraphicsDevice.ScissorRectangle));

      if (scissor != null)
      {
        harmony.Patch(scissor, prefix: new HarmonyMethod(typeof(HdRender), nameof(Scissor_patch)));
      }

      // **Le vrai point d'accroche : SwapSubtexture, et non Initialize.**
      //
      // Mesure : la decoupe du corps d'archer n'est presentee QU'UNE fois par session,
      // pendant LevelLoaderXML, et jamais aux matchs suivants - qui dessinent pourtant
      // des archers. Le jeu ne refabrique donc pas ses sprites : il REBRANCHE un sprite
      // existant sur une autre sous-texture, sans repasser par le decoupage. Toutes les
      // tentatives precedentes cherchaient a mieux decider QUAND tripler ; la question
      // etait OU accrocher.
      // On repare la GRILLE juste avant qu'elle ne serve, et non a la naissance du
      // sprite : c'est le seul moment ou l'on est certain de passer, quel que soit le
      // chemin par lequel le jeu a fabrique ou recycle ce sprite.
      // **On accroche AUSSI Image, la classe de base, et c'est indispensable.**
      //
      // Mesure : pour un archer, aucune garde de la reparation ne parle - la methode
      // n'est jamais atteinte. Le jeu range vraisemblablement ce sprite dans un champ
      // de type Image et appelle Image.Render ; si Sprite.Render masque la methode de
      // base au lieu de la redefinir, l'appel n'arrive jamais chez Sprite. Accrocher
      // les deux ferme la porte quelle que soit la reponse.
      int hooked = 0;

      // GraphicsComponent est ajoute pour la meme raison qu'Image : on a deja constate
      // ce soir que CenterOrigin y est declare et non sur Image. Le rendu peut suivre le
      // meme chemin, et une methode declaree sur une classe de base ne s'accroche qu'a
      // l'endroit ou elle est declaree.
      foreach (Type closed in new[]
      {
        typeof(Sprite<string>), typeof(Sprite<int>), typeof(Image), typeof(GraphicsComponent),
      })
      {
        foreach (MethodInfo render in AccessTools.GetDeclaredMethods(closed))
        {
          if (render.Name != "Render" && render.Name != "DoWrapRender")
          {
            continue;
          }

          if (render.IsAbstract)
          {
            continue;
          }

          try
          {
            harmony.Patch(render, prefix: new HarmonyMethod(typeof(HdRender), nameof(Swap_patch)));
            hooked++;
          }
          catch (Exception e)
          {
            Logger.Info($"[HD] {closed.Name}.{render.Name} non accroche : {e.Message}");
          }
        }
      }

      // **La FABRIQUE, et non le rendu.**
      //
      // Tout sprite du jeu sort de SpriteData.GetSpriteString ou GetSpriteInt - c'est
      // par la que le jeu fabrique ou recycle ses graphiques. Le rendu, lui, ne nous
      // etait jamais parvenu pour un archer : mesure faite, aucune garde ne parlait.
      foreach (MethodInfo made in AccessTools.GetDeclaredMethods(typeof(SpriteData)))
      {
        if (made.Name != "GetSpriteString" && made.Name != "GetSpriteInt")
        {
          continue;
        }

        try
        {
          harmony.Patch(made, postfix: new HarmonyMethod(typeof(HdRender), nameof(Made_patch)));
          hooked++;
        }
        catch (Exception e)
        {
          Logger.Info($"[HD] SpriteData.{made.Name} non accroche : {e.Message}");
        }
      }

      Logger.Info($"[HD] reparation de grille accrochee sur {hooked} methode(s)");

      // Les DEUX decoupages suivent la planche, et il en faut bien deux.
      //
      // Les tailles d'images sont ecrites en taille 1, dans les fichiers SpriteData
      // comme dans le code : sur une planche trois fois plus grande elles decoupent un
      // neuvieme de chaque image. Les sprites passent par Sprite.Initialize, le decor
      // par Tilemap.SetTileset - deux chemins separes, et oublier le second donnait un
      // decor en carres noirs.
      foreach (Type closed in new[] { typeof(Sprite<string>), typeof(Sprite<int>) })
      {
        var init = AccessTools.DeclaredMethod(closed, "Initialize");

        if (init != null)
        {
          harmony.Patch(init,
              prefix: new HarmonyMethod(typeof(HdRender), nameof(Frames_patch)),
              postfix: new HarmonyMethod(typeof(HdRender), nameof(Frames_post)));
        }
      }

      // DIAGNOSTIC : d'ou sort l'origine deja agrandie des sprites qui TOURNENT.
      //
      // Le bouton VERSUS du menu et l'animation FIGHT presentent le meme defaut : un
      // dessin qui orbite autour d'eux au lieu de tourner sur lui-meme. L'origine arrive
      // au dessin a 96 pour une source de 192, donc deja agrandie.
      //
      // On cherche ici QUI la pose, plutot que de deviner la classe a patcher. Le
      // premier essai visait les methodes DECLAREES sur Image et n'accrochait
      // probablement rien : AccessTools.Method, lui, remonte les classes de base.
      // Mesure : CenterOrigin est DECLARE sur GraphicsComponent, pas sur Image. Le
      // premier essai, qui ne cherchait que les methodes declarees sur Image, n'a donc
      // jamais rien accroche - et Harmony refuse de patcher une methode heritee, ce qui
      // faisait echouer tout l'accrochage et laissait le jeu sans HD.
      MethodInfo center = AccessTools.DeclaredMethod(typeof(GraphicsComponent), "CenterOrigin");

      if (center != null)
      {
        harmony.Patch(center, postfix: new HarmonyMethod(typeof(HdRender), nameof(Center_patch)));
      }
      else
      {
        Logger.Error("[HD] GraphicsComponent.CenterOrigin introuvable : origines non corrigees");
      }

      // NOTE : ne PAS faire mentir Subtexture.Width. Essaye, mesure, casse.
      //
      // L'idee etait de rendre la taille d'origine pour que les origines centrees se
      // calculent dans la bonne echelle. Mais Tilemap.SetTileset determine combien de
      // tuiles tiennent dans la planche en divisant sa largeur par la taille d'une
      // tuile : diviser la largeur par le facteur pendant qu'on multiplie la taille des
      // tuiles d'autant effondre le compte, et le decor sort en confettis. Verifie a
      // l'image, et le bouton VERSUS n'en etait pas corrige pour autant - preuve que son
      // origine ne vient pas de la.

      var setTileset = AccessTools.DeclaredMethod(typeof(Tilemap), nameof(Tilemap.SetTileset),
          [typeof(Monocle.Texture), typeof(Rectangle), typeof(int), typeof(int), typeof(int)]);

      if (setTileset != null)
      {
        harmony.Patch(setTileset, prefix: new HarmonyMethod(typeof(HdRender), nameof(Tileset_patch)));
      }

      // Les couches de fond qui defilent bouclent sur la taille de leur image, LUE en
      // texels : une image trois fois plus fine bouclait sur 960 au lieu de 320, et
      // laissait derriere elle un trou de la largeur de son deplacement.
      foreach (ConstructorInfo ctor in typeof(TowerFall.Background.ScrollLayer).GetConstructors())
      {
        harmony.Patch(ctor, postfix: new HarmonyMethod(typeof(HdRender), nameof(Scroll_patch)));
      }

      // NOTE : la position des tuiles ne se corrige PAS, et c'est mesure.
      //
      // Un patche divisait ici la position par le facteur, pour compenser un decor qui
      // s'etalait sur trois fois sa surface. Le diagnostic etait faux : cet etalement
      // venait du grossissement general - Level.CoreRender recopiait un avant-plan deja
      // triple a travers la matrice - et non des tuiles.
      //
      // Les nombres, releves au dessin : les positions entrantes valent 20 et
      // 30/40/50/60, soit une grille de DIX pixels, la grille logique. Tilemap.LoadCSV
      // ne suit donc pas la largeur triplee des rectangles de decoupe. Les diviser
      // donnait un pas de 3,33 px : des tuiles de trente pixels espacees de dix, qui se
      // chevauchaient trois pour une sur 340 px de large au lieu de 960.
      //
      // Seule l'ECHELLE doit etre compensee, et HdDraw s'en charge.

      // Les cibles intermediaires grandissent AVEC le reste, et c'est indispensable.
      //
      // Level.CoreRender dessine tout le jeu - decor, archers, fleches - dans un
      // foregroundRenderTarget de 320x240 code en dur, puis le recopie dans la cible
      // principale. Le laisser a sa taille plafonne donc TOUTE l'image a la finesse
      // d'origine, quoi qu'on fasse par ailleurs : seul le fond, qui va directement
      // dans la grande cible, en rechappait. C'est ce qui rendait les textures HD
      // invisibles alors que les 124103 substitutions se faisaient toutes.
      harmony.Patch(
          AccessTools.DeclaredConstructor(typeof(RenderTarget2D),
              [typeof(GraphicsDevice), typeof(int), typeof(int)]),
          prefix: new HarmonyMethod(typeof(HdRender), nameof(Target_patch)));

      harmony.Patch(
          AccessTools.DeclaredConstructor(typeof(Canvas), [typeof(int), typeof(int)]),
          prefix: new HarmonyMethod(typeof(HdRender), nameof(Canvas_patch)));

      // NOTE historique : ils ne l'etaient plus, et c'etait une erreur.
      //
      // Le jeu en cree trois de la taille d'une salle - les tuiles du decor, le calque
      // de lumiere, l'avant-plan - et chacun est une cible ou l'on dessine avant de la
      // dessiner elle-meme. Les tripler demandait de faire coincider la matrice et la
      // compensation DEUX fois de suite, et chaque erreur d'un facteur trois s'y
      // multipliait : le decor sortait en petits carres et l'eclairage avec une couture
      // au tiers de l'ecran.
      //
      // Laisses en 320x240, ils se remplissent normalement puis la matrice les agrandit
      // comme le reste. Le decor y perd sa finesse - il reste dessine en taille 1 - mais
      // il est JUSTE, et les archers, eux, gardent toute la leur parce qu'ils vont
      // directement dans la cible principale. C'est le bon compromis tant que le sujet
      // est les sprites de joueur.
    }

    /// <summary>
    /// Redirige TOUTES les ouvertures de lot vers celle qui prend une matrice.
    ///
    /// On ne suppose pas laquelle FNA appelle en interne : on les prend par le nombre
    /// de parametres, et les courtes sont detournees vers la longue avec une identite -
    /// que le patche de la longue agrandit ensuite. Une seule multiplication, quel que
    /// soit le chemin.
    /// </summary>
    private static void PatchBegin(IHarmony harmony)
    {
      MethodInfo full = null;
      var others = new List<MethodInfo>();

      foreach (MethodInfo method in typeof(SpriteBatch).GetMethods(
          BindingFlags.Public | BindingFlags.Instance))
      {
        if (method.Name != "Begin")
        {
          continue;
        }

        ParameterInfo[] parameters = method.GetParameters();

        if (parameters.Length > 0 && parameters[parameters.Length - 1].ParameterType == typeof(Matrix))
        {
          full = method;
        }
        else
        {
          others.Add(method);
        }
      }

      if (full == null)
      {
        Logger.Error("[HD] aucune surcharge Begin avec matrice : rendu agrandi indisponible");
        return;
      }

      FullBegin = full;

      harmony.Patch(full, prefix: new HarmonyMethod(typeof(HdRender), nameof(Begin_patch)));

      foreach (MethodInfo method in others)
      {
        harmony.Patch(method, prefix: new HarmonyMethod(typeof(HdRender), nameof(BeginShort_patch)));
      }

      Logger.Info($"[HD] Begin : 1 avec matrice, {others.Count} redirigees");
    }

    private static MethodInfo FullBegin;

    /// <summary>
    /// Une decoupe posee pendant qu'on peint dans une cible agrandie grandit avec elle.
    /// Pas pendant l'etirement final ni l'apres-ecran : la, on dessine dans la fenetre.
    /// </summary>
    private static void Scissor_patch(ref Rectangle value)
    {
      if (!Live || !scaling || InPost || bound == null || !Wanted(bound))
      {
        return;
      }

      value = new Rectangle(value.X * Factor, value.Y * Factor, value.Width * Factor, value.Height * Factor);
    }

    /// <summary>Suit la cible liee : on n'agrandit que la page principale.</summary>
    private static void Target_post(RenderTarget2D renderTarget)
    {
      if (!Live)
      {
        return;
      }

      // On agrandit quand on peint dans la page principale OU dans une cible qu'on a
      // soi-meme triplee : les deux representent le niveau a l'echelle trois.
      bound = renderTarget;
      scaling = Wanted(renderTarget);

      // **Lier une cible, c'est SORTIR de la phase d'apres-ecran.** Sans cette ligne,
      // InPost restait vrai d'une image sur l'autre : EndBlit le levait a la fin d'une
      // image, et plus rien ne le rabaissait avant que la scene entiere ne soit dessinee
      // dans l'image suivante. Tout le jeu se dessinait donc avec l'ordre de matrices
      // reserve a l'apres-ecran.
      //
      // Ce que cela coutait, et pourquoi cela ne se voyait presque jamais : dans le bon
      // ordre un point donne (p - camera) x facteur, dans le mauvais p x facteur -
      // camera. Les deux sont IDENTIQUES quand la camera est a l'origine, ce qui est le
      // cas de presque tout - les salles tiennent dans un ecran, et les couches de menu
      // sans camera recoivent une identite. Le defaut n'apparaissait donc que la ou une
      // camera se deplace vraiment : les menus qui defilent, dont le contenu ne bougeait
      // que d'un tiers du deplacement demande, si bien que le curseur atteignait le bas
      // de la liste alors que l'image n'y etait jamais arrivee.
      InPost = false;
    }

    /// <summary>La cible actuellement liee, pour savoir ou l'on retombe apres un blit.</summary>
    private static RenderTarget2D bound;

    /// <summary>
    /// Cette cible represente-t-elle le monde a l'echelle agrandie.
    ///
    /// On agrandit quand on peint dans la page principale OU dans une cible qu'on a
    /// soi-meme agrandie : les deux portent le niveau. La fenetre, elle, jamais.
    /// </summary>
    private static bool Wanted(RenderTarget2D renderTarget)
    {
      Screen screen = Engine.Instance != null ? Engine.Instance.Screen : null;

      return renderTarget != null && screen != null
          && (ReferenceEquals(renderTarget, screen.RenderTarget) || IsTripled(renderTarget));
    }

    /// <summary>Les images d'animation suivent la taille de leur planche.</summary>
    private static void Frames_patch(Image __instance, ref int frameWidth, ref int frameHeight,
        ref int frameSep)
    {
      // Une texture de mod declaree fine arrive avec des tailles deja en texels. Ni la
      // multiplication ni la reduction qui suivent ne la concernent - la seconde la
      // prendrait pour une taille "d'une autre echelle" et la couperait en deux.
      if (HdAtlas.ModFactor(__instance?.Texture?.Texture2D) > 0)
      {
        return;
      }

      // La DECOUPE suit la planche, pas la finesse du rendu : c'est la planche qui dit
      // combien de texels occupe une image.
      if (!HdAtlas.IsHd(__instance?.Texture))
      {
        // **Le sens INVERSE, et c'est lui qui rendait les archers invisibles.**
        //
        // Un sprite peut naitre sur la texture D'ORIGINE avec des tailles d'image deja
        // triplees : elles survivent dans les donnees partagees d'un match a l'autre,
        // alors que le sprite, lui, renait ailleurs. Il decoupe alors des cases trois
        // fois trop grandes dans une planche qui ne l'est pas, lit hors limites et
        // disparait - avec des debris la ou la lecture deborde.
        //
        // Mesure au second match : image 60x120 - soit 20 et 40 tripls - sur une texture
        // de 2048x2048, celle du jeu. On les ramene a l'echelle de LEUR planche.
        // TOUT sprite ne au dehors, sans seuil : c'est la piste du moment. Un sprite non
        // reconnu garde des images a la taille d'origine alors que sa case dans la
        // planche est trois fois plus grande - il n'affiche que son coin superieur
        // gauche, soit le haut de la tete pour un archer.
        if (HdAtlas.Live && __instance?.Texture != null && frameWidth > 0 && missed < 20)
        {
          missed++;
          Texture2D t2d = __instance.Texture.Texture2D;

          Logger.Error($"[HD] NON RECONNU ({missed}) {__instance.GetType().Name} : "
              + $"image {frameWidth}x{frameHeight}, texture "
              + $"{(t2d == null ? "nulle" : t2d.Width + "x" + t2d.Height)}, "
              + $"rect {__instance.Texture.Rect.X},{__instance.Texture.Rect.Y} "
              + $"{__instance.Texture.Rect.Width}x{__instance.Texture.Rect.Height}");

          // **La pile d'appel, dans une SALLE et non dans un menu.**
          //
          // Un premier essai se declenchait des trente texels : il a tire sur un portrait
          // d'archer du rollcall, dont la taille legitime de 60x120 est exactement celle
          // d'un corps d'archer triple. La coincidence est facheuse et elle a coute une
          // fausse piste, alors que la distinction est simple - le defaut se produit
          // pendant une manche, pas dans un menu.
          if (!blamed && frameWidth >= 30 && frameWidth % HdAtlas.SheetFactor == 0
              && Engine.Instance?.Scene is TowerFall.Level)
          {
            blamed = true;
            Logger.Error($"[HD] fabrique EN SALLE, image {frameWidth}x{frameHeight} :\n"
                + System.Environment.StackTrace);
          }
        }

        int back = HdAtlas.SheetFactor;

        // **Le critere est la DIVISIBILITE, pas une taille.** Un seuil a trente-deux
        // texels laissait passer toutes les petites images : 10x10 devenu 30x30 restait
        // triple sur une planche qui ne l'est pas, et le sprite n'affichait qu'un
        // neuvieme de lui-meme - son coin superieur gauche. Une taille d'origine
        // rarement divisible par le facteur, elle, se reconnait sans seuil arbitraire.
        if (HdAtlas.Live && frameWidth > 0 && frameHeight > 0
            && frameWidth % back == 0 && frameHeight % back == 0)
        {
          missed++;

          if (missed <= 6)
          {
            Logger.Info($"[HD] image d'une autre echelle ({missed}) : "
                + $"{frameWidth}x{frameHeight} ramenee a "
                + $"{frameWidth / back}x{frameHeight / back} sur la planche d'origine");
          }

          frameWidth /= back;
          frameHeight /= back;
          frameSep /= back;
        }

        return;
      }

      int a = HdAtlas.SheetFactor;

      // **On RETIENT la taille d'origine, avant de la tripler.**
      //
      // C'est la seule fois de la session ou le jeu nous la montre, et c'est la donnee
      // qui manquait pour reparer les sprites recycles : ceux-la arrivent deja
      // fabriques, sans jamais repasser par ici, et rien dans leur etat ne dit si leur
      // grille a ete agrandie. La case, elle, n'est connue qu'APRES le decoupage - d'ou
      // le relais par un postfixe.
      pendingW = frameWidth;
      pendingH = frameHeight;

      // **Compte les decoupes de CORPS d'archer, avec la scene ou elles ont lieu.**
      //
      // Le relevé au dessin montre 36x60 au premier match et 12x20 aux suivants, sans
      // qu'aucune ligne "non reconnu" n'accompagne le second cas. Le sprite n'est donc
      // ni refuse ni mal traite : il n'est jamais PRESENTE. Ce compteur le prouve ou
      // l'infirme - si le premier match en compte et pas les suivants, le jeu reutilise
      // un sprite fabrique avant notre rebranchement et ne le reinitialise plus.
      if (frameWidth == 12 && frameHeight == 20)
      {
        Logger.Info($"[HD] decoupe de corps presentee, scene "
            + $"{Engine.Instance?.Scene?.GetType().Name ?? "aucune"}");
      }

      // **Une image ne se triple qu'UNE fois, et il faut le garantir.**
      //
      // Mesure au second match : des images arrivaient a 36x36 et 36x60, soit 12 et 20
      // deja triples, et se faisaient tripler encore - 108 et 180 texels, largement hors
      // de leur case. Les archers devenaient invisibles, avec des debris la ou la
      // lecture debordait. Le jeu recree ses sprites en recopiant les tailles d'un
      // sprite vivant, deja traite par nous.
      //
      // On retient donc ce qu'on a deja touche. Une table a references faibles : un
      // sprite oublie par le jeu s'efface d'elle-meme, sans nous obliger a savoir quand
      // une manche se termine - ce que Monocle ne dit pas.
      // **On ne retient PLUS quels sprites ont ete traites, et c'est le correctif.**
      //
      // Une table a references faibles gardait les objets deja triples. Mais le jeu
      // REUTILISE le meme sprite d'un match a l'autre en le reinitialisant avec les
      // valeurs d'origine : on le reconnaissait, on refusait de le tripler, et il
      // restait a l'echelle du jeu sur une planche qui ne l'est pas. Mesure au second
      // match : source de 12x20 la ou la planche en reserve 36x60 - le coin superieur
      // gauche de la case, soit la tete et l'epaule, puis reduit encore d'un tiers par
      // la compensation. Quatre pixels de large.
      //
      // Seule la VALEUR compte, jamais l'identite de l'objet : une taille d'origine
      // depasse rarement une vingtaine de texels, et n'est presque jamais divisible par
      // le facteur. Ce critere-la ne se trompe pas de question.
      if ((frameWidth > 32 || frameHeight > 32) && frameWidth % a == 0 && frameHeight % a == 0)
      {
        sliced++;

        if (sliced <= 6)
        {
          Logger.Info($"[HD] decoupe deja faite ({sliced}) {__instance.GetType().Name} : "
              + $"{frameWidth}x{frameHeight} laisse tel quel");
        }

        return;
      }


      frameWidth *= a;
      frameHeight *= a;
      frameSep *= a;
    }

    /// <summary>Les planches de tuiles qui lisent la planche agrandie.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Tilemap, object>
        hdMaps = new System.Runtime.CompilerServices.ConditionalWeakTable<Tilemap, object>();

    /// <summary>
    /// Les tuiles aussi : leur decoupe suit la planche.
    ///
    /// Une planche de tuiles livree fine par un mod de contenu (une tour, voir
    /// <see cref="HdMods"/>) se decoupe avec SON facteur : le niveau l'annonce en tuiles
    /// de dix, et il en faut trente dans une planche x3. Le dessin, lui, la compense
    /// deja comme toute texture de mod.
    /// </summary>
    private static void Tileset_patch(Tilemap __instance, Monocle.Texture tileset,
        ref int tileWidth, ref int tileHeight, ref int tileSep)
    {
      int mod = HdAtlas.ModFactor(tileset?.Texture2D);

      if (mod > 0)
      {
        tileWidth *= mod;
        tileHeight *= mod;
        tileSep *= mod;
        return;
      }

      if (!HdAtlas.IsHd(tileset))
      {
        return;
      }

      int sheet = HdAtlas.SheetFactor;

      tileWidth *= sheet;
      tileHeight *= sheet;
      tileSep *= sheet;

      hdMaps.Remove(__instance);
      hdMaps.Add(__instance, null);
    }


    /// <summary>Ramene la boucle d'une couche qui defile a la taille du monde.</summary>
    private static void Scroll_patch(TowerFall.Background.ScrollLayer __instance)
    {
      Monocle.Texture texture = __instance.Image?.Texture;
      int f = HdAtlas.ModFactor(texture?.Texture2D);

      if (f == 0 && HdAtlas.IsHd(texture))
      {
        f = HdAtlas.SheetFactor;
      }

      if (f > 1)
      {
        __instance.WrapSize = new Vector2(Math.Max(320f, __instance.Image.Width / f),
            Math.Max(240f, __instance.Image.Height / f));
      }
    }

    /// <summary>Combien de fois le centrage a ete vu, pour ne pas noyer le journal.</summary>
    private static int centred;

    /// <summary>Decoupes anormales, et sprites nes hors de la planche agrandie.</summary>
    private static int sliced, missed;

    private static bool blamed;


    /// <summary>
    /// Ramene une origine centree en unites d'origine - et le DIT, les premieres fois.
    ///
    /// Un graphique qui se centre le fait sur sa propre taille d'image. Or c'est NOUS
    /// qui triplons ces tailles, pour qu'elles suivent la planche : l'origine sort donc
    /// deja agrandie, et la compensation au dessin, qui multiplie tout par le facteur,
    /// l'envoie une fois trop loin. Le graphique se decale alors de sa propre demi-
    /// largeur et tourne autour de ce point au lieu de tourner sur lui-meme.
    /// </summary>
    private static void Center_patch(GraphicsComponent __instance)
    {
      if (__instance is not Image image)
      {
        return;
      }

      // Une texture de mod declaree fine s'est centree sur des texels, elle aussi : elle
      // redescend de son propre facteur. C'est ce qui fait tourner le chapeau d'un archer
      // forge sur lui-meme.
      int mod = HdAtlas.ModFactor(image.Texture?.Texture2D);

      if (mod > 0)
      {
        __instance.Origin /= mod;
        return;
      }

      // Seuls les graphiques qui LISENT la planche agrandie sont concernes : les autres
      // se sont centres sur des dimensions d'origine, et sont deja justes.
      if (!HdAtlas.IsHd(image.Texture))
      {
        return;
      }

      Vector2 before = __instance.Origin;

      __instance.Origin /= HdAtlas.SheetFactor;

      if (centred < 6 && TFModFortRiseUpscaleModule.Settings.Diagnostic)
      {
        centred++;
        Logger.Info($"[HD] centrage {__instance.GetType().Name} : "
            + $"{before.X:0.#},{before.Y:0.#} -> {__instance.Origin.X:0.#},{__instance.Origin.Y:0.#}");
      }
    }

    private static int swaps;

    /// <summary>Taille d'image d'origine retenue au vol, le temps du postfixe.</summary>
    private static int pendingW, pendingH;

    /// <summary>
    /// Taille d'image D'ORIGINE, par coin de case.
    ///
    /// La seule donnee exterieure qui dise si la grille d'un sprite a ete agrandie ou
    /// non. FramesX ne le peut pas : le sprite l'a calcule lui-meme en divisant la bande
    /// agrandie par sa taille d'origine, si bien qu'un calcul fonde dessus valide
    /// l'erreur au lieu de la corriger.
    /// </summary>
    private static readonly Dictionary<(int, int), (int W, int H)> vanilla = new();

    /// <summary>
    /// Taille d'image d'origine, indexee par la FORME de la bande.
    ///
    /// Recours quand la case exacte n'a jamais ete decoupee. Les bandes de meme
    /// dimension appartiennent a une meme famille - les tetes entre elles, les corps
    /// entre eux - et partagent donc leur decoupage.
    /// </summary>
    private static readonly Dictionary<(int, int), (int W, int H)> byShape = new();

    /// <summary>Toutes les tailles d'image d'origine rencontrees.</summary>
    private static readonly HashSet<(int, int)> seenSizes = new();

    /// <summary>
    /// Associe la taille d'origine a sa case, une fois le decoupage fait.
    ///
    /// Au prefixe on connait la taille mais pas la case ; les rectangles n'existent pas
    /// encore. Apres coup, le premier d'entre eux donne le coin.
    /// </summary>
    private static void Frames_post(Image __instance)
    {
      if (pendingW <= 0 || pendingH <= 0)
      {
        return;
      }

      int w = pendingW;
      int h = pendingH;

      pendingW = 0;
      pendingH = 0;

      Rectangle[] rects = __instance is Sprite<int> i ? i.FrameRects
          : __instance is Sprite<string> t ? t.FrameRects : null;

      if (rects == null || rects.Length == 0)
      {
        return;
      }

      vanilla[(rects[0].X, rects[0].Y)] = (w, h);

      // **Indexee AUSSI par la forme de la bande.** Les tetes d'archers, les cadavres,
      // les corps partagent chacun une meme taille de bande : une seule decoupee
      // renseigne toutes ses semblables. Sans cela, un archer dont la bande n'a jamais
      // ete presentee cette session reste sans tete - vu en jeu au troisieme match,
      // sur player/head/Crown0.
      if (HdAtlas.RectAt(__instance.Texture.Texture2D, rects[0], out Rectangle band))
      {
        byShape[(band.Width, band.Height)] = (w, h);
      }

      // **Et le catalogue des tailles d'image vues.** Dernier recours, et le plus large :
      // les bandes different d'un archer a l'autre - 612 pixels pour l'un, 468 pour
      // l'autre - mais TOUS les corps se decoupent en cases de meme taille. Un archer
      // jamais joue de la session n'a donc ni sa case ni sa forme connues, alors que sa
      // taille d'image, elle, l'est depuis longtemps. Vu en jeu : deux archers neufs
      // n'affichaient que leur tete, les tetes ayant toutes la meme forme de bande.
      seenSizes.Add((w, h));
    }

    /// <summary>
    /// Dit UNE FOIS par motif pourquoi la reparation ne s'est pas faite.
    ///
    /// Les gardes sortaient en silence : le compteur affichait zero redecoupe et zero
    /// erreur, sans qu'on puisse savoir laquelle des quatre avait ferme la porte.
    /// Deviner laquelle a deja coute trois essais.
    /// </summary>
    private static readonly HashSet<string> reasons = new HashSet<string>();

    private static void Why(string reason)
    {
      if (!TFModFortRiseUpscaleModule.Settings.Diagnostic)
      {
        return;
      }

      lock (reasons)
      {
        if (reasons.Add(reason))
        {
          Logger.Info("[HD] pas de redecoupe : " + reason);
        }
      }
    }

    /// <summary>
    /// Verifie la grille de decoupe juste avant le dessin, et la refait si elle est
    /// restee a la mesure du jeu.
    ///
    /// **On ne se sert d'AUCUNE taille memorisee, et c'est ce qui rend ce calcul sur.**
    /// Le sprite sait combien d'images tiennent en largeur et en hauteur - FramesX et
    /// FramesY decrivent la GRILLE, pas l'echelle - et la sous-texture dit quelle
    /// surface couvrir. Diviser l'une par l'autre donne la decoupe juste, que la planche
    /// soit celle du jeu ou une planche trois fois plus grande. Aucun seuil, aucune
    /// divisibilite, aucun pari sur des tailles typiques.
    ///
    /// **Au RENDU et non a la naissance**, apres trois impasses. Le decoupage n'est
    /// presente qu'une fois par session, SwapSubtexture n'est jamais appele, et les
    /// sous-textures ne derivent pas - pourtant les cases arrivent au tiers de leur
    /// taille. Peu importe desormais par quel chemin le jeu fabrique ou recycle ce
    /// sprite : le rendu est le seul moment ou l'on est certain de passer.
    ///
    /// **Une tentative precedente corrigeait le rectangle AU DESSIN, et c'etait faux** :
    /// elle testait si la lecture agrandie tenait encore dans sa case, ce qui n'est
    /// concluant que pour un sprite d'une seule image. Sur une bande a plusieurs
    /// rangees, une case deja juste peut etre triplee et tenir quand meme - d'ou six
    /// tetes empilees a la place d'un archer.
    /// </summary>
    /// <summary>
    /// Repare la grille d'un sprite au sortir de la fabrique du jeu.
    ///
    /// C'est le point de passage OBLIGE : tout graphique du jeu sort de la, qu'il soit
    /// fabrique ou recycle. Le rendu, lui, ne nous parvenait jamais pour un archer.
    /// </summary>
    private static void Made_patch(SpriteData __instance, string id, object __result)
    {
      if (!Live || __result is not Image made)
      {
        return;
      }

      // **La taille d'origine se LIT dans les donnees du jeu.**
      //
      // Elle y est ecrite noir sur blanc, par sprite : FrameWidth et FrameHeight. Toute
      // la cascade de recours qui precede - case exacte, forme de bande, catalogue des
      // tailles - devinait ce que le fichier dit. Et elle laissait passer des cas :
      // chaque archer jamais joue de la session gardait une tete, un arc ou un corps
      // tronque, selon la famille deja rencontree.
      //
      // On la lit ici parce que l'identifiant du sprite n'existe qu'a la fabrique. Une
      // panne de lecture retombe sur la cascade, qui reste en second rideau.
      try
      {
        Dictionary<string, System.Xml.XmlElement> defs = __instance?.GetSprites();

        if (defs != null && id != null && defs.TryGetValue(id, out System.Xml.XmlElement xml))
        {
          int fw = Number(xml, "FrameWidth");
          int fh = Number(xml, "FrameHeight");

          if (fw > 0 && fh > 0)
          {
            Learn(made, fw, fh);
          }
        }
      }
      catch (Exception)
      {
        // Donnees illisibles : la cascade prend le relais.
      }

      Swap_patch(made);
    }

    private static int Number(System.Xml.XmlElement xml, string tag)
    {
      System.Xml.XmlElement child = xml?[tag];

      return child != null && int.TryParse(child.InnerText, out int value) ? value : 0;
    }

    /// <summary>Retient la taille d'origine de ce sprite, par sa case.</summary>
    private static void Learn(Image sprite, int w, int h)
    {
      Rectangle[] rects = sprite is Sprite<int> i ? i.FrameRects
          : sprite is Sprite<string> t ? t.FrameRects : null;

      if (rects == null || rects.Length == 0)
      {
        return;
      }

      vanilla[(rects[0].X, rects[0].Y)] = (w, h);
      seenSizes.Add((w, h));

      if (HdAtlas.RectAt(sprite.Texture?.Texture2D, rects[0], out Rectangle band))
      {
        byShape[(band.Width, band.Height)] = (w, h);
      }
    }

    private static void Swap_patch(Image __instance)
    {
      // **Le chemin rapide d'abord, et sans reflexion.** Cette methode est appelee pour
      // CHAQUE graphique a CHAQUE image : passer par DynamicData y coutait un
      // enveloppeur de reflexion des centaines de fois par image, et le jeu ramait
      // visiblement. Les proprietes sont publiques sur Sprite - il n'y avait aucune
      // raison de les atteindre autrement.
      if (!Live)
      {
        return;
      }

      if (__instance is Sprite<int> ints)
      {
        Regrid(ints, ints.FramesX, ints.FramesY, ints.FrameRects);
      }
      else if (__instance is Sprite<string> texts)
      {
        Regrid(texts, texts.FramesX, texts.FramesY, texts.FrameRects);
      }
    }

    /// <summary>
    /// Refait la grille de decoupe si elle est restee a la mesure du jeu.
    ///
    /// **On ne se sert d'AUCUNE taille memorisee.** Le sprite dit combien d'images
    /// tiennent en largeur et en hauteur - FramesX et FramesY decrivent la GRILLE, pas
    /// l'echelle - et notre carte dit quelle surface la case couvre. Diviser l'une par
    /// l'autre donne la decoupe juste, que la planche soit celle du jeu ou une planche
    /// trois fois plus grande. Aucun seuil, aucune divisibilite, aucun pari.
    ///
    /// La case vient de NOTRE carte et non du sprite : Image.Texture rend l'enveloppe de
    /// la planche entiere, et le sprite ne garde aucune sous-texture en champ - verifie.
    /// Mais la premiere image est posee a l'origine de la case, et la carte sait a quelle
    /// sous-texture cette position appartient.
    /// </summary>
    private static void Regrid(Image sprite, int framesX, int framesY, Rectangle[] rects)
    {
      if (framesX <= 0 || framesY <= 0 || rects == null || rects.Length == 0)
      {
        return;
      }

      Monocle.Texture sheet = sprite.Texture;

      if (sheet == null || !HdAtlas.IsHd(sheet))
      {
        return;
      }

      if (!HdAtlas.RectAt(sheet.Texture2D, rects[0], out Rectangle whole))
      {
        Why($"case introuvable en {rects[0].X},{rects[0].Y} {rects[0].Width}x{rects[0].Height}");
        return;
      }

      // **FramesX ne dit PAS la verite sur la grille, et c'est le piege.**
      //
      // Le sprite l'a calcule lui-meme en divisant la bande agrandie par sa taille
      // d'image d'origine : il croit avoir trois fois plus d'images qu'en realite - 36
      // colonnes au lieu de 12 - si bien que 468/36 retombe sur 13, la taille fausse.
      // Un calcul fonde dessus valide l'erreur au lieu de la corriger.
      //
      // La seule donnee exterieure fiable est la taille d'image D'ORIGINE, que le jeu
      // nous montre a la seule initialisation de la session (voir Frames_patch). Si la
      // grille courante lui est identique, elle n'a pas ete agrandie : on la multiplie.
      if (!vanilla.TryGetValue((whole.X, whole.Y), out (int W, int H) origin)
          && !byShape.TryGetValue((whole.Width, whole.Height), out origin))
      {
        // Dernier recours : la taille courante est-elle une taille d'origine connue ?
        if (!seenSizes.Contains((rects[0].Width, rects[0].Height)))
        {
          Why($"taille d'origine inconnue pour la case en {whole.X},{whole.Y} "
              + $"({whole.Width}x{whole.Height}), cases de {rects[0].Width}x{rects[0].Height}");
          return;
        }

        origin = (rects[0].Width, rects[0].Height);
      }

      if (rects[0].Width != origin.W || rects[0].Height != origin.H)
      {
        return;
      }

      int w = origin.W * HdAtlas.SheetFactor;
      int h = origin.H * HdAtlas.SheetFactor;

      if (w <= 0 || h <= 0 || w > whole.Width || h > whole.Height)
      {
        Why($"agrandissement impossible : {origin.W}x{origin.H} x{HdAtlas.SheetFactor} "
            + $"ne tient pas dans {whole.Width}x{whole.Height}");
        return;
      }

      framesX = Math.Max(1, whole.Width / w);

      for (int i = 0; i < rects.Length; i++)
      {
        int column = i % framesX;
        int row = i / framesX;

        rects[i] = new Rectangle(whole.X + column * w, whole.Y + row * h, w, h);
      }

      if (swaps < 4 && TFModFortRiseUpscaleModule.Settings.Diagnostic)
      {
        swaps++;
        Logger.Info($"[HD] grille refaite : {framesX}x{framesY} sur une case de "
            + $"{whole.Width}x{whole.Height}, cases de {w}x{h}");
      }
    }

    /// <summary>
    /// L'echelle que le jeu doit continuer a lire : celle d'AVANT l'agrandissement.
    ///
    /// Pendant l'etirement final on rend la vraie, celle qui fait tenir la cible
    /// agrandie dans la fenetre. Partout ailleurs on rend l'ancienne, pour que
    /// Screen.Width x Screen.Scale redonne la taille de fenetre attendue.
    /// </summary>
    private static void Scale_patch(ref float __result)
    {
      if (Live && (scaling || InScreenRender))
      {
        __result *= Factor;
      }
    }

    /// <summary>
    /// Vrai pendant <c>Screen.Render</c>, l'etirement final.
    ///
    /// **C'est la que se dessine le tremblement d'ecran**, et il lit l'echelle. Le
    /// decalage vaut <c>OffsetAdd x Scale</c> pixels de fenetre, et les trois copies qui
    /// bouclent l'image se posent a <c>Width x Scale</c> de la premiere. Or Width rend
    /// deja la largeur LOGIQUE (320) : il lui faut l'echelle logique en face. Avec
    /// l'echelle reelle - divisee par le facteur - le decalage tombait au tiers ou a la
    /// moitie, et les copies se posaient au milieu de l'image au lieu de a cote : un
    /// ecran qui bouge, mais n'importe comment.
    ///
    /// Rien d'autre ne lit l'echelle pendant l'etirement : la zone de dessin et la
    /// fenetre sont deja calculees, sur le champ et non sur cette propriete.
    /// </summary>
    public static bool InScreenRender { get; set; }

    /// <summary>Ce que le jeu doit continuer a lire : la taille LOGIQUE.</summary>
    private static void Logical_patch(ref int __result)
    {
      if (Live)
      {
        __result /= Factor;
      }
    }

    /// <summary>
    /// Pose l'agrandissement sur la matrice du lot - et l'ORDRE compte, dans les deux
    /// sens selon la phase.
    ///
    /// **Pour le monde**, la matrice du jeu est celle de la camera, exprimee en unites
    /// logiques : on veut (p - camera) x facteur, donc l'agrandissement vient APRES.
    ///
    /// **Pour PostScreen**, la matrice met a l'echelle PUIS translate des bandes
    /// laterales - une translation en pixels de FENETRE, qui ne doit pas etre agrandie.
    /// L'agrandissement doit donc venir AVANT, pour ne rattraper que la division de
    /// Screen.Scale.
    ///
    /// Mesure qui l'a etabli : zone de dessin {X:200, largeur 1200}, position demandee
    /// 160, echelle d'ecran 1,25. Dans le mauvais ordre, (160 x 1,25 + 200) x 3 = 1200
    /// au lieu de 160 x 3,75 + 200 = 800 - un decalage de 400 pixels vers la droite, et
    /// c'est exactement ce qu'on voyait sur le nom du niveau et le FIGHT.
    /// </summary>
    private static bool Begin_patch(ref Matrix transformMatrix)
    {
      Matrix received = transformMatrix;

      if (Live && scaling && !Raw)
      {
        transformMatrix = InPost
            ? Blowup * transformMatrix
            : transformMatrix * Blowup;
      }

      HdWideTrace.Begin(received, transformMatrix, scaling, InPost);
      return true;
    }

    /// <summary>
    /// Une ouverture sans matrice devient une ouverture avec matrice identite.
    ///
    /// Sans cela, ce qui s'y dessine se poserait au coin superieur gauche de la cible,
    /// sur un neuvieme de sa surface : le lot n'aurait aucune transformation alors que
    /// la cible, elle, a triple.
    /// </summary>
    private static bool BeginShort_patch(SpriteBatch __instance, object[] __args, MethodBase __originalMethod)
    {
      if (!Live || !scaling || Raw || FullBegin == null)
      {
        HdWideTrace.Begin(Matrix.Identity, Matrix.Identity, scaling, InPost);
        return true;
      }

      try
      {
        ParameterInfo[] wanted = FullBegin.GetParameters();
        var args = new object[wanted.Length];

        // Les surcharges courtes sont des prefixes de la longue : on recopie ce qu'on
        // a, et l'on complete par les valeurs par defaut de FNA.
        for (int i = 0; i < wanted.Length; i++)
        {
          args[i] = i < __args.Length ? __args[i] : null;
        }

        args[wanted.Length - 1] = Matrix.Identity;

        FullBegin.Invoke(__instance, args);
        return false;
      }
      catch (Exception e)
      {
        Logger.Error("[HD] redirection Begin impossible : " + e.Message);
        return true;
      }
    }

    /// <summary>
    /// Une cible agrandie : la taille d'une page agrandie, ou celle d'une SALLE agrandie.
    ///
    /// **Les deux ne coincident pas toujours.** Avec WiderSet, la page fait 420 x 240,
    /// mais en mode Standard le jeu cree encore ses salles - avant-plan, tuiles, lumiere
    /// - en 320 x 240 : <see cref="Target_patch"/> les agrandit bien, et seule la taille
    /// de page etait reconnue ensuite. Rien n'etait alors agrandi en y dessinant, et leur
    /// recopie n'etait pas compensee : toute la salle sortait grossie deux fois, rognee a
    /// droite. Mesure en x2 : cible 840 x 480, avant-plan 640 x 480.
    ///
    /// Une cible qu'un autre mod declare fine au facteur du rendu en est une aussi : le
    /// niveau double du mod Zoom peint ses tuiles dans un canevas qu'il cree lui-meme a
    /// la bonne finesse.
    /// </summary>
    public static bool IsTripled(Texture2D texture)
    {
      if (!Live || texture is not RenderTarget2D)
      {
        return false;
      }

      return (texture.Width == TargetW && texture.Height == TargetH)
          || (texture.Width == 320 * Factor && texture.Height == 240 * Factor)
          || HdAtlas.ModFactor(texture) == Factor;
    }

    private static bool Target_patch(ref int width, ref int height)
    {
      // Une cible a la taille d'une salle grandit avec le reste. On accepte aussi le
      // 320x240 code en dur du jeu, que certains mods ne reecrivent pas.
      bool grow = Live
          && ((width == logicalW && height == logicalH) || (width == 320 && height == 240));

      if (grow)
      {
        width *= Factor;
        height *= Factor;
      }

      return true;
    }

    private static bool Canvas_patch(ref int width, ref int height)
    {
      return Target_patch(ref width, ref height);
    }

    /// <summary>Coupe la matrice le temps de l'etirement final vers la fenetre.</summary>
    public static void BeginBlit()
    {
      scaling = false;
      InPost = false;
    }

    /// <summary>
    /// Rend la matrice apres l'etirement final.
    ///
    /// **Elle doit revenir a VRAI, meme si la fenetre est encore liee, et c'est
    /// contre-intuitif.** J'ai essaye de la faire suivre la cible reellement liee : plus
    /// juste sur le papier, et tout ce que la scene dessine ensuite dans PostScreen -
    /// le mot FIGHT, le nom du niveau, les aides, le menu pause - est sorti trois fois
    /// trop petit et colle en haut a gauche.
    ///
    /// La raison : on divise Screen.Scale par le facteur pour que la cible agrandie
    /// remplisse la meme fenetre, et PostScreen se sert de cette meme echelle pour se
    /// dessiner. La matrice est ce qui rattrape cette division. La couper laisse ces
    /// dessins a 1,25 au lieu de 3,75.
    ///
    /// Ces elements ne passent jamais par la cible du jeu : la touche P ne les capture
    /// pas, il faut les regarder a l'ecran.
    /// </summary>
    public static void EndBlit()
    {
      scaling = true;
      InPost = true;
    }

    /// <summary>
    /// Vrai pendant PostScreen : entre l'etirement final et les panneaux lateraux.
    ///
    /// C'est la fenetre ou la scene dessine ce qui flotte au-dessus du jeu - FIGHT, le
    /// nom du niveau, les aides, le menu pause. Rien de tout cela ne passe par la cible
    /// du jeu, donc rien ne s'en voit dans une capture : pour l'observer il faut le
    /// mesurer au vol.
    ///
    /// <b>Elle se leve a EndBlit et se rabaisse des qu'une cible est liee</b>, et il faut
    /// bien les deux : la lever seule la laissait vraie pendant tout le dessin de l'image
    /// suivante - voir <see cref="Target_post"/>.
    /// </summary>
    public static bool InPost { get; private set; }

    /// <summary>
    /// Agrandit la cible du jeu. Appele une fois, quand la carte graphique existe.
    ///
    /// On ne passe pas par <c>Resize</c> : sa version d'origine ecrit deux fois dans le
    /// champ de largeur et n'assigne jamais la hauteur - un vrai bug du moteur, sans
    /// consequence tant que personne ne l'appelle. On pose donc le rectangle nous-memes
    /// et l'on redemande la cible.
    /// </summary>
    public static bool Apply(Screen screen)
    {
      if (Live || screen == null || screen.RenderTarget == null)
      {
        return Live;
      }

      try
      {
        // La finesse se fige ICI, et une seule fois.
        //
        // Elle sert a fabriquer les cibles et a decouper les sprites, et ces deux
        // operations ont lieu tout au long de la partie : la changer en cours de route
        // laisserait derriere elle des graphiques decoupes a l'ancienne mesure.
        Factor = Math.Clamp(TFModFortRiseUpscaleModule.Settings.Scale, 2, 8);
        Blowup = Matrix.CreateScale(Factor, Factor, 1f);

        // La taille logique reelle, telle que le jeu l'utilise a cet instant : 320x240
        // d'ordinaire, 420x240 quand WiderSet est installe.
        logicalW = screen.RenderTarget.Width;
        logicalH = screen.RenderTarget.Height;

        using var data = DynamicData.For(screen);

        // Les TROIS doivent bouger ensemble.
        //
        // Le rectangle sert a la cible et au dessin final, mais les champs prives
        // width/height servent a ScaledWidth et au cadrage plein ecran. N'en changer
        // qu'un donne un jeu dessine de travers - mesure au premier essai : une bande
        // haute de 300 pixels, soit exactement l'ancien 240 multiplie par l'echelle.
        // C'est la propriete publique Width, patchee, qui continue de dire 320 au reste
        // du monde.
        data.Set("screenRect", new Rectangle(0, 0, logicalW * Factor, logicalH * Factor));
        data.Set("width", logicalW * Factor);
        data.Set("height", logicalH * Factor);

        // **La geometrie de la fenetre se SAUVE avant, et se remet apres.** Le setter de
        // Scale relance le cadrage d'origine (HandleFullscreenViewport en plein ecran,
        // SetWindowSize en fenetre) : il recalcule le cadre, la zone d'affichage, les deux
        // panneaux lateraux et la matrice d'apres-ecran comme si personne d'autre n'y
        // avait touche. Or WiderSet, en mode Standard, les a regles lui-meme - panneaux
        // ramenes dans l'ecran de 420, matrice decalee des 50 unites de la bande. Mesure
        // du 2026-09-27 : sans cette sauvegarde, l'intro de manche tombait a 160 au lieu
        // de 210 et le panneau droit sortait de l'ecran.
        //
        // La fenetre ne change pas de taille : tout ce qui se mesure en pixels de fenetre
        // reste juste tel quel. Seule la matrice perd un facteur, parce que l'apres-ecran
        // la recoit precedee de l'agrandissement (Blowup x Matrix). Sans WiderSet, cela
        // redonne exactement ce que le setter aurait calcule.
        using var geometry = DynamicData.For(screen);
        Rectangle drawRect = screen.DrawRect;
        Matrix matrix = screen.Matrix;
        object viewport = geometry.Get("viewport");
        object leftPad = geometry.Get("leftPadDrawRect");
        object rightPad = geometry.Get("rightPadDrawRect");

        // L'echelle descend d'autant : la fenetre garde exactement la meme taille, la
        // cible qui la remplit est simplement plus fine.
        screen.Scale = Math.Max(screen.Scale / Factor, 0.05f);

        screen.DrawRect.X = drawRect.X;
        screen.DrawRect.Y = drawRect.Y;
        geometry.Set("viewport", viewport);
        geometry.Set("leftPadDrawRect", leftPad);
        geometry.Set("rightPadDrawRect", rightPad);
        screen.Matrix = Matrix.CreateScale(1f / Factor, 1f / Factor, 1f) * matrix;

        screen.Initialize();
        Live = true;

        Logger.Info($"[HD] rendu x{Factor}, planche x{HdAtlas.SheetFactor} : "
            + $"logique {logicalW}x{logicalH} -> cible {screen.RenderTarget.Width}x{screen.RenderTarget.Height}, "
            + $"echelle {screen.Scale:0.###}, Screen.Width rend {screen.Width}");

        return true;
      }
      catch (Exception e)
      {
        Logger.Error("[HD] agrandissement impossible : " + e);
        return false;
      }
    }
  }
}
