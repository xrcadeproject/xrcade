using System;
using System.Collections.Generic;
using Godot;
using Xrcade.GameState;

namespace Xrcade.Cabinets.Ring;

/// <summary>
/// Lights the 240 LED cells of the ring (Lights/Light_001..Light_240 in the model), two LEDs per cell.
/// They show the colors the game sends to its own LED board, as soon as and as long as they arrive
/// (needs an LED function in the game's profile, see docs/game-state.md). Without them a touched cell
/// lights white and fades out on release.
/// At start-up the 240 meshes are merged into one, colored by a small texture: one draw call.
/// </summary>
public partial class RingLights : Node
{
    private const int CellCount = RingTouchSerial.CellCount;
    private const int Columns = 60, Rows = 8, CellsPerRow = 30;

    [Export] public Node3D ModelRoot;
    [Export] public Shader LedShader;

    [Export] public GameStateSource GameState;

    /// <summary>Show the game's LED colors when there are any.</summary>
    [Export] public bool UseGameLeds = true;

    [Export(PropertyHint.Range, "0,4,0.05,suffix:s")] public float FadeDuration = 0.5f;
    [Export(PropertyHint.Range, "0,16,0.1")] public float EmissionEnergy = 2.0f;
    [Export] public Color TouchColor = Colors.White;

    /// <summary>The LEDs as they lie on the ring: 60 columns clockwise from the top, 8 rows from the screen outwards.</summary>
    public Texture2D RingTexture => _ringTexture;

    /// <summary>Without a new frame for this long the game counts as silent.</summary>
    private const double SilentSeconds = 1;

    private readonly float[] _fade = new float[CellCount];
    private readonly RingLedSharedMemory _ipc = new();
    private readonly byte[] _rgba = new byte[RingLedSharedMemory.LedBytes];
    private readonly (byte R, byte G, byte B)[] _leds = new (byte, byte, byte)[RingLedSharedMemory.LedCount];
    private readonly byte[] _pixels = new byte[CellCount * 2 * 3];
    private ShaderMaterial _material;
    private readonly byte[] _ringPixels = new byte[Columns * Rows * 3];
    private Image _image, _ringImage;
    private ImageTexture _texture, _ringTexture;
    private LedFeed _feed;
    private double _silentFor = SilentSeconds;
    private bool _gameDriving, _dirty;

    public override void _Ready()
    {
        if (ModelRoot?.FindChild("Lights", true, false) is not Node3D root)
        {
            GD.PushWarning($"{Name}: Lights not found in the model, the ring LEDs are off");
            SetProcess(false);
            return;
        }
        _image = Image.CreateEmpty(CellCount, 2, false, Image.Format.Rgb8);
        _texture = ImageTexture.CreateFromImage(_image);
        _ringImage = Image.CreateEmpty(Columns, Rows, false, Image.Format.Rgb8);
        _ringTexture = ImageTexture.CreateFromImage(_ringImage);
        _material = new ShaderMaterial { Shader = LedShader };
        _material.SetShaderParameter("led_colors", _texture);
        SetBrightness(EmissionEnergy);
        Merge(root);
    }

    public override void _ExitTree() => _ipc.Dispose();

    /// <summary>Changes the LED glow at runtime (settings panel); 0 turns the ring LEDs off.</summary>
    public void SetBrightness(float energy)
    {
        EmissionEnergy = energy;
        _material?.SetShaderParameter("brightness", energy);
    }

    /// <summary>Touch feedback for cell 1..240 while the game is not driving the LEDs.</summary>
    public void OnTouch(int cell, bool pressed)
    {
        if (_gameDriving || cell < 1 || cell > CellCount)
            return;
        _fade[cell - 1] = pressed ? 0 : FadeDuration;
        SetCell(cell - 1, pressed ? TouchColor : FadeDuration > 0 ? TouchColor : Colors.Black);
    }

    public override void _Process(double delta)
    {
        if (!UpdateFromGame(delta))
        {
            if (_gameDriving)
            {
                // The game let go: don't freeze its last picture on the ring.
                _gameDriving = false;
                Array.Clear(_pixels);
                Array.Clear(_ringPixels);
                _dirty = true;
            }
            for (int cell = 0; cell < CellCount; cell++)
            {
                if (_fade[cell] <= 0)
                    continue;
                _fade[cell] = Math.Max(0, _fade[cell] - (float)delta);
                SetCell(cell, TouchColor * (_fade[cell] / FadeDuration));
            }
        }
        if (!_dirty)
            return;
        _dirty = false;
        _image.SetData(CellCount, 2, false, Image.Format.Rgb8, _pixels);
        _texture.Update(_image);
        _ringImage.SetData(Columns, Rows, false, Image.Format.Rgb8, _ringPixels);
        _ringTexture.Update(_ringImage);
    }

    private bool UpdateFromGame(double delta)
    {
        var feed = UseGameLeds ? GameState?.GameLeds : null;
        if (feed != _feed)
        {
            _feed = feed;
            _ipc.Dispose();
            _silentFor = SilentSeconds;
            if (feed != null && feed.Layout.Count != RingLedSharedMemory.LedCount)
                GD.PushWarning($"{Name}: the game's profile has {feed.Layout.Count} LEDs, the ring needs {RingLedSharedMemory.LedCount}");
        }
        if (feed == null || feed.Layout.Count != RingLedSharedMemory.LedCount || !_ipc.TryOpen(feed.Pid))
            return false;
        if (!_ipc.ReadFrame(feed.Layout, _rgba))
        {
            _silentFor += delta;
            return _silentFor < SilentSeconds;
        }

        _silentFor = 0;
        if (!_gameDriving)
        {
            _gameDriving = true;
            Array.Clear(_fade);
        }
        RingLedSharedMemory.ToCellColors(_rgba, _leds);
        for (int i = 0; i < _leds.Length; i++)
            SetLed(i / 2, i % 2, _leds[i].R, _leds[i].G, _leds[i].B);
        return true;
    }

    private void SetCell(int cell, Color color)
    {
        for (int led = 0; led < 2; led++)
            SetLed(cell, led, (byte)color.R8, (byte)color.G8, (byte)color.B8);
    }

    private void SetLed(int cell, int led, byte r, byte g, byte b)
    {
        int at = (led * CellCount + cell) * 3;
        if (_pixels[at] == r && _pixels[at + 1] == g && _pixels[at + 2] == b)
            return;
        (_pixels[at], _pixels[at + 1], _pixels[at + 2]) = (r, g, b);
        at = PlaceOnRing(cell, led) * 3;
        (_ringPixels[at], _ringPixels[at + 1], _ringPixels[at + 2]) = (r, g, b);
        _dirty = true;
    }

    // Cells 0-119 go down the left half, 120-239 down the right one, 30 per row, the first row next to the
    // screen. LED 0 of a cell is its outer one.
    private static int PlaceOnRing(int cell, int led)
    {
        int half = CellCount / 2, fromTop = cell % CellsPerRow;
        int column = cell < half ? Columns - 1 - fromTop : fromTop;
        return (cell % half / CellsPerRow * 2 + 1 - led) * Columns + column;
    }

    private void Merge(Node3D root)
    {
        var parts = new List<(int Cell, Vector3[] Points, Vector3[] Normals, int[] Indices)>();
        foreach (var child in root.GetChildren())
        {
            if (child is not MeshInstance3D mesh || mesh.Mesh == null
                || !RingTouchCells.TryParseCell(mesh.Name, "Light_", out int cell))
                continue;
            for (int surface = 0; surface < mesh.Mesh.GetSurfaceCount(); surface++)
            {
                var arrays = mesh.Mesh.SurfaceGetArrays(surface);
                var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var normals = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
                Basis normalBasis = mesh.Transform.Basis.Inverse().Transposed();
                for (int i = 0; i < points.Length; i++)
                {
                    points[i] = mesh.Transform * points[i];
                    normals[i] = (normalBasis * normals[i]).Normalized();
                }
                parts.Add((cell - 1, points, normals, arrays[(int)Mesh.ArrayType.Index].AsInt32Array()));
            }
            mesh.Visible = false;
        }
        if (parts.Count != CellCount)
            GD.PushWarning($"{Name}: found {parts.Count} of {CellCount} ring LEDs");
        if (parts.Count == 0)
            return;

        // The ring's axis is the Z axis of its root. Cells 1-30 lie next to the screen.
        float inner = MeanZ(parts, 0), outer = MeanZ(parts, 90);
        float inward = inner < outer ? -1f : 1f;

        var vertices = new List<Vector3>();
        var allNormals = new List<Vector3>();
        var uv = new List<Vector2>();
        var uv2 = new List<Vector2>();
        var indices = new List<int>();
        foreach (var (cell, points, normals, partIndices) in parts)
        {
            float min = float.MaxValue, max = float.MinValue;
            foreach (var p in points)
            {
                min = Math.Min(min, p.Z * inward);
                max = Math.Max(max, p.Z * inward);
            }
            foreach (int index in partIndices)
                indices.Add(vertices.Count + index);
            for (int i = 0; i < points.Length; i++)
            {
                vertices.Add(points[i]);
                allNormals.Add(normals[i]);
                uv.Add(new Vector2((points[i].Z * inward - min) / Math.Max(max - min, 1e-6f), 0));
                uv2.Add(new Vector2(cell, 0));
            }
        }
        var data = new Godot.Collections.Array();
        data.Resize((int)Mesh.ArrayType.Max);
        data[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        data[(int)Mesh.ArrayType.Normal] = allNormals.ToArray();
        data[(int)Mesh.ArrayType.TexUV] = uv.ToArray();
        data[(int)Mesh.ArrayType.TexUV2] = uv2.ToArray();
        data[(int)Mesh.ArrayType.Index] = indices.ToArray();
        var merged = new ArrayMesh();
        merged.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, data);
        merged.SurfaceSetMaterial(0, _material);
        root.AddChild(new MeshInstance3D
        {
            Name = "MergedLights",
            Mesh = merged,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
    }

    private static float MeanZ(List<(int Cell, Vector3[] Points, Vector3[] Normals, int[] Indices)> parts, int firstCell)
    {
        float sum = 0;
        int count = 0;
        foreach (var part in parts)
        {
            if (part.Cell < firstCell || part.Cell >= firstCell + 30)
                continue;
            foreach (var p in part.Points)
                sum += p.Z;
            count += part.Points.Length;
        }
        return count > 0 ? sum / count : 0f;
    }
}
