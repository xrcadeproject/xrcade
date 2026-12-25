using System;
using System.Collections.Generic;
using Godot;

namespace Xrcade.Api;

/// <summary>
/// A small picture made of LEDs, for a shader that lights a whole LED strip, ring or panel in one draw call.
/// Every pixel shows one LED. Give it the colours of <see cref="GameState.GameLeds"/>, or single ones. The
/// picture goes to the graphics card at most once per frame, and only when a colour changed.
/// </summary>
[GlobalClass]
public partial class LedTexture : RefCounted
{
    private const int BytesPerPixel = 3;

    private int[][] _pixelsOf = Array.Empty<int[]>();
    private Color[] _shown = Array.Empty<Color>();
    private byte[] _pixels = Array.Empty<byte>();
    private Vector2I _size;
    private Image _image;
    private ImageTexture _texture;
    private bool _uploading;

    /// <summary>Sets the size and which LED each pixel shows, row by row. All LEDs are off.</summary>
    /// <param name="leds">One LED number per pixel, -1 for a pixel that stays black.</param>
    /// <returns>The texture. It stays the same one until the next call.</returns>
    public Texture2D Setup(int width, int height, int[] leds)
    {
        if (width < 1 || height < 1 || leds == null || leds.Length != width * height)
        {
            XRCadeApi.Write(null, $"LedTexture: {width} x {height} pixels need as many LED numbers, not {leds?.Length ?? 0}", true);
            return null;
        }
        var pixelsOf = new List<List<int>>();
        for (int pixel = 0; pixel < leds.Length; pixel++)
        {
            while (pixelsOf.Count <= leds[pixel])
                pixelsOf.Add(new List<int>());
            if (leds[pixel] >= 0)
                pixelsOf[leds[pixel]].Add(pixel);
        }
        _pixelsOf = pixelsOf.ConvertAll(p => p.ToArray()).ToArray();
        _shown = new Color[_pixelsOf.Length];
        Array.Fill(_shown, Colors.Black);
        _size = new Vector2I(width, height);
        _pixels = new byte[leds.Length * BytesPerPixel];
        _image = Image.CreateFromData(width, height, false, Image.Format.Rgb8, _pixels);
        _texture = ImageTexture.CreateFromImage(_image);
        return _texture;
    }

    /// <summary>The texture, null before <see cref="Setup"/>.</summary>
    public Texture2D GetTexture() => _texture;

    /// <summary>All LEDs at once. LEDs without a colour go off.</summary>
    public void SetColors(Color[] colors)
    {
        for (int led = 0; led < _pixelsOf.Length; led++)
            SetColor(led, led < colors?.Length ? colors[led] : Colors.Black);
    }

    /// <summary>One LED. A number that no pixel shows is ignored.</summary>
    public void SetColor(int led, Color color)
    {
        if (led < 0 || led >= _pixelsOf.Length || _shown[led] == color)
            return;
        _shown[led] = color;
        foreach (int pixel in _pixelsOf[led])
            Write(pixel, color);
    }

    /// <summary>Turns all LEDs off.</summary>
    public void Clear() => SetColors(null);

    private void Write(int pixel, Color color)
    {
        byte r = Byte(color.R8), g = Byte(color.G8), b = Byte(color.B8);
        int at = pixel * BytesPerPixel;
        if (_pixels[at] == r && _pixels[at + 1] == g && _pixels[at + 2] == b)
            return;
        (_pixels[at], _pixels[at + 1], _pixels[at + 2]) = (r, g, b);
        if (_uploading)
            return;
        _uploading = true;
        Callable.From(Upload).CallDeferred();
    }

    private static byte Byte(int value) => (byte)Math.Clamp(value, 0, 255);

    private void Upload()
    {
        _uploading = false;
        _image.SetData(_size.X, _size.Y, false, Image.Format.Rgb8, _pixels);
        _texture.Update(_image);
    }
}
