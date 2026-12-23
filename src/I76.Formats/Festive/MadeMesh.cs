using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace I76.Formats.Festive;

/// <summary>A flat colour of a made mesh's faces.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public Rgb Shade(float k) => new((byte)Math.Clamp(R * k, 0, 255), (byte)Math.Clamp(G * k, 0, 255), (byte)Math.Clamp(B * k, 0, 255));
    public Rgb Mix(Rgb o, float t) => new((byte)(R + (o.R - R) * t), (byte)(G + (o.G - G) * t), (byte)(B + (o.B - B) * t));
}

/// <summary>
/// A mesh drawn by code and written as the game's own .GEO (docs/formats/geo-mesh.md): flat-coloured, untextured faces with vertex
/// normals, in the engine's frame (+X right, +Y up, +Z forward). Every platform makes the same bytes (<see cref="DetMath"/>): the
/// simulation takes a car's bounds from them.
/// </summary>
public sealed class MadeMesh
{
    private readonly record struct Corner(Vector3 P, Vector3 N);
    private readonly record struct Face(Rgb Colour, int[] Corners, Vector3 N);

    private readonly List<Corner> _corners = [];
    private readonly Dictionary<Corner, int> _index = [];
    private readonly List<Face> _faces = [];

    public int FaceCount => _faces.Count;
    public IEnumerable<Vector3> Points => _corners.Select(c => c.P);

    private int Add(Vector3 p, Vector3 n)
    {
        var c = new Corner(p, n);
        if (!_index.TryGetValue(c, out int i)) { _index[c] = i = _corners.Count; _corners.Add(c); }
        return i;
    }

    private static Vector3 Unit(Vector3 v) => v.LengthSquared() > 1e-12f ? v / v.Length() : Vector3.UnitY;

    /// <summary>A polygon's normal by its area (Newell), right-handed over the corners as given.</summary>
    private static Vector3 AreaNormal(ReadOnlySpan<Vector3> p)
    {
        Vector3 n = default;
        for (int i = 0; i < p.Length; i++)
        {
            var a = p[i]; var b = p[(i + 1) % p.Length];
            n += new Vector3((a.Y - b.Y) * (a.Z + b.Z), (a.Z - b.Z) * (a.X + b.X), (a.X - b.X) * (a.Y + b.Y));
        }
        return n;
    }

    /// <summary>A polygon facing <paramref name="outward"/> (a rough direction), its corners' normals its own or the ones given.</summary>
    public void Poly(Rgb colour, Vector3 outward, Vector3[] p, Vector3[]? normals = null)
    {
        var n = AreaNormal(p);
        if (n.LengthSquared() < 1e-14f) return;
        n = Unit(n);
        bool outFacing = Vector3.Dot(n, outward) > 0;
        if (!outFacing) n = DetMath.Neg(n);
        var ids = new int[p.Length];
        // the format's face order runs the other way round the outward normal
        for (int i = 0; i < p.Length; i++)
        {
            int k = outFacing ? p.Length - 1 - i : i;
            ids[i] = Add(p[k], normals is null ? n : normals[k]);
        }
        _faces.Add(new Face(colour, ids, n));
    }

    public void Quad(Rgb c, Vector3 outward, Vector3 a, Vector3 b, Vector3 d, Vector3 e) => Poly(c, outward, [a, b, d, e]);

    /// <summary>
    /// A sheet of points, rows by columns, smooth: each cell faces away from (or, <paramref name="inside"/>, toward) its row's <paramref name="core"/> point.
    /// The colour is each cell's by row and column.
    /// </summary>
    public void Sheet(Vector3[][] rows, Func<int, int, Rgb> colour, Func<int, Vector3> core, bool inside = false, bool closed = false, bool flat = false)
    {
        int nr = rows.Length, nc = rows[0].Length, cells = closed ? nc : nc - 1;
        var sum = new Vector3[nr, nc];
        var dirs = new Vector3[nr, cells];
        for (int r = 0; r + 1 < nr; r++)
            for (int c = 0; c < cells; c++)
            {
                int d = (c + 1) % nc;
                Vector3[] q = [rows[r][c], rows[r][d], rows[r + 1][d], rows[r + 1][c]];
                var n = AreaNormal(q);
                var mid = (q[0] + q[1] + q[2] + q[3]) * 0.25f;
                var away = mid - (core(r) + core(r + 1)) * 0.5f;
                if (Vector3.Dot(n, away) < 0 != inside) n = DetMath.Neg(n);
                dirs[r, c] = n;
                foreach (var (i, j) in new[] { (r, c), (r, d), (r + 1, d), (r + 1, c) }) sum[i, j] += n;
            }
        for (int r = 0; r + 1 < nr; r++)
            for (int c = 0; c < cells; c++)
            {
                int d = (c + 1) % nc;
                Vector3[] q = [rows[r][c], rows[r][d], rows[r + 1][d], rows[r + 1][c]];
                Vector3[]? ns = flat ? null : [Unit(sum[r, c]), Unit(sum[r, d]), Unit(sum[r + 1, d]), Unit(sum[r + 1, c])];
                if (dirs[r, c].LengthSquared() > 1e-14f) Poly(colour(r, c), dirs[r, c], q, ns);
            }
    }

    /// <summary>A box about <paramref name="c"/> with half extents <paramref name="h"/> along the axes given (the frame's own without).</summary>
    public void Box(Rgb colour, Vector3 c, Vector3 h, Vector3? right = null, Vector3? up = null, Rgb? top = null)
    {
        var x = Unit(right ?? Vector3.UnitX); var y = Unit(up ?? Vector3.UnitY); var z = Vector3.Cross(x, y);
        Vector3 P(int i, int j, int k) => c + x * (h.X * i) + y * (h.Y * j) + z * (h.Z * k);
        Quad(colour, x, P(1, -1, -1), P(1, 1, -1), P(1, 1, 1), P(1, -1, 1));
        Quad(colour, DetMath.Neg(x), P(-1, -1, -1), P(-1, 1, -1), P(-1, 1, 1), P(-1, -1, 1));
        Quad(top ?? colour, y, P(-1, 1, -1), P(1, 1, -1), P(1, 1, 1), P(-1, 1, 1));
        Quad(colour, DetMath.Neg(y), P(-1, -1, -1), P(1, -1, -1), P(1, -1, 1), P(-1, -1, 1));
        Quad(colour, z, P(-1, -1, 1), P(1, -1, 1), P(1, 1, 1), P(-1, 1, 1));
        Quad(colour, DetMath.Neg(z), P(-1, -1, -1), P(1, -1, -1), P(1, 1, -1), P(-1, 1, -1));
    }

    /// <summary>
    /// A ball about <paramref name="c"/>, stretched to <paramref name="r"/> along its axes (<paramref name="forward"/> its long one, +Z without), smooth. The colour is
    /// by how far along and how high a cell lies (each −1..1).
    /// </summary>
    public void Ball(Vector3 c, Vector3 r, Func<float, float, Rgb> colour, int around = 10, int along = 6, Vector3? forward = null)
    {
        var z = Unit(forward ?? Vector3.UnitZ);
        var x = MathF.Abs(z.Y) > 0.99f ? Vector3.UnitX : Unit(Vector3.Cross(Vector3.UnitY, z));
        var y = Vector3.Cross(z, x);
        Vector3 At(int i, int j, out Vector3 n)
        {
            var (sa, ca) = DetMath.SinCos(MathF.PI * i / along);
            var (sb, cb) = DetMath.SinCos(2 * MathF.PI * j / around);
            if (i == 0 || i == along) sa = 0;
            n = Unit(x * (sa * cb / r.X) + y * (sa * sb / r.Y) + z * (-ca / r.Z));
            return c + x * (sa * cb * r.X) + y * (sa * sb * r.Y) + z * (-ca * r.Z);
        }
        for (int i = 0; i < along; i++)
            for (int j = 0; j < around; j++)
            {
                int k = (j + 1) % around;
                var a = At(i, j, out var na); var b = At(i, k, out var nb); var d = At(i + 1, k, out var nd); var e = At(i + 1, j, out var ne);
                var mid = (a + b + d + e) * 0.25f - c;
                float h = DetMath.Sin(2 * MathF.PI * (j + 0.5f) / around) * DetMath.Sin(MathF.PI * (i + 0.5f) / along);
                var col = colour(-DetMath.Cos(MathF.PI * (i + 0.5f) / along), h);
                if (i == 0) Poly(col, mid, [a, d, e], [na, nd, ne]);
                else if (i == along - 1) Poly(col, mid, [a, b, d], [na, nb, nd]);
                else Poly(col, mid, [a, b, d, e], [na, nb, nd, ne]);
            }
    }

    public void Ball(Vector3 c, Vector3 r, Rgb colour, int around = 10, int along = 6, Vector3? forward = null) => Ball(c, r, (_, _) => colour, around, along, forward);

    /// <summary>A tube along a path, round or squashed (<paramref name="flat"/> the height against the width), its radius by the point, both ends closed.</summary>
    public void Tube(Vector3[] path, Func<int, float> radius, Func<int, Rgb> colour, int sides = 6, float flat = 1f, bool caps = true)
    {
        int n = path.Length;
        var rows = new Vector3[n][];
        Vector3 side = default;
        for (int i = 0; i < n; i++)
        {
            var t = Unit(path[Math.Min(i + 1, n - 1)] - path[Math.Max(i - 1, 0)]);
            if (i == 0) side = MathF.Abs(t.X) < 0.9f ? Unit(Vector3.Cross(Vector3.Cross(t, Vector3.UnitX), t)) : Unit(Vector3.Cross(Vector3.Cross(t, Vector3.UnitZ), t));
            else side = Unit(side - t * Vector3.Dot(side, t));
            var up = Vector3.Cross(t, side);
            rows[i] = new Vector3[sides];
            for (int k = 0; k < sides; k++)
            {
                var (s, c) = DetMath.SinCos(2 * MathF.PI * (k + 0.5f) / sides);
                rows[i][k] = path[i] + side * (c * radius(i)) + up * (s * radius(i) * flat);
            }
        }
        Sheet(rows, (r, _) => colour(r), r => path[r], closed: true);
        if (!caps) return;
        Poly(colour(0), path[0] - path[1], rows[0]);
        Poly(colour(n - 1), path[n - 1] - path[n - 2], rows[n - 1]);
    }

    public void Tube(Rgb colour, float radius, params Vector3[] path) => Tube(path, _ => radius, _ => colour);

    /// <summary>
    /// The mesh knocked about: every point moved up to <paramref name="amount"/> metres (a hash of where it is, so that parts still meet) and the
    /// faces sooted by <paramref name="soot"/> (0..1), some more than others.
    /// </summary>
    public MadeMesh Battered(float amount, float soot)
    {
        static uint Hash(Vector3 p, uint s)
        {
            uint h = 2166136261 ^ s;
            foreach (int v in new[] { (int)MathF.Round(p.X * 200), (int)MathF.Round(p.Y * 200), (int)MathF.Round(p.Z * 200) }) { h = (h ^ (uint)v) * 16777619; h ^= h >> 13; }
            return (h * 1274126177u) >> 16;
        }
        static float Off(Vector3 p, uint s) => Hash(p, s) / 32767.5f - 1f;
        var o = new MadeMesh();
        Vector3 Moved(Vector3 p) => p + new Vector3(Off(p, 1), Off(p, 2), Off(p, 3)) * amount;
        foreach (var f in _faces)
        {
            var pts = f.Corners.Select(i => Moved(_corners[i].P)).ToArray();
            // (four depths of soot: each colour is a material)
            float k = 1 - soot * (0.55f + 0.15f * (Hash(_corners[f.Corners[0]].P, 7) >> 14));
            o.Poly(f.Colour.Shade(k), f.N, pts, [.. f.Corners.Select(i => _corners[i].N)]);
        }
        return o;
    }

    /// <summary>The mesh moved and scaled about the origin.</summary>
    public MadeMesh Placed(Vector3 move, float scale = 1f)
    {
        var o = new MadeMesh();
        foreach (var f in _faces) o.Poly(f.Colour, f.N, [.. f.Corners.Select(i => _corners[i].P * scale + move)], [.. f.Corners.Select(i => _corners[i].N)]);
        return o;
    }

    /// <summary>The mesh as a .GEO file: normals into the solid, each face's plane too, no texture.</summary>
    public byte[] ToGeo(string name)
    {
        int size = Geo.GeoMesh.HeaderSize + _corners.Count * 24 + _faces.Sum(f => Geo.GeoMesh.FaceFixed + f.Corners.Length * Geo.GeoMesh.FaceVertexSize);
        var d = new byte[size];
        void I(int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(at), v);
        void F(int at, float v) => BinaryPrimitives.WriteSingleLittleEndian(d.AsSpan(at), v);
        void V(int at, Vector3 v) { F(at, v.X); F(at + 4, v.Y); F(at + 8, v.Z); }
        BinaryPrimitives.WriteUInt32LittleEndian(d, Geo.GeoMesh.Magic);
        I(4, 1);
        Encoding.Latin1.GetBytes(name, d.AsSpan(8, 16));
        I(0x18, _corners.Count); I(0x1c, _faces.Count);
        int p = Geo.GeoMesh.HeaderSize;
        foreach (var c in _corners) { V(p, c.P); p += 12; }
        foreach (var c in _corners) { V(p, DetMath.Neg(c.N)); p += 12; }
        for (int i = 0; i < _faces.Count; i++)
        {
            var f = _faces[i];
            var n = DetMath.Neg(f.N);
            I(p, i); I(p + 4, f.Corners.Length);
            d[p + 8] = f.Colour.R; d[p + 9] = f.Colour.G; d[p + 10] = f.Colour.B;
            V(p + 0x0b, n); F(p + 0x17, -Vector3.Dot(n, _corners[f.Corners[0]].P));
            d[p + 0x1f] = 5;                       // the raster row of a lit face
            d[p + 0x32] = 0xff; d[p + 0x33] = 1;   // as every shipped face has it
            p += Geo.GeoMesh.FaceFixed;
            foreach (int c in f.Corners) { I(p, c); I(p + 4, c); p += Geo.GeoMesh.FaceVertexSize; }
        }
        return d;
    }
}
