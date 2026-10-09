using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.UI;

/// <summary>Text overlay for diagnostics. Reuses one <see cref="StringBuilder"/>; no per-frame allocations.</summary>
public sealed class DebugHud : IDisposable
{
    private readonly SpriteBatch _batch;
    private readonly SpriteFont _font;
    private readonly Texture2D _pixel;
    private readonly StringBuilder _text = new(2048);

    public DebugHud(GraphicsDevice device, SpriteFont font)
    {
        _batch = new SpriteBatch(device);
        _font = font;
        _pixel = new Texture2D(device, 1, 1);
        _pixel.SetData([Color.White]);
    }

    public StringBuilder Text => _text;

    public void Draw(Vector2 position)
    {
        var size = _font.MeasureString(_text);
        _batch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
        _batch.Draw(_pixel, new Rectangle((int)position.X - 8, (int)position.Y - 6, (int)size.X + 16, (int)size.Y + 12), new Color(0, 0, 0, 150));
        _batch.DrawString(_font, _text, position, Color.White);
        _batch.End();
        _text.Clear();
    }

    public void Dispose()
    {
        _batch.Dispose();
        _pixel.Dispose();
    }
}
