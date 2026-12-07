// Particles of the tank effects (gun flashes, exhaust, dust, track spill, flipbook sprites), drawn by GunFlashPass:
// one procedural quad per particle, premultiplied alpha (emissive layers output alpha 0 = additive, smoke outputs its
// coverage), soft where it meets surfaces. Radiances are physical (nits) and go through the camera exposure.
//
// Resolution (GunFlashPass.halfResolution): the soft, big particles are drawn into a half-size target (colour +
// remaining transmittance in alpha) against a half-size depth that keeps the nearest and the farthest depth of each
// 2x2 block in a checkerboard; a depth-aware 4-tap upsample then puts them over the scene, so they stay off the tank's
// silhouette instead of being blurred over it. Small sharp ones (flash core, flame tongues, sparks, soil grains) are
// drawn afterwards at full resolution. _GF_Mode: 0 = everything, 1 = low-res kinds only, 2 = sharp kinds only.
//
// Sprite particles (type 10) read a flipbook (texture arrays A: r coverage / thickness, g temperature, b detail;
// B: rg normal) and are lit one of four ways (extra.x): 0 uniform, 1 sphere normal, 2 normal map, 3 "scatter":
// coverage as optical depth, a Henyey-Greenstein lobe toward the sun, two-octave self-shadowing, a backlit rim and
// self-occluded sky light - the usual way to make a lit card read as a volume of smoke. With the atlas's six-way light
// (D: lit from the right / above / the camera's side, E: from the left / below / behind, baked from the simulation's
// own optical depth) the self-shadow comes from those, mixed by the sun's direction on the card, instead of a sphere.
//
// Particle shadows (Fourier opacity map): the soft particles are drawn from the sun into a 256 x 256 orthographic map
// that keeps the optical depth along each sun ray as a Fourier series in depth (a0, a1, b1, a2, b2; two RGBA16F
// targets, added up). From it any point gets the transmittance toward the sun: the particles shade each other's
// sunlit side, and a full-screen pass darkens the scene (ground, tank) under them.
// Cloud lighting (GunFlashPass.cloudLighting, half resolution only): the soft smoke and dust puffs (types 5, 7, 8)
// also add their optical depth into a second half-size target. Its mips give the cloud as a whole; the composite
// takes a normal from the screen gradient of that blurred cover and shades the smoke by it - one lit side and one
// shaded side for the whole cloud, the puffs themselves lit almost flat (only the shared noise and the particle
// shadows). Overlapping puffs then read as one cloud rather than a heap of balls each with its own lit side.
// Heat haze: hot particles (exhaust near the outlet, flame, fireball) draw a screen offset into a quarter-size
// target; a full-screen pass then reads a copy of the scene through it.
// Shock waves (type 16, _GF_Mode 3 only): a supersonic shell's cone (apex, axis back along the flight, half-angle,
// length). Each pixel's ray is cut with the cone: the length of it inside (fading along the cone) is the extra light
// path through the compressed air; its screen gradient bends the scene (strongest at the cone's edges, as in a
// shadowgraph), and a faint dark line marks the edge.
// A blast wave (type 16 with extra.w = 1): a thin spherical shell (pos = centre, radius width x (1 + grow sqrt(age)),
// extra.x shell thickness, y bend (pixels), z glow) growing out from an explosion; the scene seen through its rim is
// pushed out and the shell's inside edge lightens (the compressed air).
Shader "Hidden/TankRig/Flash"
{
    HLSLINCLUDE
    #pragma target 4.5
    #pragma only_renderers d3d11 vulkan metal
    #include "Packages/com.unity.render-pipelines.high-definition/Runtime/RenderPipeline/RenderPass/CustomPass/CustomPassCommon.hlsl"
    #include "MBNoise.hlsl"

    struct GP
    {
        float3 pos; float type;
        float3 axis; float length;
        float width; float age01; float seed; float intensity;
        float3 vel; float life;
        float age; float delay; float grow; float drag;
        float4 extra;    // sprites: x lighting mode, y flipbook slice, z emission (nits at full temperature), w erosion (1 = alpha threshold over life)
        float4 extra2;   // sprites: x rotation (rad), y soft-depth distance (m), z near-camera fade distance (m), w -
    };
    StructuredBuffer<GP> _GF_Particles;
    float4 _GF_SunDir, _GF_SunLux, _GF_Ambient;
    float _GF_Mode;
    float _GF_ColumnClear;   // fire smoke over a fluid flame volume: its opacity where it is see-through (FireFX.columnClearOpacity)
    float _GF_RoleDebug;     // FireFX.debugRoleColours: fire smoke and soot drawn in a flat colour by what made it (frame.y: FireFX.SmokeRole)
    float3 GFRoleColour(float role)
    {
        int k = (int)(role + 0.5);
        return k == 1 ? float3(0.1, 0.3, 1.0)     // the column
             : k == 2 ? float3(0.0, 0.9, 0.9)     // the column pushed out of an opening
             : k == 3 ? float3(0.1, 0.9, 0.1)     // a jet's skirt
             : k == 4 ? float3(1.0, 0.1, 0.9)     // left where a flame lump died
             : k == 5 ? float3(1.0, 0.85, 0.0)    // a pop
             : k == 6 ? float3(1.0, 0.45, 0.0)    // the column going on from a fluid volume's smoke
             : k == 7 ? float3(1.0, 1.0, 1.0)     // a gun's bore
             : k == 8 ? float3(1.0, 0.0, 0.0)     // a flame lump's / tongue's own soot
             : float3(0.45, 0.28, 0.12);          // anything else
    }
    TEXTURE2D_X(_GF_HalfDepth);    // linear eye depth, half size, checkerboard nearest / farthest
    TEXTURE2D_X(_GF_Half);         // the low-res particles: premultiplied colour, transmittance in alpha
    TEXTURE2D_X(_GF_Dens);         // half size, mips: r optical depth of the smoke puffs, g of everything at half size
    float4 _GF_Defer;              // cloud lighting: x on, y slope gain, z strength, w mip level
    TEXTURE2D_ARRAY(_GF_AtlasA); SAMPLER(sampler_GF_AtlasA);
    TEXTURE2D_ARRAY(_GF_AtlasB); SAMPLER(sampler_GF_AtlasB);
    TEXTURE2D_ARRAY(_GF_AtlasC); SAMPLER(sampler_GF_AtlasC);   // motion to the next frame (rg, 0.5 = none)
    TEXTURE2D_ARRAY(_GF_AtlasD); TEXTURE2D_ARRAY(_GF_AtlasE);   // six-way light: right, above, front / left, below, behind
    float4 _GF_SixWay;                                         // x how much of it (0 = the sphere approximation)
    float _GF_Flow;                                            // its range (card uv); 0 = no motion texture: cross-fade
    float4 _GF_Grid[32];      // per slice: frames x, frames y, frame count, -
    float4 _GF_Light[32];     // per slice: normal softness (wrap), translucency, sphere power, max opacity
    float4 _GF_Scatter[32];   // per slice: HG g, sun self-shadow, rim strength, ambient self-shadow
    float4 _GF_Look[32];      // per slice: direction-ambient min, thin fade, rim opacity, temperature power
    float4 _GF_Edge[32];      // per slice: feathered outline - blur mip, amount, noise, mips more by the end of its life (FlashAtlas.edge)

    // ---- Fourier opacity map (particle shadows)
    TEXTURE2D(_GF_Fom0); TEXTURE2D(_GF_Fom1);
    float4 _GF_FomO;   // xyz origin (absolute world, the map's centre at its near plane), w 1 = on
    float4 _GF_FomR;   // xyz right axis, w width (m)
    float4 _GF_FomU;   // xyz up axis, w height (m)
    float4 _GF_FomF;   // xyz direction the sunlight travels, w depth (m)
    float4 _GF_FomK;   // x scene darkening (the sun's share of the light), y particle self-shadow, z bias toward the sun (m)

    float3 FomUVZ(float3 P)
    {
        float3 d = P - _GF_FomO.xyz;
        return float3(dot(d, _GF_FomR.xyz) / _GF_FomR.w + 0.5, dot(d, _GF_FomU.xyz) / _GF_FomU.w + 0.5, dot(d, _GF_FomF.xyz) / _GF_FomF.w);
    }
    // transmittance toward the sun at an absolute world position
    float FomT(float3 P)
    {
        if (_GF_FomO.w < 0.5) return 1.0;
        float3 q = FomUVZ(P - _GF_FomF.xyz * _GF_FomK.z);
        if (any(q.xy < 0.0) || any(q.xy > 1.0) || q.z <= 0.0) return 1.0;
        float2 uv = q.xy;
    #if UNITY_UV_STARTS_AT_TOP
        uv.y = 1.0 - uv.y;
    #endif
        float4 c0 = SAMPLE_TEXTURE2D_LOD(_GF_Fom0, s_linear_clamp_sampler, uv, 0);
        float c1 = SAMPLE_TEXTURE2D_LOD(_GF_Fom1, s_linear_clamp_sampler, uv, 0).x;
        float z = saturate(q.z);
        float tau = c0.x * 0.5 * z
                  + (c0.y * sin(TWO_PI * z) + c0.z * (1.0 - cos(TWO_PI * z))) / TWO_PI
                  + (c0.w * sin(2.0 * TWO_PI * z) + c1 * (1.0 - cos(2.0 * TWO_PI * z))) / (2.0 * TWO_PI);
        tau = clamp(tau, 0.0, c0.x * 0.5);   // never more than everything along the ray (the series rings)
        return exp(-tau);
    }
    // the sun term of a particle: lit through the ones between it and the sun
    float FomSelf(float3 P) { return lerp(1.0, FomT(P), _GF_FomK.y); }

    // ---- soft smoke and dust: one cloud, not a heap of balls
    // A normal from noise fixed in the world (the same field for every puff, drifting slowly) mixed with the puff's own
    // roundness: overlapping puffs share their lumps instead of each having its own lit side, dark side and outline.
    // (The shading of the cloud as a whole comes from the particle shadows, FomSelf.)
    float3 CloudNormal(float3 wp, float3 roundN, float scale)
    {
        float3 q = wp * scale + float3(0.0, -_TimeParameters.x * 0.12, _TimeParameters.x * 0.05);
        const float e = 0.3;
        float n0 = MBNoise(q);
        float3 g = float3(MBNoise(q + float3(e, 0, 0)), MBNoise(q + float3(0, e, 0)), MBNoise(q + float3(0, 0, e))) - n0;
        // (the puff's roundness stays with the cloud lighting on too: a small lone puff is finer than the blurred cover the
        // cloud lighting sees, and lit flat it turned into a bright disc)
        return normalize(roundN * 0.6 - g / e * 0.5 + float3(0.0, 0.15, 0.0));   // (more of the field: cauliflower lumps; less: a lone puff lit flat, a bright disc)
    }
    // Dissolving: a uniform fade leaves the same outline going see-through to the end (a ghost). Real smoke and dust go
    // in patches and from the thin parts first. How far it has gone is pushed earlier or later by noise - patches of
    // ~3 m fixed in the world (neighbouring puffs go together) and wisps in the puff's own frame (lp: they scale with
    // it, so a small puff frays into small bits) - and the thin parts go first over a wide, soft range. (A hard
    // threshold on the density was tried first: it gave each round puff a sharp outline and kept its core opaque,
    // so the puffs read as distinct balls - the opposite of the aim.)
    // d: density there (0..1); e: how far it has gone (0 whole .. 1 gone); returns the coverage factor.
    float Dissolve(float d, float e, float3 wp, float seed, float3 lp)
    {
        float n = MBFbm(wp * 0.35 + float3(seed * 0.13, -_TimeParameters.x * 0.15, 0.0));
        float m = MBFbm(lp);
        float el = saturate(e + ((n - 0.5) * 0.7 + (m - 0.5) * 0.9) * 4.0 * e * (1.0 - e));
        // (gentler than at first: a thin cloud - the gun's - lost its thin parts so early it was gone halfway through)
        float thin = lerp(1.0, smoothstep(el * 0.45 - 0.25, el * 0.45 + 0.25, d), saturate(el * 3.0));
        return (1.0 - pow(el, 1.6)) * thin;
    }

    // ---- heat haze
    TEXTURE2D_X(_GF_Haze);       // quarter size: rg screen offset (uv), b weight
    TEXTURE2D_X(_GF_SceneCopy);  // the scene before the haze
    float _GF_HazeK;             // strength
    TEXTURE2D_X(_GF_Shock);      // full size: rg screen offset (pixels), b edge darkening (- = lightening), a weight
    float _GF_ShockK;            // strength

    struct V2F
    {
        float4 positionCS : SV_POSITION;
        float2 uv : TEXCOORD0;
        nointerpolation float4 info : TEXCOORD1;   // type, age01, seed, intensity
        nointerpolation float4 info2 : TEXCOORD3;  // axis (exhaust: x = soot; dust, grains, sprites: albedo)
        float viewDepth : TEXCOORD2;
        nointerpolation float4 extra : TEXCOORD4;
        nointerpolation float4 extra2 : TEXCOORD5;
        nointerpolation float4 frame : TEXCOORD6;  // frame A, frame B, blend, flip bits
        float3 wpos : TEXCOORD7;                   // absolute world position of the fragment
        nointerpolation float2 rot : TEXCOORD8;    // the card's rotation (cos, sin): turns its normals with it
        nointerpolation float elev : TEXCOORD9;    // oriented sprites: their direction's elevation (rad)
    };

    float3 GFBlackbody(float h)
    {
        const float3 c0 = float3(1.0, 0.10, 0.0), c1 = float3(1.0, 0.30, 0.02), c2 = float3(1.0, 0.52, 0.08);
        const float3 c3 = float3(1.0, 0.74, 0.25), c4 = float3(1.0, 0.92, 0.70);
        h = saturate(h) * 4.0;
        if (h < 1.0) return lerp(c0, c1, h);
        if (h < 2.0) return lerp(c1, c2, h - 1.0);
        if (h < 3.0) return lerp(c2, c3, h - 2.0);
        return lerp(c3, c4, h - 3.0);
    }

    // sharp kinds stay at full resolution: flash core, flame tongues, disc, sparks, soil grains, mud streaks
    bool IsSharp(int t) { return t <= 3 || t == 6 || t == 9 || t == 11 || t >= 13; }

    V2F VertP(uint vid : SV_VertexID)
    {
        static const float2 cs[6] = { float2(-1, -1), float2(1, -1), float2(-1, 1), float2(-1, 1), float2(1, -1), float2(1, 1) };
        GP p = _GF_Particles[vid / 6];
        float2 c = cs[vid % 6];
        int t = (int)(p.type + 0.5);
        V2F o = (V2F)0;
        int mode = (int)(_GF_Mode + 0.5);
        if ((mode == 1 && IsSharp(t)) || (mode == 2 && !IsSharp(t))) { o.positionCS = float4(0, 0, -2, 1); return o; }   // not in this pass: off screen
        if ((t == 16) != (mode == 3)) { o.positionCS = float4(0, 0, -2, 1); return o; }                                 // shock cones: their own pass only
        float size = p.width * (1.0 + p.grow * ((t == 8 && p.extra.y > 0.5) ? sqrt(p.age01) : p.age01));   // billowing dust: fast, then slow
        float3 camAbs = GetAbsolutePositionWS(float3(0, 0, 0));
        float3 P;
        // baked cards: 0 alone, 1 side-on with a top-down partner, 2 that partner, 3 the end-on partner (seen along the
        // card's direction), 4 side-on with both partners, 5 a top-down partner drawn facing the camera (a cloud in the air:
        // laid flat, seen from the side it drew its edge as a ruler line across the view), 6 side-on along a jet's axis in the
        // world (a beam billboard, with both partners like 4)
        int role = t == 10 ? (int)(p.extra.x * 0.1 + 0.05) : 0;
        float viewW = 1.0;
        float iMul = 1.0;   // tracers: dimmed when widened to a minimum on screen (the same light over more pixels)
        float trLw = 0.0;   // tracers: the streak's length on screen, in its half-widths
        float shR = 0.0;    // blast wave: its radius now
        if (t == 16 && p.extra.w > 0.5)
        {
            // a blast wave: a camera-facing square round the sphere (or, with the camera inside or near it, one filling the
            // view just in front of the camera); the shell is worked out per pixel
            shR = p.width * (1.0 + p.grow * sqrt(p.age01));
            float hs = shR + 3.0 * p.extra.x;
            float dist = length(p.pos - camAbs);
            if (dist < hs * 1.3)
                P = camAbs - UNITY_MATRIX_V[2].xyz * 1.0 + (UNITY_MATRIX_V[0].xyz * c.x + UNITY_MATRIX_V[1].xyz * c.y) * 16.0;
            else
                P = p.pos + (UNITY_MATRIX_V[0].xyz * c.x + UNITY_MATRIX_V[1].xyz * c.y) * hs * dist / (dist - hs);
            o.uv = c;
        }
        else if (t == 16)
        {
            // a shock cone: a camera-facing square round it, big enough for its outline seen from anywhere (the cone is
            // worked out per pixel); grown for perspective when it is near
            float Lc = p.length, R = Lc * p.width;
            float3 mid = p.pos + p.axis * (Lc * 0.5);
            float hs = Lc * 0.5 + R;
            float dist = length(mid - camAbs);
            hs *= dist / max(dist - hs, dist * 0.25);
            P = mid + (UNITY_MATRIX_V[0].xyz * c.x + UNITY_MATRIX_V[1].xyz * c.y) * hs;
            o.uv = c;
        }
        else if (t == 1 || t == 2 || t == 6 || t == 11 || t >= 12)
        {
            // streak from its root along the axis, turned to face the camera around that axis
            float3 toCam = normalize(camAbs - p.pos);
            float3 side = cross(p.axis, toCam);
            side = length(side) > 1e-4 ? normalize(side) : UNITY_MATRIX_V[0].xyz;
            float len = t == 6 ? max(length(p.vel) * (p.extra.z > 0.0 ? p.extra.z : 0.004), 0.03)   // sparks: a short streak (longer reads as a tracer; hot bits: speed x their shutter)
                      : t == 11 ? max(length(p.vel) * p.extra.w, size * 2.0)          // mud: stretched by its speed (axis back along it)
                      : t == 12 ? max(length(p.vel) * p.extra.w, size * 5.0)          // jet smoke: the same, never shorter than a short streak
                      : p.length;
            if (t == 13 || t == 14 || t == 18 || (t == 6 && p.extra.x > 0.0))
            {
                // a tracer (or a shell's smear, or an impact's hot bit) far off is thinner than a pixel: keep it 1.5 pixels wide and spread its
                // light (or its cover) over them
                float dist = max(length(camAbs - (p.pos + p.axis * len * 0.5)), 0.1);
                float minW = dist * (t == 6 ? 0.9 : 1.5) / max(abs(UNITY_MATRIX_P[1][1]) * _ScreenSize.y * 0.5, 1.0);   // (hot bits: thinner - a fine spark, not a tracer)
                if (size < minW) { iMul = size / minW; size = minW; }
                if (t == 13) size *= 3.0;   // the quad holds the glow round the core too
            }
            P = p.pos + p.axis * ((c.y * 0.5 + 0.5) * len) + side * (c.x * size);
            if (t == 12 || t == 17)
            {
                // the bore's smoke (and a fire's flame tongue): laid out on the screen instead - along the streak as the screen shows it, never shorter
                // than it is wide. Turned round its own axis, a streak seen end-on (looking down the jet) collapsed to a
                // sliver and the jet fell apart into lines; this way it shortens into a round puff, as a real jet does
                float3 vx = UNITY_MATRIX_V[0].xyz, vy = UNITY_MATRIX_V[1].xyz;
                float2 a2 = float2(dot(p.axis, vx), dot(p.axis, vy));
                float sl = length(a2);
                float2 d2 = sl > 1e-3 ? a2 / sl : float2(0, 1);
                float3 along = vx * d2.x + vy * d2.y, across = vx * -d2.y + vy * d2.x;
                float halfLen = max(len * sl * 0.5, size * 1.1);
                P = p.pos + p.axis * (len * 0.5) + along * (c.y * halfLen) + across * (c.x * size);
            }
            o.uv = float2(c.x, c.y * 0.5 + 0.5);   // x across (-1..1), y along (0 root .. 1 tip)
            if (t == 13 || t == 18)
            {
                // a tracer (and a smoke trail's segment): laid out on the screen - a capsule along the streak as the screen shows it, as wide on screen
                // all along, with round ends. Turned round its own axis, a streak flying almost straight away (seen through
                // a sight) showed as a short, wide slab with square ends; this way it shortens into a round point of light
                float3 vx = UNITY_MATRIX_V[0].xyz, vy = UNITY_MATRIX_V[1].xyz, fz = -UNITY_MATRIX_V[2].xyz;
                float3 a0 = p.pos - camAbs, a1 = a0 + p.axis * len;
                float z0 = dot(a0, fz), z1 = dot(a1, fz);
                const float zn = 0.05;   // (a part behind the camera is cut off)
                if (z0 < zn && z1 > zn) a0 = lerp(a0, a1, (zn - z0) / (z1 - z0));
                else if (z1 < zn && z0 > zn) a1 = lerp(a1, a0, (zn - z1) / (z0 - z1));
                z0 = max(dot(a0, fz), zn); z1 = max(dot(a1, fz), zn);
                float2 s0 = float2(dot(a0, vx), dot(a0, vy)) / z0, s1 = float2(dot(a1, vx), dot(a1, vy)) / z1;
                float wa = size / max(length(camAbs - (p.pos + p.axis * len * 0.5)), 0.1);   // half-width on screen (tangent units)
                float2 d = s1 - s0;
                float L = length(d);
                float2 d2 = L > 1e-7 ? d / L : float2(0, 1), n2 = float2(-d2.y, d2.x);
                bool headEnd = c.y > 0.0;
                float2 sv = (headEnd ? s1 : s0) + n2 * (c.x * wa) + d2 * (c.y * wa);   // (one half-width past each end)
                P = camAbs + (vx * sv.x + vy * sv.y + fz) * (headEnd ? z1 : z0);
                trLw = L / wa;
                o.uv = float2(c.x, headEnd ? trLw + 1.0 : -1.0);   // x across (-1..1), y along in half-widths (0 tail .. trLw head)
            }
        }
        else
        {
            // billboard, turned by the particle's seed (sprites: plus their own rotation) so repeats do not repeat
            float a = t == 10 ? p.extra2.x : p.seed * 2.39996;   // sprites: the emitter's angle only (baked cards stand upright, ground down)
            float asp = t == 10 ? _GF_Grid[(int)(p.extra.y + 0.5)].w : 0.0;   // sprites: the flipbook's height / width (0 = square)
            float2 cc = float2(c.x, c.y * (asp > 0.0 ? asp : 1.0));
            // baked cards with a top-down partner (extra.x 1x: side-on, 2x: from above): cross-faded by how steeply the
            // camera looks down at the card; the one not seen collapses (no fill)
            if (role > 0)
            {
                float3 toCamN = normalize(camAbs - p.pos);
                float sv = abs(toCamN.y);
                float wTop = smoothstep(0.36, 0.72, sv);   // about 21 .. 46 degrees down
                // looked at along the card's direction (from behind or in front of the gun): the side-on picture would show
                // the cloud's long side - the end-on bake takes over, cross-faded about 35 .. 20 degrees off the axis
                float wEnd = 0.0;
                if (role == 3 || role == 4 || role == 6)
                {
                    float yawE = abs(p.extra2.w) - 10.0, elE = p.delay;
                    float3 dirE = float3(cos(yawE) * cos(elE), sin(elE), sin(yawE) * cos(elE));
                    // a jet's beam card (6) and its end-on partner (3, drag < 0) hold out much closer to the axis (the beam
                    // foreshortens as the jet does; the end-on picture, upright half-way along, floated off the muzzle seen
                    // 20-35 degrees off it), about 20 .. 8 degrees, by the camera's own direction (both cards the same)
                    bool beamPair = role == 6 || (role == 3 && p.drag < 0.0);
                    wEnd = beamPair ? smoothstep(0.94, 0.99, abs(dot(UNITY_MATRIX_V[2].xyz, dirE)))
                                    : smoothstep(0.80, 0.94, abs(dot(toCamN, dirE)));
                }
                viewW = role == 2 || role == 5 ? wTop : role == 3 ? (1.0 - wTop) * wEnd : role == 4 || role == 6 ? (1.0 - wTop) * (1.0 - wEnd) : 1.0 - wTop;
            }
            if (role == 2)
            {
                // from above: a flat card on the ground's plane, down the bore (shorter for a raised gun) and across
                float yaw2 = abs(p.extra2.w) - 10.0;
                float3 fl = float3(cos(yaw2), 0, sin(yaw2)), sd = float3(-sin(yaw2), 0, cos(yaw2));
                float2 c2 = float2(c.x * max(cos(p.delay), 0.3), c.y * (asp > 0.0 ? asp : 1.0) * (p.drag > 0.0 ? p.drag : 1.0));   // (drag > 0: narrower across, as its side-on partner)
                P = p.pos + (fl * c2.x + sd * c2.y) * size * step(0.002, viewW);
                o.uv = c;
                float ra = atan2(dot(fl, UNITY_MATRIX_V[1].xyz), dot(fl, UNITY_MATRIX_V[0].xyz));
                o.rot = float2(cos(ra), sin(ra));
            }
            else if (role == 6)
            {
                // a jet's side-on card laid along its axis in the world, turned about it to face the camera (a beam
                // billboard): it foreshortens as the jet does and stays on its source seen from any side (a screen-facing
                // card narrowed by a guess slid off the muzzle and swelled and shrank as the camera went round); its
                // across axis is kept up (the smoke above the flame). pos: on the jet's axis; extra2.x: how far the card's
                // centre is above the axis (along the across axis as it turns - so the jet's root stays on its source)
                float yaw = abs(p.extra2.w) - 10.0, el = p.delay;
                float3 dir = float3(cos(yaw) * cos(el), sin(el), sin(yaw) * cos(el));
                float3 across = cross(dir, normalize(camAbs - p.pos));
                float la = length(across);
                across = la > 1e-4 ? across / la : float3(0, 1, 0);
                if (across.y < 0.0) across = -across;
                // (drag > 0: scaled across less than along - a jet made longer keeps a narrow core)
                float yK = p.drag > 0.0 ? p.drag : 1.0;
                float yRel = p.extra2.x + cc.y * yK * size;   // (this corner's height above the axis)
                P = p.pos + (dir * cc.x * size + across * yRel) * step(0.002, viewW);
                // bent by the wind about the axis: the jet's root stays put, the smoke above goes with it (linear across
                // the card, so the corners below the axis go a little the other way - the card is empty there)
                P += p.vel * (yRel / max(p.extra2.x + yK * size * (asp > 0.0 ? asp : 1.0), 1e-3));
                o.uv = c;
                o.rot = float2(1, 0);   // (the fragment rebuilds the card's axes)
            }
            else
            {
            // oriented sprites (a card baked side-on along a direction, extra2.w = +-(10 + yaw), elevation in 'delay'):
            // seen down that direction the card narrows towards square (+ only; - keeps its width: round things like the
            // ground dust); a raised direction tilts the card the way it runs on screen (not when seen along it)
            if (t == 10 && abs(p.extra2.w) > 1.0 && role != 3)   // (the end-on card: a plain upright billboard)
            {
                float yaw = abs(p.extra2.w) - 10.0, el = p.delay;
                float3 dir = float3(cos(yaw) * cos(el), sin(el), sin(yaw) * cos(el));
                float sinA = length(cross(dir, normalize(camAbs - p.pos)));
                // (- cards narrow too once their direction is raised: seen along a gun pointing up, a cloud baked lying
                //  along the ground would otherwise read as a flat band in the sky)
                float nw = p.extra2.w > 0.0 ? 1.0 : saturate(el / 0.6);
                if (asp > 0.0) cc.x *= lerp(1.0, lerp(asp, 1.0, sinA), nw);
                // the tilt the raise adds on screen: the raised direction's screen angle less the level one's (a level
                // direction seen from above runs up the screen too - that is no reason to tilt)
                float3 flat = float3(cos(yaw), 0, sin(yaw));
                float px = dot(dir, UNITY_MATRIX_V[0].xyz), py = dot(dir, UNITY_MATRIX_V[1].xyz);
                float fx = dot(flat, UNITY_MATRIX_V[0].xyz), fy = dot(flat, UNITY_MATRIX_V[1].xyz);
                float lp = max(length(float2(px, py)), 1e-4);
                float tilt = (atan2(py, abs(px)) - atan2(fy, max(abs(fx), 1e-4))) * smoothstep(0.15, 0.45, abs(px) / lp);
                a += px < 0.0 ? -tilt : tilt;   // mirrored cards turn the other way
            }
            float2 r = float2(cc.x * cos(a) - cc.y * sin(a), cc.x * sin(a) + cc.y * cos(a));
            P = p.pos + (UNITY_MATRIX_V[0].xyz * r.x + UNITY_MATRIX_V[1].xyz * r.y) * size * step(0.002, viewW);
            o.uv = c;
            o.rot = float2(cos(a), sin(a));
            }
        }
        // baked clouds: bent by the wind (vel = how far it has carried the top; the foot stays) - flat cards from above
        // move by half of it with their side-on partner's middle
        if (t == 10 && role != 6) P += p.vel * ((role == 2 || role == 5) ? 0.5 : saturate(c.y * 0.5 + 0.5));
        float3 rws = GetCameraRelativePositionWS(P);
        o.positionCS = TransformWorldToHClip(rws);
        o.viewDepth = -TransformWorldToView(rws).z;
        o.wpos = P;
        o.info = float4(t, p.age01, p.seed, p.intensity * viewW * iMul);
        o.info2 = float4(p.axis, 0);
        if (t == 10 && p.life < -5.0) o.info2.w = p.life;   // (a jet's card: where its source is across the card, -10 + q.x - nothing drawn behind it)
        o.extra = p.extra;
        if (t == 13 || t == 18) o.extra.w = trLw;
        o.extra2 = p.extra2;
        if (t == 16) o.extra2.xyz = p.pos;   // shock cone: its apex (blast wave: its centre)
        if (t == 16 && p.extra.w > 0.5) { o.info2.w = 1.0; o.extra.w = shR; }
        if (t == 8 && p.extra.y > 0.5) o.extra2.xyz = p.pos - p.extra2.xyz;   // blast dust: how far the puff has moved (extra2 = where it started)
        o.elev = (t == 10 && abs(p.extra2.w) > 1.0) ? p.delay : 0.0;
        if (t == 8 && p.extra.y > 1.5 && p.drag > 0.0) { o.info2.w = p.length; o.elev = p.drag; }
        if ((t == 8 && p.extra.y > 1.5) || t == 4 || t == 17) o.frame.y = p.delay;   // (FireFX's: what made it, for its debug colours - FireFX keeps its own delay)
        if (t == 8 && p.extra.y > 1.5) o.frame.x = size;   // fire smoke: its radius now (the soft fade where it meets the scene goes with it)   // fire smoke over a fluid flame volume: see-through until it has gone info2.w m, filling in over elev
        if (t == 10)
        {
            int slice = (int)(p.extra.y + 0.5);
            float4 g = _GF_Grid[slice];
            float frames = max(g.z, 1.0);
            // the source sets the frame (life curve, random start); below 0 a looping flipbook: -(1 + frame), the last frame runs into the first
            bool loop = p.length < 0.0;
            float f = loop ? fmod(-p.length - 1.0, frames) : clamp(p.length, 0.0, frames - 1.0);
            float fa = floor(f);
            float flip = (float)(uint)(frac(p.seed * 7.31) * 4.0);   // random mirroring in x / y (bits)
            if (role == 2) flip = (float)((uint)flip & 2u);   // flat from above: mirrored across the bore at random, never along it
            else if (role == 3) flip = (float)((uint)flip & 1u);   // end-on: left / right at random, never upside down
            else if (abs(p.extra2.w) > 1.0)
            {
                // oriented: never upside down; mirrored when its direction points left on screen - not at once: around
                // looking along it the two ways cross-fade (w = how much of the unmirrored one), stored as -(1 + w)
                float yaw = abs(p.extra2.w) - 10.0, el = p.delay;
                float3 dir3 = float3(cos(yaw) * cos(el), sin(el), sin(yaw) * cos(el));
                float px = dot(dir3, UNITY_MATRIX_V[0].xyz), py = dot(dir3, UNITY_MATRIX_V[1].xyz);
                float d = px / max(length(float2(px, py)), 1e-4);
                flip = -(1.0 + smoothstep(-0.35, 0.35, d));
            }
            if (role == 6) flip = 0.0;   // (laid along its axis: never mirrored)
            o.frame = float4(fa, loop ? fmod(fa + 1.0, frames) : min(fa + 1.0, frames - 1.0), f - fa, flip);
        }
        return o;
    }

    float2 FrameUV(float2 uv01, float frame, int slice)
    {
        float4 g = _GF_Grid[slice];
        float fx = max(g.x, 1.0), fy = max(g.y, 1.0);
        float2 cell = float2(fmod(frame, fx), floor(frame / fx));
        return (cell + uv01) / float2(fx, fy);
    }

    // the flipbook at a card position, flow-blended: frame A slid forward along its motion, frame B slid back,
    // so the gas moves between them (uvA / uvB: where the two frames were read)
    float4 SpriteA(float2 uv01, float4 frame, int slice, out float2 uvA, out float2 uvB)
    {
        float2 mo = 0;
        if (_GF_Flow > 0.0) mo = (SAMPLE_TEXTURE2D_ARRAY(_GF_AtlasC, sampler_GF_AtlasC, FrameUV(uv01, frame.x, slice), slice).rg * 2.0 - 1.0) * _GF_Flow;
        uvA = clamp(uv01 - mo * frame.z, 0.001, 0.999); uvB = clamp(uv01 + mo * (1.0 - frame.z), 0.001, 0.999);
        float4 A0 = SAMPLE_TEXTURE2D_ARRAY(_GF_AtlasA, sampler_GF_AtlasA, FrameUV(uvA, frame.x, slice), slice);
        float4 A1 = SAMPLE_TEXTURE2D_ARRAY(_GF_AtlasA, sampler_GF_AtlasA, FrameUV(uvB, frame.y, slice), slice);
        return lerp(A0, A1, frame.z);
    }

    // the flipbook's coverage blurred: a mip of the two frames read
    float BlurA(float2 uvA, float2 uvB, float4 frame, int slice, float lod)
    {
        float b0 = SAMPLE_TEXTURE2D_ARRAY_LOD(_GF_AtlasA, sampler_GF_AtlasA, FrameUV(uvA, frame.x, slice), slice, lod).r;
        float b1 = SAMPLE_TEXTURE2D_ARRAY_LOD(_GF_AtlasA, sampler_GF_AtlasA, FrameUV(uvB, frame.y, slice), slice, lod).r;
        return lerp(b0, b1, frame.z);
    }

    // a near and a wider blur of the cloud, as one haze
    float BlurHaze(float2 uvA, float2 uvB, float4 frame, int slice, float lod)
    {
        return max(BlurA(uvA, uvB, frame, slice, lod), 0.75 * BlurA(uvA, uvB, frame, slice, lod + 1.5));
    }

    // ---- flipbook sprite, lit
    float4 ShadeSprite(V2F i, float sceneZ)
    {
        int slice = (int)(i.extra.y + 0.5);
        int lmode = (int)(fmod(i.extra.x, 10.0) + 0.5);   // (tens: side-on / top-down partner)
        float2 q = i.uv;                                   // -1..1 across the card (already rotated with it)
        // oriented cards (frame.w < 0) cross-fade between their two mirror images; others use their flip bits
        bool oriented = i.frame.w < -0.5;
        float wKeep = oriented ? saturate(-i.frame.w - 1.0) : 1.0;
        uint flip = oriented ? (wKeep < 0.5 ? 1u : 0u) : (uint)(i.frame.w + 0.5);
        float2 uv01 = q * 0.5 + 0.5;
        if (!oriented && (flip & 1u)) uv01.x = 1.0 - uv01.x;
        if (!oriented && (flip & 2u)) uv01.y = 1.0 - uv01.y;
        float2 uvA, uvB;
        float4 A = SpriteA(uv01, i.frame, slice, uvA, uvB);
        float4 Ed = _GF_Edge[slice];
        // as it goes the blur widens (Ed.w more mips by the end) and reaches further in: the cloud ends as a shapeless haze
        float ageK = smoothstep(0.1, 0.75, i.info.y);
        float hLod = Ed.x + Ed.w * ageK;
        float haze = Ed.y > 0.0 ? BlurHaze(uvA, uvB, i.frame, slice, hLod) : 0.0;
        if (oriented)
        {
            float2 uvAm, uvBm;
            float4 Am = SpriteA(float2(1.0 - uv01.x, uv01.y), i.frame, slice, uvAm, uvBm);
            A = lerp(Am, A, wKeep);
            if (Ed.y > 0.0) haze = lerp(BlurHaze(uvAm, uvBm, i.frame, slice, hLod), haze, wKeep);
            if (wKeep < 0.5) { uvA = uvAm; uvB = uvBm; }   // the normal map follows the one that dominates
        }
        // a jet's card (its source given, info2.w = -10 + q.x there): nothing behind the source - the baked gas round the
        // inlet (a little behind the muzzle in the bake) showed round the end of the barrel, the flame sunk into it
        if (i.info2.w < -5.0) A.r *= smoothstep(i.info2.w + 10.0, i.info2.w + 10.0 + 0.004, q.x);
        // feathered outline (HE / HEAT dust and smoke): the baked cloud ends in a sharp, lumpy outline; real dust thins out
        // into the air. The blurred cloud is laid round it - a haze reaching past the outline and filling the notches
        // between its lumps - broken up by noise fixed in the air, so the outline wanders and frays instead of being
        // traced by an even glow. Inside, where the sharp cloud is thicker, it stays as baked. (fringe: how much of the
        // coverage here is haze - lit as thin gas)
        float fringe = 0.0;
        if (Ed.y > 0.0)
        {
            float hn = MBFbm(i.wpos * 0.45 + float3(i.info.z * 0.17, -_TimeParameters.x * 0.12, 0.0));
            haze *= saturate(1.0 + (hn - 0.5) * 2.0 * Ed.z * (1.0 + 0.5 * ageK));
            haze = saturate(haze * (1.0 + 0.6 * ageK));   // (the wider blur spreads the same dust thinner: kept about as dense, it hazes instead of going early)
            // thin and middling parts take the haze, the thick core keeps its baked detail - less of it as it goes
            float aF = lerp(A.r, haze, saturate(Ed.y) * (1.0 - smoothstep(0.2, lerp(0.9, 2.2, ageK), A.r)));
            aF = max(aF, A.r * smoothstep(0.6, 0.9, A.r) * (1.0 - ageK));
            fringe = saturate((aF - A.r) / max(aF, 1e-3));
            A.r = aF;
        }
        float4 L = _GF_Light[slice], S = _GF_Scatter[slice], K = _GF_Look[slice];
        float opacity = i.info.w;
        // coverage: dissolving as the card goes (age01 = how far: the thin parts first, in patches), or the old alpha
        // threshold driven by the opacity (extra.w = 1)
        float a = i.extra.w > 0.5 ? saturate(A.r - (1.0 - opacity)) : A.r * opacity * Dissolve(A.r, i.info.y, i.wpos, i.info.z, i.wpos * 0.5 + float3(0.0, -_TimeParameters.x * 0.2, i.info.z));   // (a big card: patches, not grain)
        // a card baked against the ground (flat-bottomed where the gas met it), raised into the air: no hard bottom edge
        int roleS = (int)(i.extra.x * 0.1 + 0.05);   // 0 alone, 1 side (+ top), 2 top, 3 end-on, 4 side (+ top, + end-on), 5 top facing the camera
        if (i.extra2.w < 0.0 && roleS != 2) a *= lerp(1.0, smoothstep(-1.0, -0.3, q.y), saturate(i.elev / 0.35));   // (- cards: the cloud)
        // the same edge on the ground, looked down on: low, the ground hides it; from higher up it would draw a ruler line
        if (i.extra2.w < 0.0 && (roleS == 1 || roleS == 3 || roleS == 4))
        {
            float sv = abs(normalize(GetAbsolutePositionWS(float3(0, 0, 0)) - i.wpos).y);
            a *= lerp(1.0, smoothstep(-1.0, -0.45, q.y), smoothstep(0.15, 0.45, sv));
        }
        // fades: where it meets surfaces, and near the camera
        float soft = saturate((sceneZ - i.viewDepth) / max(i.extra2.y, 0.05));
        float nearF = saturate((i.viewDepth - 0.3) / max(i.extra2.z, 0.05));
        a *= soft * nearF;
        if (a < 1e-3 && i.extra.z <= 0.0) discard;

        // normals: a sphere bulging toward the camera (also the ambient-occlusion proxy), or the flipbook's normal map
        // the card's own axes on screen (it is turned by i.rot): right, up, and toward the camera
        float3 Vr0 = UNITY_MATRIX_V[0].xyz, Vu0 = UNITY_MATRIX_V[1].xyz, Vc = UNITY_MATRIX_V[2].xyz;
        float3 Vr = Vr0 * i.rot.x + Vu0 * i.rot.y, Vu = -Vr0 * i.rot.y + Vu0 * i.rot.x;
        if ((int)(i.extra.x * 0.1 + 0.05) == 6 && i.info.x > 9.5)
        {
            // a card laid along a jet (beam billboard): its axes are the jet's and the one across it, kept up (as built)
            float yaw = abs(i.extra2.w) - 10.0, el = i.elev;
            float3 dir = float3(cos(yaw) * cos(el), sin(el), sin(yaw) * cos(el));
            float3 toC = normalize(GetAbsolutePositionWS(float3(0, 0, 0)) - i.wpos);
            float3 ac = cross(dir, toC);
            ac = length(ac) > 1e-4 ? normalize(ac) : float3(0, 1, 0);
            if (ac.y < 0.0) ac = -ac;
            Vr = dir; Vu = ac;
            Vc = normalize(cross(Vr, Vu)); if (dot(Vc, toC) < 0.0) Vc = -Vc;
        }
        float r2 = dot(q, q);
        float3 nS = float3(q.x, q.y, sqrt(saturate(1.0 - r2)));
        nS = normalize(lerp(float3(0, 0, 1), nS, L.z));
        float3 sphereN = normalize(Vr * nS.x + Vu * nS.y + Vc * nS.z);
        float3 n = sphereN;
        float nda = 1.0;
        if (lmode == 0) n = float3(0, 1, 0);
        if (lmode == 2)
        {
            float2 B0 = SAMPLE_TEXTURE2D_ARRAY(_GF_AtlasB, sampler_GF_AtlasB, FrameUV(uvA, i.frame.x, slice), slice).rg;
            float2 B1 = SAMPLE_TEXTURE2D_ARRAY(_GF_AtlasB, sampler_GF_AtlasB, FrameUV(uvB, i.frame.y, slice), slice).rg;
            float2 nb = lerp(B0, B1, i.frame.z) * 2.0 - 1.0;
            if (flip & 1u) nb.x = -nb.x;
            if (flip & 2u) nb.y = -nb.y;
            float3 nt = float3(nb, sqrt(saturate(1.0 - dot(nb, nb))));
            n = normalize(Vr * nt.x + Vu * nt.y + Vc * nt.z);
            nda = saturate(dot(sphereN, n));
        }
        float3 Ls = _GF_SunDir.xyz;                          // toward the sun
        float3 toPart = normalize(i.wpos - GetAbsolutePositionWS(float3(0, 0, 0)));   // camera -> particle
        float ndl;
        if (lmode == 3)
        {
            // (its baked normal was tried here in place of the sphere: the lumps of the baked cloud facing the sun lit up
            // as round bright spots inside the cloud. The sphere stays; the cards overlap into one cloud instead.)
            // scatter: coverage as optical depth; forward scattering toward the sun; self-shadow; rim; self-occluded sky
            float tau = -log2(max(1.0 - a * L.w, 1e-4));
            float T = exp2(-tau);
            // the scattering angle: 1 = the light carries on toward the camera (the sun behind the cloud: forward
            // scattering, the bright fringe), -1 = it comes back (the sun behind the camera). (Was dot(toPart, -Ls): the
            // lobe and the rim lit the front-lit side instead.)
            float g = S.x, cosT = dot(toPart, Ls);
            float hg = (1.0 + g) * rsqrt(max(1.0 + g * g - 2.0 * g * cosT, 1e-4));
            ndl = lerp(hg * hg * hg, 1.0, L.x) * (1.0 - g);   // normalised so g = 0 gives 1
            // thick parts: the light seen there has been scattered many times, and that evens the lobe out (a thick cloud
            // is bright with the sun behind the camera too); thin parts keep it (the bright fringe against the sun)
            ndl = lerp(ndl, 1.0, saturate(tau * 0.35));
            float tauSun = tau * S.y * saturate(dot(sphereN, Ls) * 0.5 + 0.5);
            float self = exp2(-tauSun) * 0.7 + exp2(-0.3 * tauSun) * 0.3;
            if (_GF_SixWay.x > 0.0)
            {
                // six-way: how lit the gas seen here is from each side of the card, mixed by the sun's direction on the card
                // (squared components: they add up to 1). A mirrored picture swaps its sides.
                float3 D0 = lerp(SAMPLE_TEXTURE2D_ARRAY(_GF_AtlasD, sampler_GF_AtlasB, FrameUV(uvA, i.frame.x, slice), slice).rgb,
                                 SAMPLE_TEXTURE2D_ARRAY(_GF_AtlasD, sampler_GF_AtlasB, FrameUV(uvB, i.frame.y, slice), slice).rgb, i.frame.z);
                float3 E0 = lerp(SAMPLE_TEXTURE2D_ARRAY(_GF_AtlasE, sampler_GF_AtlasB, FrameUV(uvA, i.frame.x, slice), slice).rgb,
                                 SAMPLE_TEXTURE2D_ARRAY(_GF_AtlasE, sampler_GF_AtlasB, FrameUV(uvB, i.frame.y, slice), slice).rgb, i.frame.z);
                bool mx = (flip & 1u) != 0u, my = (flip & 2u) != 0u;
                float rgt = mx ? E0.r : D0.r, lft = mx ? D0.r : E0.r;
                float abv = my ? E0.g : D0.g, blw = my ? D0.g : E0.g;
                float lx = dot(Ls, Vr), ly = dot(Ls, Vu), lz = dot(Ls, Vc);
                float sw = lx * lx * (lx > 0.0 ? rgt : lft) + ly * ly * (ly > 0.0 ? abv : blw) + lz * lz * (lz > 0.0 ? D0.b : E0.b);
                self = lerp(self, pow(max(sw, 1e-3), S.y), _GF_SixWay.x * (1.0 - fringe));   // (the slice's self-shadow setting still scales it; the haze past the baked outline has no baked light: thin gas)
            }
            ndl *= self;
            ndl *= FomSelf(i.wpos);   // the other particles between it and the sun
            ndl *= lerp(1.0 - T, 1.0, K.y);                   // thin parts do not glow at their outline
            float rim = smoothstep(K.z * 0.5, K.z, a) * smoothstep(K.z * 1.6, K.z, a) * saturate(cosT) * saturate(cosT);
            ndl += rim * S.z * (1.0 - fringe);   // (not on the haze: it drew an even bright ring round the cloud)
            float ambE = (0.25 * (1.0 - T * T) + 0.3466 * tau * T) / max(1.0 - T, 1e-3);
            nda *= lerp(1.0, saturate(ambE), S.w);
            a = (1.0 - T) * step(1e-3, opacity);
        }
        else
        {
            ndl = saturate(dot(n, Ls));
            ndl = ndl * (1.0 - L.x) + L.x;                               // wrap
            ndl = lerp(ndl, 1.0, saturate(dot(toPart, Ls)) * L.y);       // backlit (sun behind it): the card glows through
            ndl *= FomSelf(i.wpos);
        }
        nda *= lerp(K.x, 1.0, saturate(sphereN.y * 0.5 + 0.5));           // the sky lights the top more than the bottom
        float3 albedo = saturate(i.info2.xyz) * (0.85 + 0.3 * A.b);
        float3 lit = albedo * (_GF_SunLux.rgb * ndl / PI + _GF_Ambient.rgb * nda);
        float temp = saturate(A.g);
        float3 E = GFBlackbody(temp) * (i.extra.z * pow(temp, max(K.w, 0.1)));
        float ex = GetCurrentExposureMultiplier();
        return float4((lit * a + E * saturate(A.r * 1.5) * soft * nearF) * ex, a);
    }

    float4 Shade(V2F i, float sceneZ)
    {
        int t = (int)(i.info.x + 0.5);
        float age = i.info.y, seed = i.info.z, I = i.info.w;
        float2 uv = i.uv;
        float ex = GetCurrentExposureMultiplier();
        float soft = saturate((sceneZ - i.viewDepth) / 0.3);
        float flick = pow(saturate(1.0 - age), 1.5);
        if (t == 10) return ShadeSprite(i, sceneZ);
        if (t == 0)   // primary flash: white-hot glow at the muzzle
        {
            float r = length(uv);
            float win = smoothstep(1.0, 0.55, r);   // nothing at the quad's edge (else the square shows at these radiances)
            float g = (exp(-r * r * 12.0) * (0.75 + 0.5 * MBNoise(float3(uv * 3.0, seed))) + 0.08 * exp(-r * r * 4.0)) * win;
            float3 col = lerp(float3(1.0, 0.72, 0.38), float3(1.0, 0.96, 0.88), saturate(g));
            return float4(col * (I * g * flick * ex), 0);
        }
        if (t == 1 || t == 2)   // flame tongue: narrow root, bulge, ragged taper; hot at the root, orange at the tip
        {
            float x = uv.y, y = uv.x;
            float w = saturate(pow(x, 0.35) * pow(1.0 - x, 0.8) * 2.0);
            float n = 0.65 * MBFbm(float3(x * 4.5 - seed, y * 1.6, seed * 0.37)) + 0.35 * MBNoise(float3(x * 11.0, y * 3.0, seed + 5.0));
            float edge = w * (0.45 + 0.8 * n);
            float m = smoothstep(edge, edge * 0.25, abs(y));
            m *= smoothstep(0.0, 0.06, x);
            float heat = saturate(1.05 - x * (t == 1 ? 0.9 : 1.1) - (1.0 - n) * 0.25);
            float3 col = GFBlackbody(heat);
            return float4(col * (I * m * pow(heat, 1.5) * flick * ex), 0);
        }
        if (t == 3)   // intermediate flash: small reddish disc
        {
            float r = length(uv);
            float g = exp(-pow(r - 0.35, 2.0) * 25.0) + 0.6 * exp(-r * r * 9.0);
            return float4(float3(1.0, 0.38, 0.12) * (I * g * flick * ex), 0);
        }
        if (t == 4)   // secondary flash: lumpy burning gas, hot then cooling, a little soot as it dies
        {
            float r = length(uv);
            float n = MBFbm(float3(uv * 2.2 + seed, seed * 0.5 + age * 1.5));
            float d = smoothstep(1.0, 0.45, r + (n - 0.5) * 0.8) * soft;
            float temp = pow(saturate(1.0 - age), 1.2) * (0.55 + 0.6 * n) * (1.0 - 0.45 * r);
            float3 E = GFBlackbody(temp) * (I * pow(saturate(temp), 3.5));   // glow falls steeply as the gas cools (no red blob at the end)
            // (extra.x 1: a wreck's jet - no soot of its own: its black is smoke FireFX lays where it cools, which stays;
            // the lump's own went with it after a second, a black mass coming and going over the jet)
            float soot = i.extra.x > 0.5 ? 0.0 : d * 0.3 * smoothstep(0.35, 1.0, age);
            if (_GF_RoleDebug > 0.5) return float4(E * d * ex + float3(1.0, 0.0, 0.0) * soot * 2.0 * (_GF_SunLux.rgb * 0.5 / PI + _GF_Ambient.rgb * 0.6) * ex, soot);   // (its soot red)
            return float4(E * d * ex, soot);
        }
        if (t == 7)   // engine exhaust: thin, soft, thins out almost at once; grey-blue haze .. black soot
        {
            float r = length(uv);
            float n = MBFbm(float3(uv * 1.4 + seed, seed * 0.3 + age * 0.9)) + 0.3 * (MBFbm(i.wpos * 0.9 + float3(0, -_TimeParameters.x * 0.3, 0)) - 0.5);   // own shape at full strength, the shared field on top
            float d = smoothstep(1.0, 0.1, r + (n - 0.5) * 1.0);
            float e = 1.0 - pow(saturate(1.0 - age), 1.8);
            float a = saturate(I * d * Dissolve(d, e, i.wpos, seed, float3(uv * 1.8 + seed, seed * 0.3 + age * 0.8)) * smoothstep(0.0, 0.08, age) * soft);
            float3 nrm = CloudNormal(i.wpos, normalize(UNITY_MATRIX_V[0].xyz * uv.x + UNITY_MATRIX_V[1].xyz * uv.y + UNITY_MATRIX_V[2].xyz * sqrt(saturate(1.0 - r * r)) * 0.8), 0.8);
            float ndl = saturate(dot(nrm, _GF_SunDir.xyz) * 0.5 + 0.5) * (1.0 + 0.1 * e);
            float soot = saturate(i.info2.x);
            float3 albedo = lerp(float3(0.60, 0.62, 0.68), float3(0.05, 0.045, 0.04), soot);
            // soot soaks up light inside the puff as well: its sunlit side stays dark
            float3 col = albedo * (_GF_SunLux.rgb * ndl * FomSelf(i.wpos) / PI * (1.0 - 0.7 * soot) + _GF_Ambient.rgb * 0.9);
            return float4(col * a * ex, a);
        }
        if (t == 11)   // a streak of mud: an opaque lump at the head, thinning back along its motion (extra.xyz = albedo)
        {
            float x = uv.x, y = uv.y;   // across -1..1, along 0 head .. 1 tail
            float w = 1.0 - 0.6 * y;
            float d = smoothstep(1.0, 0.5, abs(x) / w) * smoothstep(1.0, 0.35, y) * smoothstep(0.0, 0.05, y + 0.05);
            float a = saturate(d * I * (1.0 - smoothstep(0.7, 1.0, age)));
            float ndl = saturate(0.35 + 0.65 * saturate(_GF_SunDir.y)) * (0.75 + 0.25 * sqrt(saturate(1.0 - x * x)));
            float3 col = saturate(i.extra.xyz) * (_GF_SunLux.rgb * ndl * FomSelf(i.wpos) / PI + _GF_Ambient.rgb * 0.6);
            return float4(col * a * ex, a);
        }
        if (t == 9)   // a grain of soil: a small opaque speck the ground's colour (axis = albedo), lit
        {
            float r = length(uv);
            float d = smoothstep(1.0, 0.55, r + (MBNoise(float3(uv * 3.0, seed)) - 0.5) * 0.5);
            float3 nrm = normalize(UNITY_MATRIX_V[0].xyz * uv.x + UNITY_MATRIX_V[1].xyz * uv.y + UNITY_MATRIX_V[2].xyz * sqrt(saturate(1.0 - r * r)));
            float ndl = saturate(dot(nrm, _GF_SunDir.xyz));
            float3 col = saturate(i.info2.xyz) * (_GF_SunLux.rgb * ndl / PI + _GF_Ambient.rgb * 0.7);
            return float4(col * d * ex, d);
        }
        if (t == 8 && i.extra.y > 1.5)   // fire smoke (plume mode, burning wrecks): one rolling column, not a string of balls
        {
            // The structure is in the world, rising with the plume on a shared clock, and only a little carried with
            // each puff (extra2.xyz: how far it has moved): puffs that overlap show the same billows, so the column is one
            // cloud; each puff is only a soft gaussian of density with no rim of its own. Billows of ~2.5 m folded by a
            // warp, folds of ~60 cm, wisps of ~20 cm. extra.z: firelight on its underside (nits at birth), extra.w: how
            // soon that fades (share of its life).
            float r = length(uv);
            float tt = age;
            float clock = _TimeParameters.x;
            float3 wp = i.wpos - i.extra2.xyz * 0.3;
            float3 np = wp * 0.4 + float3(0.0, -clock * 0.45, 0.0);
            float3 warp = float3(MBNoise(np * 0.8 + 3.1), MBNoise(np * 0.8 + 7.7), MBNoise(np * 0.8 + 1.9)) - 0.5;
            float n1 = MBFbm(np + warp * 1.4);
            float n2 = MBNoise(wp * 1.6 + warp * 1.8 + float3(0.0, -clock * 0.7, 0.0) + 11.0);
            float n3 = MBNoise(wp * 4.8 + warp * 2.2 + 5.0);
            float body = exp(-r * r * 2.8);                                  // soft all the way out: neighbours blend
            float dens = body * (0.55 + 1.1 * n1) + (n2 - 0.5) * 0.45 * body + (n3 - 0.5) * 0.18 * sqrt(body);
            float3 soot = saturate(i.info2.xyz);
            float sootK = saturate(1.0 - dot(soot, float3(0.3, 0.59, 0.11)) / 0.5);   // 1 black smoke .. 0 grey
            // the column is not evenly thick: dense black masses and thinner, see-through stretches between them (~8 m,
            // rising with it). In the world, so all the puffs there thin together - each puff's own variation averages
            // out through the dozens of them layered in a column (a flat black mass)
            float massN = MBFbm(wp * 0.12 + float3(0.0, -clock * 0.2, 0.0) + warp * 0.6);
            float mass = smoothstep(0.28, 0.72, massN);
            dens *= lerp(1.0, lerp(0.4, 1.2, mass), 0.35 + 0.65 * sootK);
            float hold = i.extra.x;
            float fade = hold > 0.0 ? 1.0 - smoothstep(hold, 1.0, tt) : pow(saturate(1.0 - tt), 1.2);
            float thr = 0.12 + (1.0 - fade) * 0.5 + (n1 - 0.5) * 0.3 * (1.0 - fade);   // thins from the thin parts, in patches
            float d = saturate((dens - thr) * 1.5) * smoothstep(1.0, 0.7, r);
            // (as wide as the puff, up to 1.5 m: a narrow stream out of a hatch has the roof right behind it, and a
            // fixed 1.5 m wiped it out there - the smoke began in the air over the opening)
            float softD = saturate((sceneZ - i.viewDepth) / clamp(i.frame.x * 0.6, 0.12, 1.5));
            float a = saturate(I * d * smoothstep(0.0, max(0.03, i.extra2.w), tt) * softD);   // (extra2.w: a slow fade in, where it takes over from the fire's gas volume)
            if (i.elev > 0.0)
            {
                // the column straight off flames drawn as a fluid volume: see-through near the flames so the volume's own
                // smoke shows, filling in once it has gone as far as the volume's smoke fades out (FireVolume, the same
                // distance from the source); where swings with noise rising with the column (no line where they meet)
                float rn = MBFbm(wp * 0.28 + float3(0.0, -clock * 0.4, 0.0) + warp * 0.9) + (n2 - 0.5) * 0.3;
                float hk = saturate((length(i.extra2.xyz) - i.info2.w + (rn - 0.5) * 1.6 * i.elev) / i.elev);   // (extra2.xyz: how far it has gone)
                a *= lerp(_GF_ColumnClear, 1.0, smoothstep(0.0, 1.0, hk));
            }
            float3 V0 = UNITY_MATRIX_V[0].xyz, V1 = UNITY_MATRIX_V[1].xyz, V2 = UNITY_MATRIX_V[2].xyz;
            float3 nrm = normalize(V0 * (uv.x + warp.x) + V1 * (uv.y + warp.y) + V2 * sqrt(saturate(1.0 - r * r)) * 0.5);
            nrm = CloudNormal(wp, nrm, 0.4);
            // Real black smoke (footage of burning vehicles, oil fires) is not one flat black:
            // 1 the soot is uneven: streaks and billows of greyer gas (less fuel in it, steam, dust) swirled through the
            //   black, rising with the column on its clock (~6 m, folded by the same warp); the dense hearts of the
            //   billows blackest
            float streak = MBFbm(wp * 0.16 + float3(0.0, -clock * 0.18, 0.0) + warp * 0.9) + (n2 - 0.5) * 0.25;
            float greyer = smoothstep(0.5, 0.78, streak);
            float core = smoothstep(0.55, 0.95, n1) * body;
            float3 albedo = soot * (0.85 + 0.3 * n2);
            albedo = lerp(albedo, float3(0.17, 0.155, 0.14), greyer * 0.55 * sootK);
            albedo *= lerp(1.0, 0.5, core * sootK);
            // 2 thin soot is brown (it takes out more blue than red): the fraying edges and the wisps warm grey-brown
            float thin = max(1.0 - saturate(d * 1.6), (1.0 - mass) * 0.6);
            albedo = lerp(albedo, albedo * float3(1.5, 1.25, 1.0) + float3(0.05, 0.04, 0.028) * sootK, thin * sootK);
            // 3 form: the billows' sunlit sides lit, the shadowed sides dark (soot hardly scatters light round into the
            //   shadow: a harder terminator than pale smoke), the folds and the underside darker
            float nl = dot(nrm, _GF_SunDir.xyz);
            float ndl = lerp(saturate(nl * 0.55 + 0.45), saturate(nl * 0.8 + 0.2), sootK);
            float ao = lerp(lerp(0.55, 1.0, n1), lerp(0.35, 1.0, n1 * n1), sootK) * lerp(0.75, 1.0, saturate(uv.y * 0.5 + 0.5));
            float sunT = FomSelf(i.wpos);
            float3 col = albedo * (_GF_SunLux.rgb * ndl * sunT / PI + _GF_Ambient.rgb * 0.85 * ao);
            // 4 against the sun the thin edges light up (soot scatters forward): a brown-silver rim round the dark mass
            float3 toCam = normalize(GetAbsolutePositionWS(float3(0, 0, 0)) - i.wpos);
            float mu = dot(-_GF_SunDir.xyz, toCam);
            const float g = 0.65;
            float hg = (1.0 - g * g) / pow(max(1.0 + g * g - 2.0 * g * mu, 1e-3), 1.5) / (4.0 * PI);
            col += _GF_SunLux.rgb * float3(1.0, 0.82, 0.62) * (hg * 0.22 * thin * thin * sunT);   // (through thin soot: brown-orange)
            // the fire below lights the smoke's underside, orange, fading as the puff rises away from it; the glow
            // shows through the thin parts and on the lumps facing down
            float glow = i.extra.z * exp(-tt / max(i.extra.w, 1e-3));
            float under = saturate(0.55 - uv.y * 0.6 - (n1 - 0.5) * 0.5);
            col += GFBlackbody(0.32 + 0.1 * n2) * glow * under * (0.5 + albedo.r);   // (soot glows too: much of it is the flames seen through it)
            if (_GF_RoleDebug > 0.5) col = GFRoleColour(i.frame.y) * (_GF_SunLux.rgb * 0.5 * (0.5 + 0.5 * ndl) / PI + _GF_Ambient.rgb * 0.6);
            return float4(col * a * ex, a);
        }
        if (t == 8 && i.extra.y > 0.5)   // blast dust (billow mode): a lumpy, rolling cloud that breaks up into wisps as it goes
        {
            float r = length(uv);
            float tt = age;
            // the structure lives in the world, carried along with the puff (extra2.xyz: how far it has moved): puffs
            // that overlap share their lumps and wisps and run together into one cloud instead of a heap of balls.
            // Lumps of about 2 m, folds of 40 cm, wisps of 15 cm; slowly churning (shared clock, so they stay matched)
            float3 wp = i.wpos - i.extra2.xyz;
            float3 np = wp * 0.5 + float3(0.0, -_Time.y * 0.12, _Time.y * 0.07);
            float3 warp = float3(MBNoise(np * 1.1 + 3.1), MBNoise(np * 1.1 + 7.7), MBNoise(np * 1.1 + 1.9)) - 0.5;
            float n1 = MBFbm(np + warp * 0.9);
            float n2 = MBNoise(wp * 2.4 + warp * 1.5 + 11.0);
            float n3 = MBNoise(wp * 6.5 + warp * 2.0 + 5.0);
            float body = exp(-r * r * 2.4);                                   // a soft body: neighbours blend, no rim
            float dens = body * 1.35 + (n1 - 0.5) * 1.3 + (n2 - 0.5) * 0.6 + (n3 - 0.5) * 0.35;
            float thr = tt * tt * 0.6 + (1.0 - body) * 0.3 + (n1 - 0.5) * 0.45 * tt;   // eaten from the thin parts as it dissipates, most at the edge (wisps), in patches
            float d = saturate((dens - thr) * 1.6) * smoothstep(1.0, 0.55, r);   // translucent inside, not a solid lump
            float softD = saturate((sceneZ - i.viewDepth) / 1.2);
            float hold = i.extra.x;
            float fade = hold > 0.0 ? 1.0 - smoothstep(hold, 1.0, tt) : 1.0;
            float a = saturate(I * d * fade * smoothstep(0.0, 0.008, tt) * softD);   // there at once (with the shot), not faded in
            float3 V0 = UNITY_MATRIX_V[0].xyz, V1 = UNITY_MATRIX_V[1].xyz, V2 = UNITY_MATRIX_V[2].xyz;
            float3 nrm = normalize(V0 * (uv.x + warp.x * 0.9) + V1 * (uv.y + warp.y * 0.9) + V2 * sqrt(saturate(1.0 - r * r)) * 0.6);
            nrm = CloudNormal(wp, nrm, 0.5);   // the lumps of the shared field mixed with the puff's own roundness
            float ndl = saturate(dot(nrm, _GF_SunDir.xyz) * 0.6 + 0.4) * (1.0 + 0.1 * tt);
            float ao = lerp(0.8, 1.0, saturate(uv.y * 0.5 + 0.5)) * lerp(0.65, 1.0, n1);   // the folds are darker (the puff's own underside only a little)
            float3 albedo = saturate(i.info2.xyz) * (0.84 + 0.22 * n2 + 0.12 * n3);
            float3 col = albedo * (_GF_SunLux.rgb * ndl * FomSelf(i.wpos) / PI + _GF_Ambient.rgb * 0.85 * ao);
            return float4(col * a * ex, a);
        }
        if (t == 15) discard;   // a shell's haze trail: only in the heat-haze pass
        if (t == 14)   // a shell in flight: a faint dark smear (it is there for a sliver of the exposure only)
        {
            float x = uv.y, y = uv.x;
            float m = exp(-y * y * 2.5) * smoothstep(0.0, 0.2, x) * smoothstep(1.0, 0.9, x);
            float a = saturate(I * m * soft);
            float3 col = 0.09 * (_GF_SunLux.rgb * saturate(_GF_SunDir.y * 0.5 + 0.5) / PI + _GF_Ambient.rgb * 0.8);
            return float4(col * a * ex, a);
        }
        if (t == 18)   // a smoke trail's segment (burning bits in flight): a thin soft line, full resolution, never thinner
        {              // than a pixel or so (then fainter); its ends ramp over one half-width so the segments join seamlessly
            float Lw = i.extra.w, a = uv.y;   // (along in half-widths from the tail: -1 .. Lw + 1)
            float along = saturate((a + 1.0) * 0.5) * saturate((Lw + 1.0 - a) * 0.5);
            float n = MBNoise(float3(uv.x * 1.3 + seed, a * 0.35 + seed * 0.7, age * 3.0));
            float d = smoothstep(1.0, 0.15, abs(uv.x) + (n - 0.5) * 0.5);
            float A = saturate(I * d * along * (1.0 - smoothstep(0.3, 1.0, age)) * smoothstep(0.0, 0.03, age) * soft);   // (holds, then thins out)
            float ndl = saturate(_GF_SunDir.y * 0.4 + 0.6);
            float3 albedo = saturate(i.extra.xyz);   // (white propellant .. black soot)
            float3 col = albedo * (_GF_SunLux.rgb * ndl * FomSelf(i.wpos) / PI + _GF_Ambient.rgb * 0.9);
            return float4(col * A * ex, A);
        }
        if (t == 13)   // tracer: the burning round smeared over the shutter time - white-hot core, its colour round it
        {
            // (uv: across -1..1, along in half-widths from the tail, the streak trLw = extra.w long; past its ends, round caps)
            float Lw = i.extra.w, a = uv.y;
            float da = a < 0.0 ? -a : max(a - Lw, 0.0);
            float r = sqrt(da * da + uv.x * uv.x);   // from the streak, in the quad's half-widths
            float y = r * 3.0;                       // ... in core widths (the quad is 3 wide)
            float core = exp(-y * y * 3.0);
            float halo = exp(-y * y * 0.45) * 0.3 * smoothstep(1.0, 0.75, r);   // (gone before the quad's edge: no square at night)
            float x = Lw > 1e-3 ? saturate(a / Lw) : 0.5;   // along 0 tail .. 1 head
            float ends = lerp(1.0, smoothstep(0.0, 0.12, x) * smoothstep(1.0, 0.94, x), saturate(Lw * 0.25));   // (end-on: a round point)
            float3 tint = saturate(i.extra.xyz);
            // the core is hot but still coloured (a bright tracer saturates to its colour's light tint, not to white);
            // the halo is the colour itself
            float3 col = lerp(tint, float3(1.0, 0.95, 0.85), 0.3) * core + tint * tint * halo;
            return float4(col * (I * ends * ex), 0);
        }
        if (t == 17)   // a fire's flame tongue (burning wrecks): ragged, licking upward, hot at the root, breaking into
        {              // loose licks at the top; the noise runs up it with time so a held tongue still flickers
            float x = uv.y, y = uv.x;   // x along 0 root .. 1 tip, y across -1..1
            float tt = _TimeParameters.x;
            float w = saturate(pow(max(x, 1e-3), 0.3) * pow(1.0 - x, 0.6) * 2.1);
            float n = 0.65 * MBFbm(float3(x * 2.6 - tt * 2.2 - seed, y * 1.3, seed * 0.37)) + 0.35 * MBNoise(float3(x * 8.0 - tt * 4.5, y * 2.8, seed + 5.0));
            float edge = w * (0.45 + 0.85 * n);
            float m = smoothstep(edge, edge * 0.2, abs(y)) * smoothstep(0.0, 0.1, x);
            m *= smoothstep(0.2, 0.5, n + 0.55 * (1.0 - x));   // the top tears into licks
            float env = smoothstep(0.0, 0.12, age) * (1.0 - smoothstep(0.55, 1.0, age));
            // extra.y: how hot this tongue burns (0 = 1; a jet: >1 white-hot at the mouth .. <1 orange higher up)
            float hb = i.extra.y > 0.0 ? i.extra.y : 1.0;
            float heat = saturate((0.9 - x * 0.75 - (1.0 - n) * 0.3) * (0.8 + 0.2 * env) * hb);   // yellow at the root, not white
            float3 col = GFBlackbody(heat);
            // soot: a fuel fire's tongues go dark at their tips, where the flame cools into smoke (extra.x: how sooty,
            // 0 a clean propellant flame .. 1 burning fuel); it hides what is behind, so the flame runs into the smoke.
            // (Tips only: dark edges along the tongue crossed the bright cores of the tongues drawn before it)
            float sootA = saturate(i.extra.x) * 0.45 * smoothstep(0.5, 1.0, x) * saturate(1.3 - n) * smoothstep(edge * 1.3, edge * 0.5, abs(y)) * env * soft;
            float3 sootCol = float3(0.035, 0.03, 0.026) * (_GF_Ambient.rgb * 0.8 + _GF_SunLux.rgb * 0.15 / PI);
            if (_GF_RoleDebug > 0.5) sootCol = float3(1.0, 0.0, 0.0) * (_GF_SunLux.rgb * 0.5 / PI + _GF_Ambient.rgb * 0.6);   // (its soot red)
            return float4(col * (I * m * pow(heat, 1.6) * env * soft * ex) + sootCol * sootA * ex, sootA);
        }
        if (t == 12)   // jet smoke out of the bore: a soft streak stretched by its speed, bluish white, greying as it cools
        {
            float x = uv.x, y = uv.y;   // across -1..1, along 0 head .. 1 tail
            float n = MBFbm(float3(x * 1.4 + seed, y * 2.5 - age * 2.0, seed * 0.3));
            float d = smoothstep(1.0, 0.1, abs(x) + (n - 0.5) * 1.1) * smoothstep(0.0, 0.2, y) * smoothstep(1.0, 0.6, y);   // soft, ragged: the streaks join into one plume
            float eB = 1.0 - pow(saturate(1.0 - age), 1.3);
            float a = saturate(I * d * Dissolve(d, eB, i.wpos, seed, float3(x * 1.6 + seed, y * 3.0 - age * 2.0, seed * 0.7)) * smoothstep(0.0, 0.05, age) * soft);
            float ndl = saturate(_GF_SunDir.y * 0.4 + 0.6) * (1.0 + 0.1 * eB);
            float3 albedo = lerp(float3(0.50, 0.51, 0.54), float3(0.42, 0.42, 0.43), saturate(age * 1.5));   // propellant smoke: grey, not white
            float3 col = albedo * (_GF_SunLux.rgb * ndl * FomSelf(i.wpos) / PI + _GF_Ambient.rgb * 0.9);
            return float4(col * a * ex, a);
        }
        if (t == 8)   // track dust: a big soft puff the colour of the ground (axis = albedo), swells and thins out
        {
            float r = length(uv);
            // the shape's noise half its own, half fixed in the world (neighbours share their lumps)
            float n = MBFbm(float3(uv * 1.3 + seed, seed * 0.3 + age * 0.5)) + 0.3 * (MBFbm(i.wpos * 0.45 + float3(0, -_TimeParameters.x * 0.1, 0)) - 0.5);   // (averaging the two halved the variation: round balls)
            float d = smoothstep(1.0, 0.15, r + (n - 0.5) * 0.9);
            float softD = saturate((sceneZ - i.viewDepth) / 1.2);   // big puffs: a wide soft fade where they meet the ground
            // how far it has gone: from birth (track dust), or held a while first (blast dust: extra.x = share of the life it holds)
            float fade = i.extra.x > 0.0 ? 1.0 - smoothstep(i.extra.x, 1.0, age) : pow(saturate(1.0 - age), 1.3);
            float e = 1.0 - fade;
            float a = saturate(I * d * Dissolve(d, e, i.wpos, seed, float3(uv * 2.0 + seed, seed * 0.3 + age * 0.7)) * smoothstep(0.0, 0.05, age) * softD);
            float3 nrm = CloudNormal(i.wpos, normalize(UNITY_MATRIX_V[0].xyz * uv.x + UNITY_MATRIX_V[1].xyz * uv.y + UNITY_MATRIX_V[2].xyz * sqrt(saturate(1.0 - r * r)) * 0.8), 0.35);
            float ndl = saturate(dot(nrm, _GF_SunDir.xyz) * 0.5 + 0.5) * (1.0 + 0.1 * e);   // thinning: less self-shadow, brighter
            float3 albedo = saturate(i.info2.xyz) * (0.9 + 0.2 * n);
            float3 col = albedo * (_GF_SunLux.rgb * ndl * FomSelf(i.wpos) / PI + _GF_Ambient.rgb * 0.9);
            return float4(col * a * ex, a);
        }
        if (t == 5)   // smoke puff: grey, lit by the sun and the sky, thins out as it swells
        {
            float r = length(uv);
            float n = MBFbm(float3(uv * 1.7 + seed, seed * 0.3 + age * 0.6)) + 0.3 * (MBFbm(i.wpos * 0.6 + float3(0, -_TimeParameters.x * 0.15, 0)) - 0.5);
            float d = smoothstep(1.0, 0.2, r + (n - 0.5) * 0.9);
            float e = 1.0 - pow(saturate(1.0 - age), 1.4);
            float a = saturate(I * d * Dissolve(d, e, i.wpos, seed, float3(uv * 2.0 + seed, seed * 0.3 + age * 0.7)) * smoothstep(0.0, 0.06, age) * soft);
            float3 nrm = CloudNormal(i.wpos, normalize(UNITY_MATRIX_V[0].xyz * uv.x + UNITY_MATRIX_V[1].xyz * uv.y + UNITY_MATRIX_V[2].xyz * sqrt(saturate(1.0 - r * r)) * 0.8), 0.6);
            float ndl = saturate(dot(nrm, _GF_SunDir.xyz) * 0.6 + 0.4) * (1.0 + 0.1 * e);
            float3 albedo = lerp(float3(0.50, 0.48, 0.45), float3(0.44, 0.44, 0.46), n);   // propellant smoke: grey, a little brown
            float3 col = albedo * (_GF_SunLux.rgb * ndl * FomSelf(i.wpos) / PI + _GF_Ambient.rgb * 0.9);
            return float4(col * a * ex, a);
        }
        // spark: a short hot streak
        float x = uv.y, y = uv.x;
        if (i.extra.x > 0.0)
        {
            // an impact's hot bit (ImpactFX.HotBit): extra x heat at the start (GFBlackbody: 0.75 gold, 1 white, above whiter),
            // y kind (0 steel spark, 1 burning fragment, 2 ricocheting round), w how far it cools over its life
            int kind = (int)(i.extra.y + 0.5);
            float heat = i.extra.x - i.extra.w * age;
            float3 col = GFBlackbody(heat) + saturate(heat - 1.0) * 2.0;   // past white: whiter still
            col /= max(max(col.r, col.g), col.b);
            float glow = pow(saturate(heat / max(i.extra.x, 1e-3)), 3.0) * smoothstep(1.0, 0.88, age);   // light falls steeply as it cools
            // the head brightest (the bit itself), the streak behind it its smear over the shutter
            float head = kind == 2 ? smoothstep(0.0, 0.85, x) : smoothstep(0.0, 0.5, x);
            float m2 = exp(-y * y * (kind == 2 ? 3.0 : 4.0)) * head * smoothstep(1.0, 0.85, x);
            if (kind == 1) glow *= 0.35 + 0.9 * MBNoise(float3(_TimeParameters.x * 22.0, seed * 3.1, 0.0));   // burning: it twinkles as it tumbles
            return float4(col * (I * m2 * max(glow, 0.0) * ex), 0);
        }
        float m = exp(-y * y * 4.0) * smoothstep(0.0, 0.4, x) * smoothstep(1.0, 0.6, x);
        return float4(float3(1.0, 0.6, 0.22) * (I * m * flick * ex), 0);
    }

    // full resolution: against the camera depth
    float4 FragFull(V2F i) : SV_Target
    {
        float sceneZ = LinearEyeDepth(LoadCameraDepth(i.positionCS.xy), _ZBufferParams);
        return Shade(i, sceneZ);
    }

    // half resolution: against the half-size depth (no hardware depth test: the soft fade is the depth test)
    // (second target, added up: the optical depth of the smoke puffs for the cloud lighting, and of everything)
    bool IsPuff(int t) { return t == 5 || t == 7 || t == 8; }   // (not the bore's jet: its streaks banded the slope)
    struct HalfOut { float4 c : SV_Target0; float2 d : SV_Target1; };
    HalfOut FragHalf(V2F i)
    {
        float sceneZ = LOAD_TEXTURE2D_X(_GF_HalfDepth, int2(i.positionCS.xy)).x;
        if (i.viewDepth > sceneZ + 0.02) discard;
        HalfOut o;
        o.c = Shade(i, sceneZ);
        float tau = -log(1.0 - min(o.c.a, 0.995));
        int t = (int)(i.info.x + 0.5);
        o.d = float2(IsPuff(t) ? tau : 0.0, tau);
        return o;
    }

    // ---- half-size depth: each texel keeps the nearest or the farthest of its 2x2 block, alternating (checkerboard)
    struct VF { float4 positionCS : SV_POSITION; };
    VF VertFS(uint vid : SV_VertexID)
    {
        VF o;
        float2 uv = float2((vid << 1) & 2, vid & 2);
        o.positionCS = float4(uv * 2.0 - 1.0, 0.0, 1.0);
        return o;
    }
    float FragHalfDepth(VF i) : SV_Target
    {
        int2 h = int2(i.positionCS.xy);
        int2 p = h * 2;
        float d0 = LinearEyeDepth(LoadCameraDepth(p), _ZBufferParams), d1 = LinearEyeDepth(LoadCameraDepth(p + int2(1, 0)), _ZBufferParams);
        float d2 = LinearEyeDepth(LoadCameraDepth(p + int2(0, 1)), _ZBufferParams), d3 = LinearEyeDepth(LoadCameraDepth(p + int2(1, 1)), _ZBufferParams);
        float nearD = min(min(d0, d1), min(d2, d3)), farD = max(max(d0, d1), max(d2, d3));
        return ((h.x + h.y) & 1) ? nearD : farD;
    }

    // ---- composite: depth-aware 4-tap upsample of the half-size particles over the scene (scene * T + colour)
    float4 FragComposite(VF i) : SV_Target
    {
        int2 px = int2(i.positionCS.xy);
        float z = LinearEyeDepth(LoadCameraDepth(px), _ZBufferParams);
        float2 hp = (float2(px) + 0.5) * 0.5 - 0.5;
        float2 b = floor(hp), f = hp - b;
        int2 hmax = int2(_ScreenSize.xy * 0.5) - 1;
        float4 acc = 0; float wsum = 0;
        float4 best = float4(0, 0, 0, 1); float bestD = 1e9;
        [unroll] for (int j = 0; j < 4; j++)
        {
            int2 o = int2(j & 1, j >> 1);
            int2 h = clamp(int2(b) + o, 0, hmax);
            float zh = LOAD_TEXTURE2D_X(_GF_HalfDepth, h).x;
            float4 c = LOAD_TEXTURE2D_X(_GF_Half, h);
            float dz = abs(zh - z) / max(z, 1e-3);
            float wb = (o.x ? f.x : 1 - f.x) * (o.y ? f.y : 1 - f.y);
            float w = wb * (dz < 0.02 ? 1.0 : 0.0);           // only texels at this pixel's depth (2 %)
            acc += c * w; wsum += w;
            if (dz < bestD) { bestD = dz; best = c; }
        }
        float4 res = wsum > 1e-4 ? acc / wsum : best;          // none matches: the nearest depth
        if (_GF_Defer.x > 0.5 && res.a < 0.999)
        {
            // cloud lighting: the cover of the smoke puffs, blurred (a mip), as a height field on the screen - its slope
            // is the cloud's outline turning away. Lit relative to a flat cloud facing the camera (what the puffs were lit
            // as), so the total stays about the same and only the sides change.
            float2 uv = (float2(px) + 0.5) * _ScreenSize.zw * _RTHandleScale.xy;
            float lod = _GF_Defer.w;
            float2 d = exp2(lod + 1.0) * _ScreenSize.zw * _RTHandleScale.xy;   // one texel of that mip (half size: x2)
            float cl = 1.0 - exp(-SAMPLE_TEXTURE2D_X_LOD(_GF_Dens, s_linear_clamp_sampler, uv - float2(d.x, 0), lod).r);
            float cr = 1.0 - exp(-SAMPLE_TEXTURE2D_X_LOD(_GF_Dens, s_linear_clamp_sampler, uv + float2(d.x, 0), lod).r);
            float cu = 1.0 - exp(-SAMPLE_TEXTURE2D_X_LOD(_GF_Dens, s_linear_clamp_sampler, uv - float2(0, d.y), lod).r);   // (screen rows run down)
            float cd = 1.0 - exp(-SAMPLE_TEXTURE2D_X_LOD(_GF_Dens, s_linear_clamp_sampler, uv + float2(0, d.y), lod).r);
            float3 nv = normalize(float3(-(cr - cl) * 0.5 * _GF_Defer.y, -(cu - cd) * 0.5 * _GF_Defer.y, 1.0));
            float3 lv = mul((float3x3)UNITY_MATRIX_V, _GF_SunDir.xyz);   // view space: z toward the camera
            float f = (0.45 + 0.55 * dot(nv, lv)) / max(0.45 + 0.55 * lv.z, 0.3);
            f = clamp(f, 0.35, 1.8);
            float2 d0 = SAMPLE_TEXTURE2D_X_LOD(_GF_Dens, s_linear_clamp_sampler, uv, 0).rg;
            float share = saturate(d0.r / max(d0.g, 1e-4));                // how much of what is here is smoke puffs
            res.rgb *= lerp(1.0, f, _GF_Defer.z * share);
        }
        return res;
    }

    // ---- Fourier opacity map: the soft particles seen from the sun (cards facing it), optical depth as a series in depth
    bool CastsShadow(int t) { return t == 5 || t == 7 || t == 8 || t == 10; }
    struct V2S
    {
        float4 positionCS : SV_POSITION;
        float2 uv : TEXCOORD0;
        nointerpolation float4 info : TEXCOORD1;    // type, age01, seed, intensity
        nointerpolation float4 frame : TEXCOORD2;   // sprites: frame A, frame B, blend, slice
        float z : TEXCOORD3;                        // 0..1 through the map, from the sun
    };
    V2S VertShadow(uint vid : SV_VertexID)
    {
        static const float2 cs[6] = { float2(-1, -1), float2(1, -1), float2(-1, 1), float2(-1, 1), float2(1, -1), float2(1, 1) };
        GP p = _GF_Particles[vid / 6];
        float2 c = cs[vid % 6];
        int t = (int)(p.type + 0.5);
        V2S o = (V2S)0;
        if (!CastsShadow(t) || p.intensity <= 0.0 || (t == 10 && (((int)(p.extra.x * 0.1 + 0.05)) == 2 || ((int)(p.extra.x * 0.1 + 0.05)) == 3 || ((int)(p.extra.x * 0.1 + 0.05)) == 5))) { o.positionCS = float4(0, 0, -2, 1); return o; }   // (top-down and end-on cards: the side-on one shades)
        float size = p.width * (1.0 + p.grow * ((t == 8 && p.extra.y > 0.5) ? sqrt(p.age01) : p.age01));   // billowing dust: fast, then slow
        float2 cc = c;
        if (t == 10)
        {
            int slice = (int)(p.extra.y + 0.5);
            float asp = _GF_Grid[slice].w;
            cc.y *= asp > 0.0 ? asp : 1.0;
            float frames = max(_GF_Grid[slice].z, 1.0);
            bool loop = p.length < 0.0;   // (a looping flipbook: as in the main pass)
            float f = loop ? fmod(-p.length - 1.0, frames) : clamp(p.length, 0.0, frames - 1.0), fa = floor(f);
            o.frame = float4(fa, loop ? fmod(fa + 1.0, frames) : min(fa + 1.0, frames - 1.0), f - fa, slice);
        }
        bool beam = t == 10 && ((int)(p.extra.x * 0.1 + 0.05)) == 6;   // (laid along a jet: its centre above the axis, narrower across)
        if (beam) cc.y *= p.drag > 0.0 ? p.drag : 1.0;
        float3 P = p.pos + (_GF_FomR.xyz * cc.x + _GF_FomU.xyz * cc.y) * size;
        if (beam) P.y += p.extra2.x;
        if (t == 10) P += p.vel * 0.5;   // (bent by the wind: its middle)
        float3 q = FomUVZ(P);
        o.positionCS = float4(q.xy * 2.0 - 1.0, 0.5, 1.0);
        o.uv = c;
        o.info = float4(t, p.age01, p.seed, p.intensity * (t == 10 && p.extra.z > 0.0 ? 0.3 : 1.0) * (t == 10 ? 1.0 - p.age01 : 1.0));   // glowing gas (the fireball) hardly shades; a dissolving card less and less
        if (t == 8 && p.extra.y > 1.5) o.info.w *= smoothstep(0.0, max(0.03, p.extra2.w), p.age01);   // (fire smoke fading in where it takes over from the gas volume)
        o.z = saturate(FomUVZ(p.pos).z);
        return o;
    }
    struct FomOut { float4 c0 : SV_Target0; float4 c1 : SV_Target1; };
    FomOut FragShadow(V2S i)
    {
        int t = (int)(i.info.x + 0.5);
        float age = i.info.y, I = i.info.w;
        float r = length(i.uv);
        float a;
        if (t == 10)
        {
            int slice = (int)(i.frame.w + 0.5);
            float2 uv01 = i.uv * 0.5 + 0.5;
            float A0 = SAMPLE_TEXTURE2D_ARRAY_LOD(_GF_AtlasA, sampler_GF_AtlasA, FrameUV(uv01, i.frame.x, slice), slice, 1).r;
            float A1 = SAMPLE_TEXTURE2D_ARRAY_LOD(_GF_AtlasA, sampler_GF_AtlasA, FrameUV(uv01, i.frame.y, slice), slice, 1).r;
            a = lerp(A0, A1, i.frame.z) * I;
        }
        else a = I * smoothstep(1.0, 0.2, r) * pow(saturate(1.0 - age), 1.4) * smoothstep(0.0, 0.06, age);
        float sigma = -log(1.0 - min(saturate(a), 0.98));
        if (sigma < 1e-4) discard;
        float z = i.z;
        FomOut o;
        o.c0 = 2.0 * sigma * float4(1.0, cos(TWO_PI * z), sin(TWO_PI * z), cos(2.0 * TWO_PI * z));
        o.c1 = float4(2.0 * sigma * sin(2.0 * TWO_PI * z), 0, 0, 0);
        return o;
    }

    // ---- the scene under the particles: its sunlit share darkened by their transmittance (multiplied in)
    float4 FragSceneShadow(VF i) : SV_Target
    {
        float d = LoadCameraDepth(int2(i.positionCS.xy));
        if (d == UNITY_RAW_FAR_CLIP_VALUE) return 1.0;
        PositionInputs pi = GetPositionInput(i.positionCS.xy, _ScreenSize.zw, d, UNITY_MATRIX_I_VP, UNITY_MATRIX_V);
        float m = lerp(1.0, FomT(GetAbsolutePositionWS(pi.positionWS)), _GF_FomK.x);
        return float4(m, m, m, 1.0);
    }

    // ---- heat haze: hot particles write a wobbling screen offset (quarter size), kept off what stands in front of them
    float4 FragHaze(V2F i) : SV_Target
    {
        int t = (int)(i.info.x + 0.5);
        float age = i.info.y, seed = i.info.z, I = i.info.w;
        float heat = 0.0;
        if (t == 7) heat = saturate(1.0 - age * 2.5) * 0.6;                         // exhaust, near the outlet
        else if (t == 4 || t == 0) heat = saturate(1.0 - age) * 1.0;                 // flame
        else if (t == 10 && i.extra.z > 0.0) heat = saturate(1.0 - age * 1.5) * 0.8; // the fireball
        else if (t == 15) heat = I * i.uv.y * i.uv.y;                                 // behind a shell: strongest right behind it
        else if (t == 17) heat = 0.7 * saturate(1.0 - age) * (1.0 - i.uv.y * 0.5);    // a fire's flame tongue
        if (heat <= 0.0) discard;
        float sceneZ = LinearEyeDepth(LoadCameraDepth(int2(i.positionCS.xy * 4.0)), _ZBufferParams);
        if (i.viewDepth > sceneZ) discard;
        float r = t == 15 || t == 17 ? abs(i.uv.x) : length(i.uv);   // (a trail, a tongue: across it only)
        float w = smoothstep(1.0, 0.3, r) * heat;
        float tt = _TimeParameters.x;
        float2 n = float2(MBNoise(float3(i.uv * 2.5 + seed, tt * 3.0)), MBNoise(float3(i.uv * 2.5 + seed + 7.3, tt * 3.0 + 3.1))) - 0.5;
        float amp = 0.006 / max(i.viewDepth * 0.15, 1.0);   // a few pixels, less far away
        return float4(n * amp * w, w, 0);
    }
    // ---- shock waves: the light path through each cone, its screen gradient = the offset (pixels), added up
    float4 FragShock(V2F i) : SV_Target
    {
        float3 camAbs = GetAbsolutePositionWS(float3(0, 0, 0));
        float3 rd = normalize(i.wpos - camAbs);
        if (i.info2.w > 0.5)
        {
            // a blast wave: how far the view ray passes from the centre against the radius; near the rim the scene behind
            // is pushed out from the centre (where the ray grazes the shell, in front of what is there)
            float3 C = i.extra2.xyz;
            float Rs = i.extra.w, ws = max(i.extra.x * (1.0 + 0.04 * Rs), 0.05);   // (the shell thickens as it goes)
            float3 oc = C - camAbs;
            float tca = dot(oc, rd);
            float b2 = max(dot(oc, oc) - tca * tca, 0.0), b = sqrt(b2);
            float x = (b - Rs) / ws;
            float2 gb = float2(ddx(b), ddy(b));   // (before any discard: across the screen, away from the centre)
            if (abs(x) > 3.0) discard;
            float sZ = LinearEyeDepth(LoadCameraDepth(int2(i.positionCS.xy)), _ZBufferParams);
            float tS = sZ / max(dot(rd, -UNITY_MATRIX_V[2].xyz), 1e-4);
            float hc = sqrt(max(Rs * Rs - b2, 0.0));
            float tHit = tca - hc > 0.0 ? tca - hc : tca + hc;
            if (tHit <= 0.0 || tHit > tS) discard;
            float g = exp(-x * x);
            float age = i.info.y;
            float fadeS = i.info.w * pow(saturate(1.0 - age), 1.5) * saturate(1.0 - tHit / 600.0);
            float2 dirB = gb / max(length(gb), 1e-6);
            float2 offS = clamp(dirB * (-x * g * i.extra.y * fadeS), -24.0, 24.0);
            float edgeS = i.extra.z * fadeS * g * (x > 0.0 ? 0.45 : -1.0);
            return float4(offS, edgeS, 1.0);
        }
        float3 d = normalize(i.info2.xyz);   // the cone's axis, back from the apex
        float3 A = i.extra2.xyz;             // the apex (absolute world)
        float tanT = i.extra.x, Lc = i.extra.y, contrast = i.extra.z, I = i.info.w;
        float cos2 = 1.0 / (1.0 + tanT * tanT);
        float3 co = camAbs - A;
        float kd = dot(rd, d), s0 = dot(co, d);
        // inside the cone: (v.d)^2 >= cos^2 |v|^2 on the side the axis points (v = point - apex)
        float qa = kd * kd - cos2, qb = 2.0 * (kd * s0 - cos2 * dot(rd, co)), qc = s0 * s0 - cos2 * dot(co, co);
        float sceneZ = LinearEyeDepth(LoadCameraDepth(int2(i.positionCS.xy)), _ZBufferParams);
        float tScene = sceneZ / max(dot(rd, -UNITY_MATRIX_V[2].xyz), 1e-4);
        // how far back along the cone this pixel looks (the ray's closest approach to the axis): the shock weakens
        // further back (outside the cone too, so the line just outside it fades the same way)
        float sAx = (s0 - kd * dot(rd, co)) / max(1.0 - kd * kd, 1e-4);
        float wAx = saturate(1.0 - sAx / Lc) * step(-0.5, sAx);
        float path = 0.0;
        float disc = qb * qb - 4.0 * qa * qc;
        if (disc > 0.0 && abs(qa) > 1e-7)
        {
            float sq = sqrt(disc);
            float t1 = (-qb - sq) / (2.0 * qa), t2 = (-qb + sq) / (2.0 * qa);
            float lo = min(t1, t2), hi = max(t1, t2);
            float ta, tb;
            if (qa < 0.0) { ta = lo; tb = hi; }                     // across the cone: inside between the two
            else if (kd > 0.0) { ta = hi; tb = 1e7; }               // along it, the way it opens: inside past the far one
            else { ta = -1e7; tb = lo; }
            // the right one of the two nappes, and the cone's length (0 <= s <= Lc along the axis)
            if (abs(kd) > 1e-6)
            {
                float tA = -s0 / kd, tB = (Lc - s0) / kd;
                ta = max(ta, min(tA, tB)); tb = min(tb, max(tA, tB));
            }
            else if (s0 < 0.0 || s0 > Lc) tb = ta;
            // in front of the camera, not behind what is there - except the shell itself on the axis (its own surface
            // would cut the path and draw its outline)
            float3 hitS = co + rd * tScene;
            bool own = length(hitS - d * dot(hitS, d)) < 0.12 && dot(hitS, d) < 1.5;
            ta = max(ta, 0.0); tb = own ? tb : min(tb, tScene);
            if (tb > ta)
            {
                path = tb - ta;
            }
        }
        // metres per pixel at the cone; the path's change per metre across the screen (sharp at the edges)
        float pw = max(i.viewDepth, 0.1) * 2.0 / max(abs(UNITY_MATRIX_P[1][1]) * _ScreenSize.y, 1.0);
        float2 slope = float2(ddx(path), ddy(path)) / pw;
        float fade = I * saturate(1.0 - i.viewDepth / 600.0);
        fade *= wAx;
        float2 off = clamp(slope * 1.4, -6.0, 6.0) * fade;
        // a shadowgraph's pair of lines: dark just outside the shock, light just inside it
        float edge = contrast * saturate(length(slope) / 6.0) * fade * (path > 0.0 ? -0.6 : 1.0);
        if (dot(off, off) < 1e-4 && abs(edge) < 1e-4) discard;
        return float4(off, edge, 1.0);
    }
    float4 FragShockApply(VF i) : SV_Target
    {
        int2 px = int2(i.positionCS.xy);
        float4 h = LOAD_TEXTURE2D_X(_GF_Shock, px);
        if (h.a < 0.5) discard;
        float2 uv = (float2(px) + 0.5 + h.xy * _GF_ShockK) * _ScreenSize.zw;
        float3 c = SAMPLE_TEXTURE2D_X_LOD(_GF_SceneCopy, s_linear_clamp_sampler, uv * _RTHandleScale.xy, 0).rgb;
        return float4(c * (1.0 - clamp(h.z * _GF_ShockK, -0.6, 0.9)), 1.0);
    }

    float4 FragHazeApply(VF i) : SV_Target
    {
        int2 px = int2(i.positionCS.xy);
        float3 h = LOAD_TEXTURE2D_X(_GF_Haze, px / 4).xyz;
        if (h.z < 1e-3) discard;
        float2 uv = (float2(px) + 0.5) * _ScreenSize.zw + h.xy * _GF_HazeK;
        return float4(SAMPLE_TEXTURE2D_X_LOD(_GF_SceneCopy, s_linear_clamp_sampler, uv * _RTHandleScale.xy, 0).rgb, 1.0);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "HDRenderPipeline" }
        Pass   // 0: particles at full resolution, depth-tested against the scene
        {
            Name "GunFlash"
            ZWrite Off
            ZTest LEqual
            Blend One OneMinusSrcAlpha, Zero One
            Cull Off
            HLSLPROGRAM
                #pragma vertex VertP
                #pragma fragment FragFull
            ENDHLSL
        }
        Pass   // 1: half-size depth
        {
            Name "HalfDepth"
            ZWrite Off ZTest Always Cull Off Blend Off
            HLSLPROGRAM
                #pragma vertex VertFS
                #pragma fragment FragHalfDepth
            ENDHLSL
        }
        Pass   // 2: particles at half resolution: colour premultiplied, alpha = remaining transmittance
        {
            Name "GunFlashHalf"
            ZWrite Off ZTest Always Cull Off
            Blend 0 One OneMinusSrcAlpha, Zero OneMinusSrcAlpha
            Blend 1 One One
            HLSLPROGRAM
                #pragma vertex VertP
                #pragma fragment FragHalf
            ENDHLSL
        }
        Pass   // 3: composite over the scene
        {
            Name "Composite"
            ZWrite Off ZTest Always Cull Off
            Blend One SrcAlpha
            HLSLPROGRAM
                #pragma vertex VertFS
                #pragma fragment FragComposite
            ENDHLSL
        }
        Pass   // 4: Fourier opacity map (two targets, added up)
        {
            Name "FOM"
            ZWrite Off ZTest Always Cull Off
            Blend 0 One One
            Blend 1 One One
            HLSLPROGRAM
                #pragma vertex VertShadow
                #pragma fragment FragShadow
            ENDHLSL
        }
        Pass   // 5: the scene darkened under the particles
        {
            Name "SceneShadow"
            ZWrite Off ZTest Always Cull Off
            Blend DstColor Zero
            HLSLPROGRAM
                #pragma vertex VertFS
                #pragma fragment FragSceneShadow
            ENDHLSL
        }
        Pass   // 6: heat haze offsets (quarter size, added up)
        {
            Name "Haze"
            ZWrite Off ZTest Always Cull Off
            Blend One One
            HLSLPROGRAM
                #pragma vertex VertP
                #pragma fragment FragHaze
            ENDHLSL
        }
        Pass   // 7: the scene read through the haze
        {
            Name "HazeApply"
            ZWrite Off ZTest Always Cull Off
            Blend Off
            HLSLPROGRAM
                #pragma vertex VertFS
                #pragma fragment FragHazeApply
            ENDHLSL
        }
        Pass   // 8: shock-wave offsets (full size, added up)
        {
            Name "Shock"
            ZWrite Off ZTest Always Cull Off
            Blend One One
            HLSLPROGRAM
                #pragma vertex VertP
                #pragma fragment FragShock
            ENDHLSL
        }
        Pass   // 9: the scene read through the shock waves
        {
            Name "ShockApply"
            ZWrite Off ZTest Always Cull Off
            Blend Off
            HLSLPROGRAM
                #pragma vertex VertFS
                #pragma fragment FragShockApply
            ENDHLSL
        }
    }
    Fallback Off
}
