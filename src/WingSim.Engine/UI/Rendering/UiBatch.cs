using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.UI.Text;

namespace WingSim.Engine.UI.Rendering;

/// <summary>A rectangle of a texture (an image atlas slot) drawn by <see cref="UiBatch.Image(in UiImage, UiRect, Color, float)"/>.</summary>
public readonly record struct UiImage(Texture2D Texture, Rectangle Source);

public enum TextAlign
{
    Start,
    Center,
    End,
}

/// <summary>
/// Immediate-mode drawing backend of the UI: rounded rectangles (fill, border, soft shadow, gradient), SDF text
/// and icons, images and frosted-glass panels, all through one shader (<c>Ui.fx</c>) into one dynamic vertex
/// buffer. Shapes and text share the font atlas binding and clipping is per vertex, so a complete menu is
/// typically one to three draw calls. Coordinates are design units (see <see cref="UiScaling"/>); nothing here
/// allocates after construction.
/// </summary>
public sealed class UiBatch : IDisposable
{
    private const int MaxQuads = 8192;
    private const int StackDepth = 32;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Vertex : IVertexType
    {
        public Vector3 Position;
        public Color Color;
        public Vector4 UvLocal;
        public Vector4 Box;
        public Vector4 Style;
        public Vector4 Clip;

        public static readonly VertexDeclaration Declaration = new(
            new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
            new VertexElement(12, VertexElementFormat.Color, VertexElementUsage.Color, 0),
            new VertexElement(16, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 0),
            new VertexElement(32, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 1),
            new VertexElement(48, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 2),
            new VertexElement(64, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 3));

        readonly VertexDeclaration IVertexType.VertexDeclaration => Declaration;
    }

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly EffectParameter? _transform, _scale, _range, _main, _backdrop, _imageTexture;
    private readonly DynamicVertexBuffer _vb;
    private readonly IndexBuffer _ib;
    private readonly Vertex[] _vertices = new Vertex[MaxQuads * 4];
    private readonly Texture2D _white;
    private readonly Vector4[] _clipStack = new Vector4[StackDepth];
    private readonly float[] _opacityStack = new float[StackDepth];
    private readonly Vector2[] _offsetStack = new Vector2[StackDepth];
    private int _clipDepth, _opacityDepth, _offsetDepth;
    private int _quads;
    private Texture2D _texture = null!;
    private Texture2D _image = null!;
    private Vector4 _clip;
    private float _opacity = 1;
    private Vector2 _offset;
    private bool _begun;
    private Viewport _viewport;

    public UiBatch(GraphicsDevice device, Effect effect, SdfFontSet fonts)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _effect = effect ?? throw new ArgumentNullException(nameof(effect));
        Fonts = fonts ?? throw new ArgumentNullException(nameof(fonts));
        _transform = effect.Parameters["Transform"];
        _scale = effect.Parameters["Scale"];
        _range = effect.Parameters["DistanceRange"];
        _main = effect.Parameters["MainTexture"];
        _backdrop = effect.Parameters["Backdrop"];
        _imageTexture = effect.Parameters["ImageTexture"];
        _vb = new DynamicVertexBuffer(device, Vertex.Declaration, _vertices.Length, BufferUsage.WriteOnly);
        var indices = new short[MaxQuads * 6];
        for (int q = 0, v = 0; q < indices.Length; q += 6, v += 4)
        {
            indices[q] = (short)v;
            indices[q + 1] = (short)(v + 1);
            indices[q + 2] = (short)(v + 2);
            indices[q + 3] = (short)(v + 2);
            indices[q + 4] = (short)(v + 1);
            indices[q + 5] = (short)(v + 3);
        }
        // 8192 quads × 4 = 32768 vertices: the largest count 16-bit indices address.
        _ib = new IndexBuffer(device, IndexElementSize.SixteenBits, indices.Length, BufferUsage.WriteOnly);
        _ib.SetData(indices);
        _white = new Texture2D(device, 1, 1);
        _white.SetData([Color.White]);
    }

    public SdfFontSet Fonts { get; }

    /// <summary>Physical pixels per design unit for the current frame.</summary>
    public float Scale { get; private set; } = 1;

    /// <summary>Size of the screen in design units.</summary>
    public Vector2 Size { get; private set; }

    /// <summary>Quads drawn since <see cref="Begin"/> (diagnostics).</summary>
    public int Quads { get; private set; }

    /// <summary>Time spent uploading vertices and issuing draws since <see cref="Begin"/>, ms (diagnostics).</summary>
    public double SubmitMilliseconds { get; private set; }

    /// <summary>Draw calls issued since <see cref="Begin"/> (diagnostics).</summary>
    public int DrawCalls { get; private set; }

    /// <summary>Starts a frame on the current render target (<paramref name="width"/>×<paramref name="height"/> pixels).</summary>
    public void Begin(int width, int height, float scale, Texture2D? backdrop)
    {
        Scale = scale;
        Size = new Vector2(width / scale, height / scale);
        var m = Matrix.CreateOrthographicOffCenter(0, Size.X, Size.Y, 0, 0, 1);
        _transform?.SetValue(m);
        _scale?.SetValue(scale);
        _range?.SetValue(SdfFontSet.DistanceRange);
        _backdrop?.SetValue(backdrop ?? _white);
        _texture = Fonts.Atlas;
        _image = _white;
        _clip = new Vector4(-1e6f, -1e6f, 1e6f, 1e6f);
        _clipDepth = _opacityDepth = _offsetDepth = 0;
        _opacity = 1;
        _offset = Vector2.Zero;
        _quads = 0;
        DrawCalls = 0;
        _viewport = new Viewport(0, 0, width, height);
        _device.Viewport = _viewport;
        Quads = 0;
        SubmitMilliseconds = 0;
        _begun = true;
    }

    public void End()
    {
        Flush();
        _begun = false;
    }

    // ---- State stacks -------------------------------------------------------------------------------------

    /// <summary>Clips everything drawn until <see cref="PopClip"/> to <paramref name="r"/> (intersected with the current clip).</summary>
    public void PushClip(UiRect r)
    {
        _clipStack[_clipDepth++] = _clip;
        r = r.Offset(_offset.X, _offset.Y);
        _clip = new Vector4(Math.Max(_clip.X, r.Left), Math.Max(_clip.Y, r.Top), Math.Min(_clip.Z, r.Right), Math.Min(_clip.W, r.Bottom));
    }

    public void PopClip() => _clip = _clipStack[--_clipDepth];

    /// <summary>Multiplies the alpha of everything drawn until <see cref="PopOpacity"/>.</summary>
    public void PushOpacity(float opacity)
    {
        _opacityStack[_opacityDepth++] = _opacity;
        _opacity *= Math.Clamp(opacity, 0, 1);
    }

    public void PopOpacity() => _opacity = _opacityStack[--_opacityDepth];

    /// <summary>Translates everything drawn until <see cref="PopOffset"/> (slide transitions, scrolling).</summary>
    public void PushOffset(Vector2 offset)
    {
        _offsetStack[_offsetDepth++] = _offset;
        _offset += offset;
    }

    public void PopOffset() => _offset = _offsetStack[--_offsetDepth];

    /// <summary>The current clip rectangle in design units (screen space).</summary>
    public UiRect Clip => UiRect.FromEdges(_clip.X, _clip.Y, _clip.Z, _clip.W);

    public float Opacity => _opacity;

    /// <summary>The accumulated translation of the offset stack (hit testing uses it too).</summary>
    public Vector2 CurrentOffset => _offset;

    // ---- Shapes -------------------------------------------------------------------------------------------

    public void FillRect(UiRect r, Color color, float radius = 0) => Shape(r, color, color, color, color, radius, 0, 0, 0);

    /// <summary>Vertical gradient from <paramref name="top"/> to <paramref name="bottom"/>.</summary>
    public void FillGradient(UiRect r, Color top, Color bottom, float radius = 0) => Shape(r, top, top, bottom, bottom, radius, 0, 0, 0);

    /// <summary>Horizontal gradient from <paramref name="left"/> to <paramref name="right"/>.</summary>
    public void FillHorizontalGradient(UiRect r, Color left, Color right, float radius = 0) =>
        Shape(r, left, right, left, right, radius, 0, 0, 0);

    public void StrokeRect(UiRect r, Color color, float radius, float width) => Shape(r, color, color, color, color, radius, width, 0, 0);

    /// <summary>Soft drop shadow of a rounded rectangle, <paramref name="blur"/> design units each side.</summary>
    public void Shadow(UiRect r, Color color, float radius, float blur) =>
        Shape(r, color, color, color, color, radius, 0, Math.Max(blur, 0.01f), blur);

    /// <summary>Frosted glass: the blurred backdrop tinted towards <paramref name="tint"/> by <paramref name="amount"/>.</summary>
    public void Glass(UiRect r, Color tint, float amount, float radius)
    {
        var c = new Color(tint.R, tint.G, tint.B, (byte)255);
        Emit(r, 0, c, c, c, c, Vector4.Zero, new Vector4(radius, 0, 0, 0), new Vector4(3, amount, 0, 0), null);
    }

    public void Circle(Vector2 center, float radius, Color color) =>
        FillRect(new UiRect(center.X - radius, center.Y - radius, radius * 2, radius * 2), color, radius);

    private void Shape(UiRect r, Color c00, Color c10, Color c01, Color c11, float radius, float border, float softness, float expand)
    {
        radius = Math.Min(radius, Math.Min(r.W, r.H) * 0.5f);
        Emit(r, expand, c00, c10, c01, c11, Vector4.Zero, new Vector4(radius, border, 0, 0), new Vector4(0, softness, 0, 0), null);
    }

    /// <summary>An atlas image in a rectangle, corners rounded by <paramref name="radius"/>.</summary>
    public void Image(in UiImage image, UiRect r, Color tint, float radius = 0) => Image(image.Texture, r, tint, radius, image.Source);

    /// <summary>
    /// A texture in a rectangle, corners rounded by <paramref name="radius"/>. Images sample their own texture
    /// slot, so they batch with text and shapes as long as consecutive images share a texture (use an atlas).
    /// </summary>
    public void Image(Texture2D texture, UiRect r, Color tint, float radius = 0, Rectangle? source = null)
    {
        ArgumentNullException.ThrowIfNull(texture);
        if (!ReferenceEquals(texture, _image))
        {
            Flush();
            _image = texture;
        }
        var uv = source is { } s
            ? new Vector4(s.X / (float)texture.Width, s.Y / (float)texture.Height, s.Right / (float)texture.Width, s.Bottom / (float)texture.Height)
            : new Vector4(0, 0, 1, 1);
        Emit(r, 0, tint, tint, tint, tint, uv, new Vector4(Math.Min(radius, Math.Min(r.W, r.H) * 0.5f), 0, 0, 0), new Vector4(2, 0, 0, 0), null);
    }

    /// <summary>A solid convex quadrilateral (corners clockwise), e.g. a runway on the airport diagram.</summary>
    public void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color)
    {
        EnsureTexture(Fonts.Atlas);
        if (_quads >= MaxQuads)
            Flush();
        var col = Premultiplied(color);
        // A degenerate "shape" with a huge box: coverage 1 everywhere inside the quad (edges not anti-aliased).
        var box = new Vector4(1e6f, 1e6f, 0, 0);
        var style = Vector4.Zero;
        int v = _quads * 4;
        Put(v, a, col, Vector4.Zero, box, style);
        Put(v + 1, b, col, Vector4.Zero, box, style);
        Put(v + 2, d, col, Vector4.Zero, box, style);
        Put(v + 3, c, col, Vector4.Zero, box, style);
        _quads++;
    }

    /// <summary>An anti-aliased line segment with round caps.</summary>
    public void Line(Vector2 a, Vector2 b, float width, Color color)
    {
        var d = b - a;
        float length = d.Length();
        if (length < 1e-4f)
            return;
        var u = d / length;
        var n = new Vector2(-u.Y, u.X);
        float h = width * 0.5f;
        float pad = h + 1.5f / Scale;
        EnsureTexture(Fonts.Atlas);
        if (_quads >= MaxQuads)
            Flush();
        var col = Premultiplied(color);
        var mid = (a + b) * 0.5f;
        var box = new Vector4(length * 0.5f + h, h, h, 0);
        var style = Vector4.Zero;
        float ex = length * 0.5f + pad, ey = pad;
        int v = _quads * 4;
        Put(v, mid - u * ex - n * ey, col, new Vector4(0, 0, -ex, -ey), box, style);
        Put(v + 1, mid + u * ex - n * ey, col, new Vector4(0, 0, ex, -ey), box, style);
        Put(v + 2, mid - u * ex + n * ey, col, new Vector4(0, 0, -ex, ey), box, style);
        Put(v + 3, mid + u * ex + n * ey, col, new Vector4(0, 0, ex, ey), box, style);
        _quads++;
    }

    // ---- Text ---------------------------------------------------------------------------------------------

    /// <summary>Width of a single line, design units.</summary>
    public float Measure(ReadOnlySpan<char> text, FontFace face, float size, float tracking = 0) =>
        (Fonts[face].Measure(text) + tracking * text.Length) * size;

    /// <summary>Distance from the top of a line box to the baseline, design units.</summary>
    public float Ascent(FontFace face, float size) => Fonts[face].Ascent * size;

    public float LineHeight(FontFace face, float size) => Fonts[face].LineHeight * size;

    /// <summary>
    /// Draws one line with its baseline at <paramref name="baseline"/>.y, starting at x; returns the advance.
    /// <paramref name="tracking"/> adds letter spacing in em (small caps headings).
    /// </summary>
    public float Text(ReadOnlySpan<char> text, Vector2 baseline, FontFace face, float size, Color color, float tracking = 0, float weight = 0)
    {
        var font = Fonts[face];
        EnsureTexture(Fonts.Atlas);
        var col = Premultiplied(color);
        float pxPerTexel = size * Scale / SdfFontSet.EmPixels;
        // Thin strokes at small sizes: a slight dilation keeps them from fading (gamma-like correction).
        float bias = weight + (size * Scale < 16 ? 0.12f : 0.04f);
        var style = new Vector4(1, (int)face, pxPerTexel, bias);
        float invW = 1f / Fonts.Atlas.Width, invH = 1f / Fonts.Atlas.Height;
        float x = baseline.X + _offset.X;
        float y = MathF.Round((baseline.Y + _offset.Y) * Scale) / Scale; // baseline on the pixel grid
        float start = x;
        int previous = -1;
        foreach (char ch in text)
        {
            int g = font.IndexOrFallback(ch);
            x += font.Kerning(previous, g) * size;
            previous = g;
            ref readonly var glyph = ref font.Glyph(g);
            if (glyph.HasQuad)
            {
                if (_quads >= MaxQuads)
                    Flush();
                float x0 = x + glyph.X0 * size, y0 = y + glyph.Y0 * size;
                float x1 = x + glyph.X1 * size, y1 = y + glyph.Y1 * size;
                float u0 = glyph.U * invW, v0 = glyph.V * invH, u1 = (glyph.U + glyph.W) * invW, v1 = (glyph.V + glyph.H) * invH;
                var box = Vector4.Zero;
                int v = _quads * 4;
                PutRaw(v, new Vector2(x0, y0), col, new Vector4(u0, v0, 0, 0), box, style);
                PutRaw(v + 1, new Vector2(x1, y0), col, new Vector4(u1, v0, 0, 0), box, style);
                PutRaw(v + 2, new Vector2(x0, y1), col, new Vector4(u0, v1, 0, 0), box, style);
                PutRaw(v + 3, new Vector2(x1, y1), col, new Vector4(u1, v1, 0, 0), box, style);
                _quads++;
            }
            x += (glyph.Advance + tracking) * size;
        }
        return x - start;
    }

    /// <summary>One line aligned in a rectangle, vertically centred on the cap height.</summary>
    public float Text(ReadOnlySpan<char> text, UiRect r, FontFace face, float size, Color color, TextAlign align = TextAlign.Start, float tracking = 0)
    {
        float w = Measure(text, face, size, tracking);
        float x = align switch
        {
            TextAlign.Center => r.X + (r.W - w) * 0.5f,
            TextAlign.End => r.Right - w,
            _ => r.X,
        };
        float baseline = r.Y + r.H * 0.5f + Fonts[face].CapHeight * size * 0.5f;
        return Text(text, new Vector2(x, baseline), face, size, color, tracking);
    }

    /// <summary>An icon centred on <paramref name="center"/>, <paramref name="size"/> design units tall.</summary>
    public void Icon(char icon, Vector2 center, float size, Color color)
    {
        var font = Fonts[FontFace.Icons];
        int g = font.Index(icon);
        if (g < 0)
            return;
        ref readonly var glyph = ref font.Glyph(g);
        // Material icons fill the em square; the em's vertical extent is ascent-relative, so centre the quad.
        float left = center.X - glyph.Advance * size * 0.5f;
        float baseline = center.Y + (font.Ascent - (font.Ascent + font.Descent) * 0.5f) * size;
        Span<char> one = [icon];
        Text(one, new Vector2(left, baseline), FontFace.Icons, size, color);
    }

    /// <summary>
    /// Draws text wrapped to <paramref name="width"/> starting at the top-left of <paramref name="origin"/>;
    /// returns the height used. Breaks at spaces and explicit newlines.
    /// </summary>
    public float WrappedText(ReadOnlySpan<char> text, Vector2 origin, float width, FontFace face, float size, Color color,
        float lineSpacing = 1.35f, int maxLines = int.MaxValue)
    {
        float line = size * lineSpacing;
        float y = origin.Y + Fonts[face].Ascent * size;
        int lines = 0;
        while (text.Length > 0 && lines < maxLines)
        {
            int take = FitLine(text, width, face, size, out int next);
            Text(text[..take], new Vector2(origin.X, y), face, size, color);
            text = text[next..];
            y += line;
            lines++;
        }
        return lines * line;
    }

    /// <summary>Height <see cref="WrappedText"/> would use.</summary>
    public float MeasureWrapped(ReadOnlySpan<char> text, float width, FontFace face, float size, float lineSpacing = 1.35f)
    {
        int lines = 0;
        while (text.Length > 0)
        {
            FitLine(text, width, face, size, out int next);
            text = text[next..];
            lines++;
        }
        return lines * size * lineSpacing;
    }

    private int FitLine(ReadOnlySpan<char> text, float width, FontFace face, float size, out int next)
    {
        int newline = text.IndexOf('\n');
        var candidate = newline >= 0 ? text[..newline] : text;
        if (Measure(candidate, face, size) <= width)
        {
            next = newline >= 0 ? newline + 1 : text.Length;
            return candidate.Length;
        }
        int lastSpace = -1;
        for (int i = 1; i <= candidate.Length; i++)
        {
            if (i < candidate.Length && candidate[i] != ' ')
                continue;
            if (Measure(candidate[..i], face, size) > width)
                break;
            lastSpace = i;
        }
        if (lastSpace <= 0)
        {
            // A single word longer than the line: cut it.
            int i = 1;
            while (i < candidate.Length && Measure(candidate[..(i + 1)], face, size) <= width)
                i++;
            next = i;
            return i;
        }
        next = lastSpace + 1 <= text.Length ? lastSpace + 1 : lastSpace;
        return lastSpace;
    }

    // ---- Vertex emission ----------------------------------------------------------------------------------

    private void Emit(UiRect r, float expand, Color c00, Color c10, Color c01, Color c11, Vector4 uv, Vector4 shape, Vector4 style, Texture2D? texture)
    {
        EnsureTexture(texture ?? Fonts.Atlas);
        if (_quads >= MaxQuads)
            Flush();
        // Pad by a pixel (plus the blur) so the anti-aliased edge is not cut by the quad.
        float pad = expand * 2 + 1.5f / Scale;
        float hx = r.W * 0.5f, hy = r.H * 0.5f;
        var c = r.Center;
        var box = new Vector4(hx, hy, shape.X, shape.Y);
        float ex = hx + pad, ey = hy + pad;
        // Texture coordinates extend with the padding so images stay aligned to the rectangle.
        float du = (uv.Z - uv.X) * pad / Math.Max(r.W, 1e-3f), dv = (uv.W - uv.Y) * pad / Math.Max(r.H, 1e-3f);
        int v = _quads * 4;
        Put(v, new Vector2(c.X - ex, c.Y - ey), Premultiplied(c00), new Vector4(uv.X - du, uv.Y - dv, -ex, -ey), box, style);
        Put(v + 1, new Vector2(c.X + ex, c.Y - ey), Premultiplied(c10), new Vector4(uv.Z + du, uv.Y - dv, ex, -ey), box, style);
        Put(v + 2, new Vector2(c.X - ex, c.Y + ey), Premultiplied(c01), new Vector4(uv.X - du, uv.W + dv, -ex, ey), box, style);
        Put(v + 3, new Vector2(c.X + ex, c.Y + ey), Premultiplied(c11), new Vector4(uv.Z + du, uv.W + dv, ex, ey), box, style);
        _quads++;
    }

    /// <summary>Applies the opacity stack (the shader premultiplies; colours stay straight alpha here).</summary>
    private Color Premultiplied(Color c) => _opacity >= 1 ? c : new Color(c.R, c.G, c.B, (byte)(c.A * _opacity + 0.5f));

    private void Put(int index, Vector2 p, Color color, Vector4 uvLocal, Vector4 box, Vector4 style) =>
        PutRaw(index, p + _offset, color, uvLocal, box, style);

    private void PutRaw(int index, Vector2 p, Color color, Vector4 uvLocal, Vector4 box, Vector4 style)
    {
        ref var v = ref _vertices[index];
        v.Position = new Vector3(p, 0);
        v.Color = color;
        v.UvLocal = uvLocal;
        v.Box = box;
        v.Style = style;
        v.Clip = _clip;
    }

    private void EnsureTexture(Texture2D texture)
    {
        if (!_begun)
            throw new InvalidOperationException("UiBatch.Begin was not called.");
        if (!ReferenceEquals(texture, _texture))
        {
            Flush();
            _texture = texture;
        }
    }

    private void Flush()
    {
        if (_quads == 0)
            return;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        Quads += _quads;
        _vb.SetData(_vertices, 0, _quads * 4, SetDataOptions.Discard);
        // Rebind everything explicitly. MonoGame skips a binding when the same managed object is set again, but a
        // discarding SetData (just above) swaps the native buffer behind the managed one (the runtime hands out a free
        // buffer while the GPU still reads the old), and the uploads, installs and read-backs of the frame's GPU work
        // point change device state around it; with the OpenGL backend a stale index buffer drew the UI's vertices with
        // a model's indices (torn loading screen). null-then-set forces the real binds.
        _device.SetVertexBuffer(null);
        _device.SetVertexBuffer(_vb);
        _device.Indices = null;
        _device.Indices = _ib;
        _device.Textures[0] = null;
        _device.Textures[1] = null;
        _device.Textures[2] = null;
        _device.BlendState = BlendState.AlphaBlend;
        _device.DepthStencilState = DepthStencilState.None;
        _device.RasterizerState = RasterizerState.CullNone;
        // Scene passes drawn between Begin and this flush (3D previews, a frame at reduced render scale) can leave a
        // smaller viewport bound; the UI always covers the whole target.
        _device.Viewport = _viewport;
        _main?.SetValue(_texture);
        _imageTexture?.SetValue(_image);
        _effect.CurrentTechnique.Passes[0].Apply();
        _device.SamplerStates[0] = SamplerState.LinearClamp;
        _device.SamplerStates[1] = SamplerState.LinearClamp;
        _device.SamplerStates[2] = SamplerState.LinearClamp;
        _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, 0, _quads * 2);
        DrawCalls++;
        _quads = 0;
        SubmitMilliseconds += System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    public void Dispose()
    {
        _vb.Dispose();
        _ib.Dispose();
        _white.Dispose();
    }
}
