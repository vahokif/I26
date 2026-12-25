using Godot;

namespace I76.Game.Sim;

/// <summary>
/// The smoke layer's part for the rebuilt smoke (SmokeField): the field's parcels are drawn
/// by one model shader into the layer's same targets (optical depths and depth-weighted colours added), for the main view and the
/// mirrors alike. A parcel's young form is a soft sprite (a gaussian profile, noise only modulating its density, no outline cut); from
/// b2 its old form is a gaussian ellipsoid, the optical depth of the view ray through it in closed form (SmokeGauss has the same maths
/// for the tests), the eye or the scene inside it handled by the error function; b3 lights it (albedo, sun, sky, self-shadow, soot).
/// Smoke has no draw distance of its own: a parcel is drawn out to the view's far limit, and one narrower than a layer pixel is
/// widened to it with its smoke kept (so far smoke thins instead of vanishing). The third target takes the tight young smoke's
/// share of each pixel's depth, for the composite's opacity cap (SmokeRules.Capped).
/// </summary>
public partial class SmokeLayer
{
    private static readonly float[] _field = new float[SmokeField.Capacity * SmokeField.Floats];
    private static int _fieldCount;

    /// <summary>The field's parcels for this frame (SmokeField.Fill's layout), for every view.</summary>
    public static void SubmitField(float[] buf, int count)
    {
        lock (Lock)
        {
            count = Math.Min(count, SmokeField.Capacity);
            Array.Copy(buf, _field, count * SmokeField.Floats);
            _fieldCount = count;
        }
    }

    private const string ModelVert = """
        #version 450
        layout(set = 0, binding = 0, std140) uniform U {
            mat4 view; mat4 proj; mat4 invproj; mat4 invview; mat4 cab_inv;
            vec4 cab_half; vec4 sun_light; vec4 screen;
            vec4 lcount; vec4 lights[48];
            vec4 smoke_sun; vec4 smoke_amb;
        } u;
        layout(set = 0, binding = 1, std430) readonly buffer P { vec4 d[]; } p;
        // model: x the model (1 a, 2 b2, 3 b3), z, w where the smoke ends (the view's far limit, m) and where it begins to thin toward it
        // nscreen: xy a layer pixel in uv, z the least size of a parcel in layer pixels, w the layer's height in pixels
        // tune: the old smoke's wisps, the young smoke's billows, the light's gain, the self-shadow's; tight: the sizes (m) a parcel is tight up to and expanded from
        layout(set = 0, binding = 5, std140) uniform N { vec4 model; vec4 nscreen; vec4 tune; vec4 tight; } n;
        layout(location = 0) flat out vec4 v_a;
        layout(location = 1) flat out vec4 v_b;
        layout(location = 2) flat out vec4 v_c;
        layout(location = 3) flat out vec4 v_t;
        layout(location = 4) flat out vec4 v_e;
        layout(location = 5) flat out vec3 v_up;
        layout(location = 6) flat out vec3 v_lit;
        layout(location = 7) flat out vec4 v_w;
        const float K = 2.0;        // SmokeField.Reach
        const float INSIDE = 1.2;   // SmokeField.Inside
        // the lamps' light scattered by the smoke at this point (the legacy shader's)
        vec3 scatter(vec3 w, vec3 cam) {
            vec3 sum = vec3(0.0);
            vec3 toc = normalize(cam - w);
            for (int i = 0; i < int(u.lcount.x); i++) {
                vec4 a = u.lights[i * 3], b = u.lights[i * 3 + 1], c = u.lights[i * 3 + 2];
                vec3 d = w - a.xyz;
                float dist = max(length(d), 0.3);
                if (dist >= a.w) continue;
                vec3 dir = d / dist;
                float att = pow(1.0 - dist / a.w, c.w) * (a.w > 0.0 ? 1.0 : 0.0);
                if (b.w > 0.0) {
                    float ang = acos(clamp(dot(dir, b.xyz), -1.0, 1.0));
                    att *= pow(clamp(1.0 - ang / b.w, 0.0, 1.0), 0.7);
                }
                const float g = 0.55;
                float cs = dot(dir, toc);
                float f = (1.0 - g * g) / pow(1.0 + g * g - 2.0 * g * cs, 1.5) / ((1.0 - g * g) / pow(1.0 - g, 3.0));
                sum += vec3(c.xyz) * att * (0.12 + f);
            }
            return sum;
        }
        void main() {
            int i = gl_InstanceIndex;
            vec4 a = p.d[i * 5], b = p.d[i * 5 + 1], c = p.d[i * 5 + 2], t = p.d[i * 5 + 3], st = p.d[i * 5 + 4];
            vec2 k = vec2(float(gl_VertexIndex & 1), float(gl_VertexIndex >> 1)) * 2.0 - 1.0;
            vec3 cv = (u.view * vec4(a.xyz, 1.0)).xyz;
            vec3 up = normalize((u.view * vec4(0.0, 1.0, 0.0, 0.0)).xyz);
            float dist = length(cv), old = c.y;
            // a parcel narrower than a layer pixel is drawn a pixel wide with its smoke kept: far smoke thins, it does not vanish
            float least = n.nscreen.z * dist * 2.0 / (abs(u.proj[1][1]) * n.nscreen.w);
            float sh = max(a.w, least), sv = max(b.x, least);
            // the ellipsoid's reach along the view's right and up
            float er = sqrt(sh * sh * (1.0 - up.x * up.x) + sv * sv * up.x * up.x);
            float eu = sqrt(sh * sh * (1.0 - up.y * up.y) + sv * sv * up.y * up.y);
            // a young parcel born of a moving source is stretched along that motion (SmokeRules.Stretch): across the view its sprite is
            // an ellipse, its sizes squared those of the round one plus the stretch's part across the view. v_w takes the offset in
            // the sprite's plane to the ellipse's own measure (the inverse of the covariance's Cholesky factor) and its area
            vec2 ax = (u.view * vec4(st.xyz, 0.0)).xy;
            float sxx = er * er + ax.x * ax.x, syy = eu * eu + ax.y * ax.y, sxy = ax.x * ax.y;
            float l00 = sqrt(sxx), l10 = sxy / l00, l11 = sqrt(max(syy - l10 * l10, 1e-8));
            v_w = vec4(1.0 / l00, l10, 1.0 / l11, l00 * l11);
            float reach = K * max(sh, sv);
            float mass = b.y * (1.0 - smoothstep(n.model.w, n.model.z, dist));
            float tight = 1.0 - smoothstep(n.tight.x, n.tight.y, a.w);
            v_a = vec4(cv, sh); v_b = vec4(sv, mass, b.z, b.w); v_c = vec4(c.x, old, c.z, c.w); v_t = vec4(t.rgb, t.w); v_e = vec4(er, eu, tight, 0.0); v_up = up;
            v_lit = u.lcount.x > 0.0 ? scatter(a.xyz, u.invview[3].xyz) : vec3(0.0);
            if (mass <= 0.0) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); return; }
            if (old > 0.0 && dist < INSIDE * reach) { gl_Position = vec4(k, 0.5, 1.0); return; }   // the eye in or by the blob: the whole screen
            if (-cv.z < 0.2) { gl_Position = vec4(2.0, 2.0, 2.0, 1.0); return; }
            if (old > 0.0) {
                // a blob's quad is its outline as the eye sees it and no more (every fragment of it costs): along each screen axis the
                // tangents from the eye to a sphere of the blob's reach there (sideways its width; upward its height as seen, and what
                // its depth adds above or below the eye's level for a flat one)
                float z = -cv.z;
                vec2 R = vec2(K * sh, K * eu + abs(cv.y) * K * max(sh - eu, 0.0) / max(z - K * sh, 0.05 * z));
                if (z <= 1.05 * max(R.x, R.y)) { gl_Position = vec4(k, 0.5, 1.0); return; }
                vec2 den = vec2(z * z) - R * R, root = R * sqrt(max(cv.xy * cv.xy + den, 0.0));
                vec2 edge = (cv.xy * z + k * root) / den;   // x / z and y / z of the outline's edges
                gl_Position = u.proj * vec4(edge, -1.0, 1.0);
                return;
            }
            vec3 vp = cv;
            vp.xy += k * K * vec2(sqrt(sxx), sqrt(syy));
            gl_Position = u.proj * vec4(vp, 1.0);
        }
        """;

    private const string ModelFrag = """
        #version 450
        layout(set = 0, binding = 0, std140) uniform U {
            mat4 view; mat4 proj; mat4 invproj; mat4 invview; mat4 cab_inv;
            vec4 cab_half; vec4 sun_light; vec4 screen;
            vec4 lcount; vec4 lights[48];
            vec4 smoke_sun; vec4 smoke_amb;
        } u;
        layout(set = 0, binding = 5, std140) uniform N { vec4 model; vec4 nscreen; vec4 tune; vec4 tight; } n;
        layout(set = 0, binding = 2) uniform sampler2D noise_tex;
        // the scene's distance per pixel of this target (the depth pass)
        layout(set = 0, binding = 4) uniform sampler2D dist_tex;
        layout(location = 0) flat in vec4 v_a;
        layout(location = 1) flat in vec4 v_b;
        layout(location = 2) flat in vec4 v_c;
        layout(location = 3) flat in vec4 v_t;
        layout(location = 4) flat in vec4 v_e;
        layout(location = 5) flat in vec3 v_up;
        layout(location = 6) flat in vec3 v_lit;
        layout(location = 7) flat in vec4 v_w;
        layout(location = 0) out vec4 o0;
        layout(location = 1) out vec4 o1;
        layout(location = 2) out vec4 o2;
        const float K = 2.0;
        // the error function (SmokeGauss.Erf)
        float erf_(float x) {
            float x2 = x * x;
            return sign(x) * sqrt(1.0 - exp(-x2 * (1.27324 + 0.147 * x2) / (1.0 + 0.147 * x2)));
        }
        void main() {
            vec3 cv = v_a.xyz;
            float sh = v_a.w, sv = v_b.x, mass = v_b.y, detail = v_b.z, seed = v_b.w;
            float alb = v_c.x, old = v_c.y, soot = v_c.z, age = v_c.w, er = v_e.x, eu = v_e.y;
            vec2 suv = gl_FragCoord.xy * n.nscreen.xy;
            vec4 ray = u.invproj * vec4(suv * 2.0 - 1.0, 0.5, 1.0);
            vec3 dir = normalize(ray.xyz / ray.w);
            float scene = texelFetch(dist_tex, ivec2(gl_FragCoord.xy), 0).r;
            // from the cockpit the smoke starts where the sight line leaves the cab's box (the windscreen's foot ahead, so the car's own
            // smoke over the hood shows, and none is drawn inside the cab)
            float t0 = 0.3;
            if (u.cab_half.x > 0.0) {
                vec3 ro = (u.cab_inv * vec4(u.invview[3].xyz, 1.0)).xyz, rdw = (u.cab_inv * vec4(mat3(u.invview) * dir, 0.0)).xyz;
                vec3 inv = 1.0 / (abs(rdw) + 1e-6) * sign(rdw + 1e-9);
                vec3 ta = (-u.cab_half.xyz - ro) * inv, tb = (u.cab_half.xyz - ro) * inv;
                vec3 tmin = min(ta, tb), tmax = max(ta, tb);
                float enter = max(tmin.x, max(tmin.y, tmin.z)), leave = min(tmax.x, min(tmax.y, tmax.z));
                if (enter < 0.0 && leave > 0.0) t0 = max(t0, leave + 0.1);
            }
            float t1 = min(scene / max(-dir.z, 1e-3), 20000.0);
            // where the ray meets the parcel's own plane across the view, in its sizes: the sprite's place
            vec2 dp = dir.xy * (cv.z / min(dir.z, -1e-3)) - cv.xy;
            float qx = dp.x * v_w.x;
            vec2 q = cv.z < -0.2 ? vec2(qx, (dp.y - v_w.y * qx) * v_w.z) : vec2(9.0);   // (a stretched sprite's ellipse: v_w)
            if (old <= 0.0 && dot(q, q) >= K * K) discard;   // outside a young sprite: nothing more to work out
            // the old form: the optical depth of the ray through the gaussian ellipsoid (SmokeGauss.Tau)
            vec3 o = -cv;
            float e = sh * sh / (sv * sv) - 1.0, ih2 = 1.0 / (sh * sh), rho0 = mass / (5.5683279 * sh * sh * sv);
            float tauB = 0.0, nearB = 0.0, whole = 0.0, ts = 0.0, sa = 1.0;
            vec2 qn = q;
            vec3 at = dir * (cv.z / min(dir.z, -1e-3));   // the point of the smoke this pixel shows (view space): on the sprite's plane, or the ray's nearest to the blob's centre
            {
                float du = dot(dir, v_up), ou = dot(o, v_up);
                float A = (1.0 + du * du * e) * ih2, B = (dot(o, dir) + ou * du * e) * ih2;
                sa = sqrt(A); ts = -B / A;
                vec3 pr = o + dir * ts;   // the ray's nearest point to the centre
                float pu = dot(pr, v_up);
                float r2 = (dot(pr, pr) + pu * pu * e) * ih2;   // how far the ray passes the centre, in the blob's sizes squared
                if (old >= 1.0 && r2 >= K * K) discard;
                // the blob ends at its reach (as its quad does): eased out over the last of it, where it holds a fiftieth of its depth
                whole = rho0 * exp(-r2) * 1.7724539 / sa * (1.0 - smoothstep(0.7 * K * K, K * K, r2));
                float e0 = erf_(sa * (t0 - ts));
                tauB = 0.5 * whole * max(erf_(sa * (t1 - ts)) - e0, 0.0);
                nearB = 0.5 * whole * max(erf_(sa * (min(t1, 6.0) - ts)) - e0, 0.0);
                vec3 pb = o + dir * clamp(ts, t0, t1);
                qn = mix(q, pb.xy / vec2(er, eu), old);
                at = mix(at, pb + cv, old);
            }
            // the noise: a low-contrast modulation of the density, in the parcel's own sizes (so it grows with it); a young parcel's billows deeper
            float ang = seed * 6.2832;
            vec2 r = mat2(vec2(cos(ang), sin(ang)), vec2(-sin(ang), cos(ang))) * qn;
            // (read only where they show: a young parcel's billows, an old one's wisps)
            float n1 = 0.5, n2 = 0.5;
            if (detail > 0.002) {
                n1 = textureLod(noise_tex, r * 0.07 + seed * 17.0 + vec2(0.0, age * 0.02), 0.0).r;
                n2 = textureLod(noise_tex, r * 0.26 - seed * 9.0, 0.0).g;
            }
            float billow = min(detail * n.tune.y, 1.0);
            float mod_ = mix(1.0, 0.35 + 1.3 * n1, billow) * mix(1.0, 0.6 + 0.8 * n2, billow);
            // old smoke: wisps fixed in the still air, the one pattern for every parcel of a size (so overlapping parcels show it, not
            // their average), its scale the parcel's own (between two octaves as it grows)
            // (none on a narrow parcel: a trail a metre wide showed the pattern as a regular diagonal hatch; all of it from 4 m)
            float wisp = n.tune.x * (1.0 - detail) * smoothstep(1.0, 4.0, sh);
            if (wisp > 0.01) {
                vec3 wp = (u.invview * vec4(at, 1.0)).xyz;
                float lv = log2(max(sh, 0.25)), l0 = floor(lv);
                vec2 wuv = (wp.xz + wp.y * vec2(0.37, 0.61)) / (exp2(l0) * 6.0);
                float wn = mix(textureLod(noise_tex, wuv, 0.0).r, textureLod(noise_tex, wuv * 0.5 + 0.31, 0.0).r, lv - l0);
                mod_ *= mix(1.0, 0.2 + 1.6 * smoothstep(0.28, 0.72, wn), wisp);
            }
            // the young form: a soft sprite, its smoke over its area, lumpy while young, soft against the scene
            float tauS = 0.0, dz = -cv.z;
            if (old < 1.0 && cv.z < -0.2) {
                float qq = dot(q, q);
                float q2 = qq * max(1.0 + billow * ((n1 - 0.5) * 3.2 + (n2 - 0.5) * 1.4), 0.25);
                // a young puff is fuller and firmer at its rim than a gaussian (exp(-r^4) at birth), its smoke the same (the profile's area: pi Gamma(1 + 1/p))
                tauS = mass / (3.14159265 * (1.0 - 0.114 * detail) * v_w.w) * exp(-pow(q2, 1.0 + detail)) * (1.0 - smoothstep(0.7 * K * K, K * K, qq));
                // the sprite stands for a puff as deep as it is wide: the share of it nearer than the scene's surface shows (half when its
                // centre is at the surface, nearly all a size in front, nearly none a size behind), so a wheel hides the smoke behind
                // it and smoke in front of the wheel covers it
                tauS *= (0.5 + 0.5 * erf_((scene - dz) / max(er, 0.05))) * smoothstep(t0, t0 + 0.4 + 1.5 * er, dz);
            }
            float tau = mix(tauS, tauB, old) * mod_;
            if (tau < 0.0004) discard;
            // its colour: what a thick smoke of its albedo sends back, lit by the sun and the sky
            float rr = sqrt(1.0 - clamp(alb, 0.0, 0.999));
            vec3 back = (1.0 - rr) / (1.0 + rr) * v_t.rgb * (0.85 + 0.3 * n1);
            vec3 sunv = normalize(u.sun_light.xyz);
            float rq = min(length(qn) / 1.6, 1.0);
            float hs = dot(normalize(vec3(qn / 1.6, sqrt(max(1.0 - rq * rq, 0.05))) + vec3((n1 - 0.5) * 0.5)), sunv) * 0.5 + 0.5;
            vec3 sun = (u.smoke_sun.w > 0.0 ? u.smoke_sun.rgb : vec3(u.sun_light.w)) * n.tune.z;
            vec3 amb = (u.smoke_sun.w > 0.0 ? u.smoke_amb.rgb : vec3(u.sun_light.w)) * n.tune.z;
            vec3 col;
            {
                // the sun through the blob to the point the eye mostly sees (a little before the ray's densest point in thick smoke)
                float inward = clamp(0.45 * log(1.0 + whole), 0.0, 1.3);
                vec3 ps = o + dir * clamp(ts - inward / sa, t0, t1);
                float su = dot(sunv, v_up), pu = dot(ps, v_up);
                float As = (1.0 + su * su * e) * ih2, Bs = (dot(ps, sunv) + pu * su * e) * ih2, sas = sqrt(As);
                vec3 pn = ps - sunv * (Bs / As);
                float pnu = dot(pn, v_up);
                float tauSun = rho0 * exp(-(dot(pn, pn) + pnu * pnu * e) * ih2) * 0.8862269 / sas * (1.0 - erf_(Bs / sas));
                float shadow = mix(exp(-tauSun * n.tune.w), 1.0, 0.15 + 0.3 * alb);   // light scattered again fills a pale smoke's shade
                const float g = 0.3;
                float hg = (1.0 - g * g) / pow(1.0 + g * g - 2.0 * g * dot(sunv, dir), 1.5);
                float young = mix(1.0, 0.45 + 1.1 * hs * hs, detail);
                col = back * (sun * mix(1.0, hg, 0.6) * shadow * young * 0.75 + amb * 0.75 * mix(0.6, 1.0, exp(-0.6 * tauSun)));
            }
            col += (1.0 - rr) / (1.0 + rr) * v_t.rgb * v_lit;
            float dist = mix(dz, clamp(ts, t0, t1) * -dir.z, old);
            float near = mix(tauS * (1.0 - smoothstep(3.0, 8.0, dz)), nearB, old) * mod_;
            o0 = vec4(col * tau, tau);
            o1 = vec4(dist * tau * 0.015625, near, tau * soot, tau);
            o2 = vec4(tau * v_e.z, 0.0, 0.0, 0.0);   // the tight young smoke's share, for the composite's cap
        }
        """;

    private static Rid _mShader, _mPipeline;
    private static long _mFormat = -1;
    private static bool _modelFailed, _modelTold;
    private static readonly float[] _fieldFlat = new float[SmokeField.Capacity * SmokeField.Floats];
    private static readonly byte[] _fieldBytes = new byte[SmokeField.Capacity * SmokeField.Floats * 4];
    private static readonly float[] NUbo = new float[16];
    private static readonly byte[] _nBytes = new byte[64];

    private static int TakeField()
    {
        if (_modelFailed) return 0;
        lock (Lock)
        {
            Array.Copy(_field, _fieldFlat, _fieldCount * SmokeField.Floats);
            return _fieldCount;
        }
    }

    private static Rid Compile(RenderingDevice rd, string vert, string frag, string what)
    {
        var spirv = rd.ShaderCompileSpirVFromSource(new RDShaderSource { Language = RenderingDevice.ShaderLanguage.Glsl, SourceVertex = vert, SourceFragment = frag });
        string error = $"{spirv.CompileErrorVertex} {spirv.CompileErrorFragment}".Trim();
        Rid made = error.Length == 0 ? rd.ShaderCreateFromSpirV(spirv) : default;
        if (!made.IsValid) GD.PrintErr($"smoke layer: ERROR the {what} shader was not made: {(error.Length > 0 ? error : "the backend refused it")}");
        return made;
    }

    private static RDPipelineColorBlendState Adding()
    {
        var blend = new RDPipelineColorBlendState();
        for (int i = 0; i < 3; i++)
            blend.Attachments.Add(new RDPipelineColorBlendStateAttachment
            {
                EnableBlend = true,
                SrcColorBlendFactor = RenderingDevice.BlendFactor.One, DstColorBlendFactor = RenderingDevice.BlendFactor.One, ColorBlendOp = RenderingDevice.BlendOperation.Add,
                SrcAlphaBlendFactor = RenderingDevice.BlendFactor.One, DstAlphaBlendFactor = RenderingDevice.BlendFactor.One, AlphaBlendOp = RenderingDevice.BlendOperation.Add,
            });
        return blend;
    }

    /// <summary>The model's shaders, pipelines, buffers and uniform sets for a view, the parcels uploaded. False: nothing of the field can be drawn.</summary>
    private static bool FieldReady(RenderingDevice rd, View v, Vector2I size, float far, int count)
    {
        if (_modelFailed) return false;
        if (!_mShader.IsValid)
        {
            _mShader = Compile(rd, ModelVert, ModelFrag, "model");
            if (!_mShader.IsValid) { _modelFailed = true; return false; }
        }
        if (_mFormat != _fbFormat || !_mPipeline.IsValid)
        {
            if (_mPipeline.IsValid) rd.FreeRid(_mPipeline);
            _mPipeline = rd.RenderPipelineCreate(_mShader, _fbFormat, -1, RenderingDevice.RenderPrimitive.TriangleStrips, new RDPipelineRasterizationState(), new RDPipelineMultisampleState(), new RDPipelineDepthStencilState(), Adding());
            _mFormat = _fbFormat;
            if (!_mPipeline.IsValid) { _modelFailed = true; GD.PrintErr("smoke layer: ERROR no pipeline for the model shader"); return false; }
        }
        if (!v.MSsbo.IsValid)
        {
            v.MSsbo = rd.StorageBufferCreate((uint)(SmokeField.Capacity * SmokeField.Floats * 4));
            v.NUbo = rd.UniformBufferCreate(64);
        }
        System.Buffer.BlockCopy(_fieldFlat, 0, _fieldBytes, 0, count * SmokeField.Floats * 4);
        rd.BufferUpdate(v.MSsbo, 0, (uint)(count * SmokeField.Floats * 4), _fieldBytes);
        WriteN(rd, v.NUbo, size, far);
        var noise = RenderingServer.TextureGetRdTexture(DamageSmoke.Noise.GetRid());
        if (!v.MSet.IsValid || v.MSetDist != v.D || v.MSetNoise != noise || !rd.UniformSetIsValid(v.MSet))
        {
            if (v.MSet.IsValid && rd.UniformSetIsValid(v.MSet)) rd.FreeRid(v.MSet);
            v.MSetDist = v.D; v.MSetNoise = noise;
            v.MSet = rd.UniformSetCreate([Buf(0, RenderingDevice.UniformType.UniformBuffer, v.Ubo), Buf(1, RenderingDevice.UniformType.StorageBuffer, v.MSsbo), Tex(2, _noiseSampler, noise), Tex(4, _sampler, v.D), Buf(5, RenderingDevice.UniformType.UniformBuffer, v.NUbo)], _mShader, 0);
        }
        if (!v.MSet.IsValid || !rd.UniformSetIsValid(v.MSet)) { Told("no uniform set for the model shader"); return false; }
        return true;
    }

    private static void Told(string what)
    {
        if (_modelTold) return;
        _modelTold = true;
        GD.PrintErr($"smoke layer: ERROR {what}; the field is not drawn");
    }

    private static void WriteN(RenderingDevice rd, Rid buffer, Vector2I size, float far)
    {
        // where the smoke ends: the view's far limit, thinning over the last of it; under the scene's distance fog, with the fog
        var (begin, end) = SmokeFar.Fade(far, FogRange);
        NUbo[0] = 0f; NUbo[1] = 0f; NUbo[2] = end; NUbo[3] = begin;
        NUbo[4] = 1f / size.X; NUbo[5] = 1f / size.Y; NUbo[6] = SmokeFar.LeastPixels; NUbo[7] = size.Y;
        NUbo[8] = SmokeRules.Wisps; NUbo[9] = SmokeRules.Billow; NUbo[10] = SmokeRules.Light; NUbo[11] = SmokeRules.Shadow;
        NUbo[12] = SmokeRules.TightLo; NUbo[13] = SmokeRules.TightHi;
        System.Buffer.BlockCopy(NUbo, 0, _nBytes, 0, 64);
        rd.BufferUpdate(buffer, 0, 64, _nBytes);
    }

    /// <summary>The scene's distance fog (begin, end; metres) while the modern look has one (Visibility Range other than Far), set by the game each frame; null: none.</summary>
    public static (float Begin, float End)? FogRange { get; set; }

    /// <summary>The field's parcels into the layer's targets (within its draw list).</summary>
    private static void FieldDraw(RenderingDevice rd, long dl, View v, int count)
    {
        rd.DrawListBindRenderPipeline(dl, _mPipeline);
        rd.DrawListBindUniformSet(dl, v.MSet, 0);
        rd.DrawListDraw(dl, false, (uint)count, 4);
    }
}

/// <summary>
/// How far smoke is drawn (the rebuilt smoke): to the view's own far limit and no nearer, so smoke never appears as the car nears
/// it. It thins over the last twentieth of that limit (where the scene's own geometry ends); with the scene's distance fog on
/// (Visibility Range other than Far) it thins through the fog's second half instead, as the scene goes into the fog. A parcel
/// narrower than <see cref="LeastPixels"/> layer pixels is drawn that wide with its smoke kept.
/// </summary>
public static class SmokeFar
{
    public const float LeastPixels = 0.6f;

    /// <summary>Where smoke begins to thin and where it ends (metres from the eye), for a view of far limit <paramref name="far"/> and the scene's fog range, if any.</summary>
    public static (float Begin, float End) Fade(float far, (float Begin, float End)? fog) =>
        fog is { } f && f.End < far ? (f.Begin + 0.5f * (f.End - f.Begin), f.End) : (0.95f * far, far);

    /// <summary>The size a parcel is drawn at: its own, but not under <see cref="LeastPixels"/> of a layer pixel at its distance (a layer <paramref name="height"/> pixels high, the view's vertical half-angle's tangent <paramref name="tanHalf"/>).</summary>
    public static float Drawn(float size, float dist, float tanHalf, float height) => MathF.Max(size, LeastPixels * dist * 2f * tanHalf / height);
}
