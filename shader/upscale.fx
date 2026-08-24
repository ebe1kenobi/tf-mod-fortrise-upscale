// Upscale de TowerFall.
//
// Le jeu dessine 320x240 puis etire l'image d'un bloc, au plus proche : a six fois,
// chaque pixel devient un carre de six, et les diagonales deviennent des escaliers.
// Ce shader travaille sur ce dernier etirement, une fois par image, sur l'image
// composee - donc sur TOUT, decor, archers, interface, sans toucher a un seul asset.

sampler2D Source : register(s0);

float2 SourceSize;   // 320, 240
float2 DestSize;     // taille du rendu a l'ecran, en pixels

// Pixels d'ecran par texel source.
float2 Zoom()
{
    return max(DestSize / max(SourceSize, 1.0), 1.0);
}

// Position d'echantillonnage DANS le texel, pour un sampler lineaire.
//
// 0.5 partout au centre - donc la couleur exacte du texel, sans melange - et une
// rampe vers 0 ou 1 sur le dernier pixel d'ecran avant la frontiere. C'est le
// "sharp bilinear" : les aplats restent des aplats, seules les frontieres sont
// adoucies, et sur la largeur d'un pixel d'ecran seulement.
float2 SharpSample(float2 f)
{
    float2 zoom = Zoom();
    float2 region = 0.5 - 0.5 / zoom;
    float2 d = f - 0.5;

    return saturate((d - clamp(d, -region, region)) * zoom + 0.5);
}

// Marche nette entre deux couleurs voisines, large d'un pixel d'ecran.
float2 SharpStep(float2 v)
{
    float2 width = max(2.0 / Zoom(), 0.0001);

    return saturate((v - 0.5) / width + 0.5);
}

bool Same(float3 a, float3 b)
{
    return dot(abs(a - b), float3(1.0, 1.0, 1.0)) < 0.05;
}

// Scale2x : chaque texel devient quatre, et un coin n'est arrondi que si ses deux
// voisins sont de la meme couleur et que la diagonale opposee ne l'est pas. C'est
// ce qui distingue une vraie diagonale d'un motif volontaire, et c'est pourquoi les
// aplats du jeu ressortent intacts.
float4 Scale2xPS(float2 uv : TEXCOORD0) : COLOR0
{
    float2 texel = 1.0 / SourceSize;
    float2 pos = uv * SourceSize;
    float2 base = floor(pos);
    float2 f = pos - base;
    float2 center = (base + 0.5) * texel;

    float3 E = tex2D(Source, center).rgb;
    float3 B = tex2D(Source, center + float2(0.0, -texel.y)).rgb;
    float3 D = tex2D(Source, center + float2(-texel.x, 0.0)).rgb;
    float3 F = tex2D(Source, center + float2(texel.x, 0.0)).rgb;
    float3 H = tex2D(Source, center + float2(0.0, texel.y)).rgb;

    float3 E0 = E;
    float3 E1 = E;
    float3 E2 = E;
    float3 E3 = E;

    if (!Same(B, H) && !Same(D, F))
    {
        E0 = Same(D, B) ? D : E;
        E1 = Same(B, F) ? F : E;
        E2 = Same(D, H) ? D : E;
        E3 = Same(H, F) ? F : E;
    }

    // Coordonnee dans la grille deux fois plus fine, bornee a [0,1] : le quart
    // exterieur du texel reste plat, ce qui garde les frontieres entre texels aussi
    // nettes qu'avant. On ne lisse qu'a l'INTERIEUR d'un texel, la ou Scale2x a
    // invente de la matiere.
    float2 w = SharpStep(saturate(f * 2.0 - 0.5));

    float3 top = lerp(E0, E1, w.x);
    float3 bottom = lerp(E2, E3, w.x);

    return float4(lerp(top, bottom, w.y), 1.0);
}

// Sans invention : l'image d'origine, au pixel pres, avec les frontieres adoucies
// sur un pixel d'ecran. C'est le rendu a choisir quand on veut le jeu tel qu'il est
// dessine, sans les escaliers de l'etirement.
float4 SharpPS(float2 uv : TEXCOORD0) : COLOR0
{
    float2 pos = uv * SourceSize;
    float2 base = floor(pos);

    return float4(tex2D(Source, (base + SharpSample(pos - base)) / SourceSize).rgb, 1.0);
}

// ---------------------------------------------------------------------------
// xBR-lv2, d'apres le shader de Hyllian (licence MIT). Voir le README.
//
// Scale2x ne connait qu'une forme de coupe : quarante-cinq degres. Il est donc
// aveugle aux pentes douces - une diagonale de deux cases pour une, celle des ailes
// et des arcs - qui restent en escalier quoi qu'on fasse.
//
// xBR pese DEUX diagonales concurrentes sur un voisinage de cinq cases sur cinq et
// coupe selon celle qui prolonge une arete. C'est ce qui lui permet de redresser une
// pente 2:1, verifie sur banc : une droite nette la ou Scale2x laisse des marches.
//
// Trois choses le retiennent de tout arrondir, et ce sont elles qui manquaient a ma
// premiere reconstruction de memoire :
//   - la distance se mesure sur la LUMINANCE seule, pas sur les trois canaux ;
//   - un coin ne se coupe que si l'un de ses deux coins VOISINS y renonce (edri) ;
//   - la coupe a quarante-cinq degres passe par 1.5, donc n'entame que la pointe.
// ---------------------------------------------------------------------------

static const float3 LUMA = float3(0.2126, 0.7152, 0.0722);
static const float Y_WEIGHT = 48.0;
static const float EQ_THRESHOLD = 25.0;
static const float LV2_COEF = 2.0;

// Par composante : x bas-droite, y haut-droite, z haut-gauche, w bas-gauche.
static const float4 Ao = float4( 1.0, -1.0, -1.0,  1.0);
static const float4 Bo = float4( 1.0,  1.0, -1.0, -1.0);
static const float4 Co = float4( 1.5,  0.5, -0.5,  0.5);
static const float4 Ax = float4( 1.0, -1.0, -1.0,  1.0);
static const float4 Bx = float4( 0.5,  2.0, -0.5, -2.0);
static const float4 Cx = float4( 1.0,  1.0, -0.5,  0.0);
static const float4 Ay = float4( 1.0, -1.0, -1.0,  1.0);
static const float4 By = float4( 2.0,  0.5, -2.0, -0.5);
static const float4 Cy = float4( 2.0,  0.0, -1.0,  0.5);

// Masques 0/1 plutot que des bool4 : ce qui se multiplie se compile partout, et
// MojoShader traduit ce shader vers trois langages differents.
float4 Lt(float4 a, float4 b) { return 1.0 - step(b, a); }   // a <  b
float4 Le(float4 a, float4 b) { return step(a, b); }         // a <= b
float4 Ge(float4 a, float4 b) { return step(b, a); }         // a >= b
float4 Ne(float4 a, float4 b) { return 1.0 - step(abs(a - b), 0.0); }

float4 XbrPS(float2 uv : TEXCOORD0) : COLOR0
{
    float2 texel = 1.0 / SourceSize;
    float2 pos = uv * SourceSize;
    float2 base = floor(pos);
    float2 fp = pos - base;
    float2 c0 = (base + 0.5) * texel;

    #define T(dx, dy) tex2D(Source, c0 + float2(dx, dy) * texel).rgb

    float3 cA = T(-1,-1), cB = T( 0,-1), cC = T( 1,-1);
    float3 cD = T(-1, 0), cE = T( 0, 0), cF = T( 1, 0);
    float3 cG = T(-1, 1), cH = T( 0, 1), cI = T( 1, 1);
    float3 cA1 = T(-1,-2), cB1 = T( 0,-2), cC1 = T( 1,-2);
    float3 cA0 = T(-2,-1), cD0 = T(-2, 0), cG0 = T(-2, 1);
    float3 cC4 = T( 2,-1), cF4 = T( 2, 0), cI4 = T( 2, 1);
    float3 cG5 = T(-1, 2), cH5 = T( 0, 2), cI5 = T( 1, 2);

    #undef T
    #define L(c) (dot((c), LUMA) * Y_WEIGHT)

    // Les quatre rotations d'un coup : chaque composante est un quart de tour.
    float lE = L(cE);
    float4 e  = float4(lE, lE, lE, lE);
    float4 b  = float4(L(cB), L(cD), L(cH), L(cF));
    float4 d  = float4(L(cD), L(cH), L(cF), L(cB));
    float4 f  = float4(L(cF), L(cB), L(cD), L(cH));
    float4 h  = float4(L(cH), L(cF), L(cB), L(cD));
    float4 c  = float4(L(cC), L(cA), L(cG), L(cI));
    float4 g  = float4(L(cG), L(cI), L(cC), L(cA));
    float4 i  = float4(L(cI), L(cC), L(cA), L(cG));
    float4 f4 = float4(L(cF4), L(cB1), L(cD0), L(cH5));
    float4 i4 = float4(L(cI4), L(cC1), L(cA0), L(cG5));
    float4 h5 = float4(L(cH5), L(cF4), L(cB1), L(cD0));
    float4 i5 = float4(L(cI5), L(cC4), L(cA1), L(cG0));

    #undef L

    float4 wd1 = abs(e - c) + abs(e - g) + abs(i - h5) + abs(i - f4) + 4.0 * abs(h - f);
    float4 wd2 = abs(h - d) + abs(h - i5) + abs(f - i4) + abs(f - b) + 4.0 * abs(e - i);

    float4 lv0 = Ne(e, f) * Ne(e, h);

    float4 edri = Le(wd1, wd2) * lv0;
    float4 edr = Lt(wd1, wd2) * lv0;

    // LA garde contre la bouillie : sans elle, les quatre coins se coupent ensemble
    // et toute forme un peu texturee fond. yzwx et wxyz designent les deux coins
    // adjacents dans l'anneau des rotations.
    float4 nextI = edri.yzwx;
    float4 prevI = edri.wxyz;
    edr *= saturate((1.0 - nextI) + (1.0 - prevI));

    float4 eqC = Lt(abs(e - c), EQ_THRESHOLD);
    float4 eqG = Lt(abs(e - g), EQ_THRESHOLD);

    float4 edrL = Le(LV2_COEF * abs(f - g), abs(h - c)) * Ne(e, g) * Ne(d, g)
                * edr * (1.0 - nextI) * eqC;
    float4 edrU = Ge(abs(f - g), LV2_COEF * abs(h - c)) * Ne(e, c) * Ne(b, c)
                * edr * (1.0 - prevI) * eqG;

    // L'echelle reelle a l'ecran : la transition dure ainsi un pixel d'ecran, que le
    // jeu tourne en fenetre a trois fois ou en plein ecran a quatre et demi.
    float scale = max(DestSize.x / max(SourceSize.x, 1.0), 1.0);

    float delta = 1.0 / scale;
    float4 deltaL = float4(0.5, 1.0, 0.5, 1.0) / scale;
    float4 deltaU = deltaL.yxwz;

    float4 fx  = Ao * fp.y + Bo * fp.x;
    float4 fxl = Ax * fp.y + Bx * fp.x;
    float4 fxu = Ay * fp.y + By * fp.x;

    float4 f45 = saturate((fx  + delta  - Co) / (2.0 * delta))  * edr;
    float4 f30 = saturate((fxl + deltaL - Cx) / (2.0 * deltaL)) * edrL;
    float4 f60 = saturate((fxu + deltaU - Cy) / (2.0 * deltaU)) * edrU;

    float4 amount = max(max(f30, f60), f45);

    // Le coin se remplit du voisin le plus proche de E : celui qui prolonge la forme
    // au lieu d'y percer un trou.
    float4 px = Le(abs(e - f), abs(e - h));

    float3 res1 = cE;
    res1 = lerp(res1, lerp(cH, cF, px.x), amount.x);
    res1 = lerp(res1, lerp(cB, cD, px.z), amount.z);

    float3 res2 = cE;
    res2 = lerp(res2, lerp(cF, cB, px.y), amount.y);
    res2 = lerp(res2, lerp(cD, cH, px.w), amount.w);

    float d1 = dot(abs(cE - res1), float3(1.0, 1.0, 1.0));
    float d2 = dot(abs(cE - res2), float3(1.0, 1.0, 1.0));

    return float4(lerp(res1, res2, step(d1, d2)), 1.0);
}

technique Scale2x
{
    pass P0
    {
        PixelShader = compile ps_3_0 Scale2xPS();
    }
}

technique Xbr
{
    pass P0
    {
        PixelShader = compile ps_3_0 XbrPS();
    }
}

technique Sharp
{
    pass P0
    {
        PixelShader = compile ps_3_0 SharpPS();
    }
}
