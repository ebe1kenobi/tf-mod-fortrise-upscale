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
    public static bool Scaling => scaling;

    /// <summary>Dimensions de la cible agrandie : une pleine page de jeu, en x3.</summary>
    public static int TargetW => logicalW * Factor;
    public static int TargetH => logicalH * Factor;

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
          harmony.Patch(init, prefix: new HarmonyMethod(typeof(HdRender), nameof(Frames_patch)));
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

    /// <summary>Suit la cible liee : on n'agrandit que la page principale.</summary>
    private static void Target_post(RenderTarget2D renderTarget)
    {
      if (!Live)
      {
        return;
      }

      Screen screen = Engine.Instance != null ? Engine.Instance.Screen : null;

      // On agrandit quand on peint dans la page principale OU dans une cible qu'on a
      // soi-meme triplee : les deux representent le niveau a l'echelle trois.
      bound = renderTarget;
      scaling = Wanted(renderTarget);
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
      if (done.TryGetValue(__instance, out _))
      {
        return;
      }

      // La table ne rattrape que la RE-initialisation d'un meme objet. Quand le jeu
      // fabrique un objet NEUF en recopiant les tailles d'un sprite deja traite - le cas
      // de SpritePart - il faut reconnaitre la valeur elle-meme. Les images d'archer de
      // TowerFall tiennent en une vingtaine de texels ; au-dela de trente-deux et
      // divisible par le facteur, la valeur porte deja l'agrandissement.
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

      done.Add(__instance, null);

      frameWidth *= a;
      frameHeight *= a;
      frameSep *= a;
    }

    /// <summary>Les planches de tuiles qui lisent la planche agrandie.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Tilemap, object>
        hdMaps = new System.Runtime.CompilerServices.ConditionalWeakTable<Tilemap, object>();

    /// <summary>Les tuiles aussi : leur decoupe suit la planche.</summary>
    private static void Tileset_patch(Tilemap __instance, Monocle.Texture tileset,
        ref int tileWidth, ref int tileHeight, ref int tileSep)
    {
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


    /// <summary>Combien de fois le centrage a ete vu, pour ne pas noyer le journal.</summary>
    private static int centred;

    /// <summary>Decoupes anormales, et sprites nes hors de la planche agrandie.</summary>
    private static int sliced, missed;

    /// <summary>
    /// Les graphiques dont on a deja triple les images.
    ///
    /// A references faibles : un sprite oublie par le jeu s'efface de lui-meme. Sans
    /// cela il faudrait savoir quand une manche se termine, et Monocle ne le dit pas -
    /// il n'appelle ni Removed ni ne vide la scene.
    /// </summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Image, object>
        done = new System.Runtime.CompilerServices.ConditionalWeakTable<Image, object>();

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
      // Seuls les graphiques qui LISENT la planche agrandie sont concernes : les autres
      // se sont centres sur des dimensions d'origine, et sont deja justes.
      if (__instance is not Image image || !HdAtlas.IsHd(image.Texture))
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
      if (Live && scaling)
      {
        transformMatrix = InPost
            ? Blowup * transformMatrix
            : transformMatrix * Blowup;
      }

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
      if (!Live || !scaling || FullBegin == null)
      {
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

    /// <summary>Une cible de la taille d'une page agrandie est une des notres.</summary>
    public static bool IsTripled(Texture2D texture)
    {
      return Live && texture is RenderTarget2D
          && texture.Width == TargetW && texture.Height == TargetH;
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

        // L'echelle descend d'autant : la fenetre garde exactement la meme taille, la
        // cible qui la remplit est simplement plus fine.
        screen.Scale = Math.Max(screen.Scale / Factor, 0.05f);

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
