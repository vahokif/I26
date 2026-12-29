using Godot;
using I76.Formats.Imaging;

namespace I76.Game.Ui;

/// <summary>
/// The HUD's display curve on the screen (<see cref="HudTone"/>, hud_tone.gdshader): the table the view's display gives, as the global
/// i76_hud_tone, and the one material the HUD's overlays draw with. Main sets the table whenever the view's display changes (the look,
/// Monitor Brightness, the software renderer).
/// </summary>
public static class HudToneMaterial
{
    private static ShaderMaterial? _material;
    private static ImageTexture? _texture;
    private static byte[]? _table;

    /// <summary>The material for a HUD overlay's canvas item: its colours through the curve.</summary>
    public static ShaderMaterial Material => _material ??= new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/hud_tone.gdshader") };

    /// <summary>The table in use (256 entries, sRGB), or null before the first.</summary>
    public static byte[]? Table => _table;

    /// <summary>Puts <paramref name="table"/> on the screen (unchanged: nothing).</summary>
    public static void Set(byte[] table)
    {
        if (_table is not null && _table.AsSpan().SequenceEqual(table)) return;
        _table = (byte[])table.Clone();
        var img = Image.CreateEmpty(256, 1, false, Image.Format.Rgb8);
        for (int i = 0; i < 256; i++) img.SetPixel(i, 0, Color.Color8(table[i], table[i], table[i]));
        if (_texture is null) _texture = ImageTexture.CreateFromImage(img);
        else _texture.Update(img);
        RenderingServer.GlobalShaderParameterSet("i76_hud_tone", _texture);
        RenderingServer.GlobalShaderParameterSet("i76_hud_tone_on", true);
    }
}
