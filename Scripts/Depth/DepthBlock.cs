using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace Xrcade.Depth;

/// <summary>What the depth hook does, the values of DepthStatus in native/depth_hook/src/depth_block.h.</summary>
internal enum DepthStatus
{
    Sleeping = 0,
    /// <summary>Awake, no depth buffer chosen yet.</summary>
    Looking = 1,
    Sending = 2,
    /// <summary>The game drew for two seconds without a usable depth buffer.</summary>
    NotFound = 3,
    /// <summary>The best depth buffer is multisampled or has an unknown format.</summary>
    Unsupported = 4,
    /// <summary>A Direct3D call failed, see the hook's log.</summary>
    Failed = 5,
}

/// <summary>What the hook should send, the values of DepthRequest in native/depth_hook/src/depth_block.h.</summary>
internal enum DepthRequest
{
    Depth = 0,
    Layers = 1,
    LayersTwoHalves = 2,
}

/// <summary>One depth buffer the game drew with.</summary>
internal readonly record struct DepthCandidate(int Width, int Height, int Format, int Samples, float DrawsPerFrame, float ClearDepth, int Chosen);

/// <summary>One rule for the draws of a flat game (layout: <see cref="DepthRule"/> in native/depth_hook/src/depth_block.h).</summary>
internal readonly record struct DepthRule(uint Blend, uint MinWidth, uint MaxWidth, uint MinHeight, uint MaxHeight,
    uint MinCount, uint MaxCount, float MinRatio, uint When, int Layer, uint Starts);

/// <summary>What the depth hook in a game reports.</summary>
internal readonly record struct DepthInfo(DepthStatus Status, int Width, int Height, bool Reversed, long Frames, IReadOnlyList<DepthCandidate> Candidates,
    double CostMicroseconds, int LayerCount, int LayerColumns, int TileWidth, int TileHeight, IReadOnlyList<float> LayerDepths,
    int SentKind = 0, int PlanId = 0, bool RulesActive = false);

/// <summary>
/// The memory shared with the depth hook DLL in one game process
/// (layout: native/depth_hook/src/depth_block.h, keep both in step).
/// </summary>
internal sealed class DepthBlock : IDisposable
{
    public const uint Magic = 0x50454458;
    public const int Version = 3, MaxCandidates = 16, MaxLayers = 16, MaxRules = 16;
    private const int HeartbeatAt = 8, RequestAt = 16, AreaXAt = 20, AreaYAt = 24, AreaWidthAt = 28, AreaHeightAt = 32,
        LayerLimitAt = 36, StatusAt = 40, HookReadyAt = 44, WidthAt = 48, HeightAt = 52, ReversedAt = 60,
        FramesAt = 64, CandidateCountAt = 72, CostAt = 76, LayerCountAt = 80, LayerColumnsAt = 84, TileWidthAt = 88,
        TileHeightAt = 92, LayerDepthsAt = 96, CandidatesAt = 160, CandidateSize = 32, RuleCountAt = 672,
        SentKindAt = 676, PlanIdAt = 680, RulesActiveAt = 684, RulesAt = 688, RuleSize = 44;
    private const int CandidateWidthAt = 0, CandidateHeightAt = 4, CandidateFormatAt = 8, CandidateSamplesAt = 12,
        CandidateDrawsAt = 16, CandidateClearAt = 20, CandidateChosenAt = 24;
    private const int RuleBlendAt = 0, RuleMinWidthAt = 4, RuleMaxWidthAt = 8, RuleMinHeightAt = 12,
        RuleMaxHeightAt = 16, RuleMinCountAt = 20, RuleMaxCountAt = 24, RuleMinRatioAt = 28, RuleWhenAt = 32,
        RuleLayerAt = 36, RuleStartsAt = 40;
    public const int Size = RulesAt + MaxRules * RuleSize;

    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;

    public static string MapName(int pid) => $@"Local\xrcade-depth-{pid}";

    private DepthBlock(MemoryMappedFile map, MemoryMappedViewAccessor view)
    {
        _map = map;
        _view = view;
    }

#pragma warning disable CA1416 // XRCade only runs on Windows
    /// <summary>The block of process <paramref name="pid"/>, or null while the DLL has none.</summary>
    public static DepthBlock Open(int pid)
    {
        MemoryMappedFile map = null;
        MemoryMappedViewAccessor view = null;
        try
        {
            map = MemoryMappedFile.OpenExisting(MapName(pid), MemoryMappedFileRights.ReadWrite);
            view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
            if (view.Capacity < CandidatesAt)
            {
                view.Dispose();
                map.Dispose();
                return null;
            }
            return new DepthBlock(map, view);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        view?.Dispose();
        map?.Dispose();
        return null;
    }
#pragma warning restore CA1416

    /// <summary>The hook has written its magic, which it does once its functions are in.</summary>
    public bool Answers => _view.ReadUInt32(0) == Magic;

    /// <summary>Magic and version match this XRCade.</summary>
    public bool Fits => Answers && _view.ReadUInt32(4) == Version;

    /// <summary>The hook functions are in the game.</summary>
    public bool HookReady => _view.ReadInt32(HookReadyAt) != 0;

    /// <summary>Keeps the DLL awake for <see cref="Beat"/>'s value plus the two seconds in the header.</summary>
    public void Beat(long nowMs) => _view.Write(HeartbeatAt, nowMs);

    /// <summary>Lets the DLL sleep at its next chance.</summary>
    public void Sleep() => _view.Write(HeartbeatAt, 0L);

    /// <summary>What the hook sends, which part of the window and how many layers at most.</summary>
    public void Configure(DepthRequest request, float x, float y, float width, float height, int layerLimit) =>
        Configure(request, x, y, width, height, layerLimit, ReadOnlySpan<DepthRule>.Empty);

    /// <summary>What the hook sends, which part of the window, how many layers at most and the layer rules.</summary>
    public void Configure(DepthRequest request, float x, float y, float width, float height, int layerLimit,
        ReadOnlySpan<DepthRule> rules)
    {
        _view.Write(RequestAt, (uint)request);
        _view.Write(AreaXAt, x);
        _view.Write(AreaYAt, y);
        _view.Write(AreaWidthAt, width);
        _view.Write(AreaHeightAt, height);
        _view.Write(LayerLimitAt, (uint)Math.Clamp(layerLimit, 2, MaxLayers));
        int count = Math.Min(rules.Length, MaxRules);
        for (int i = 0; i < count; i++)
        {
            long at = RulesAt + (long)i * RuleSize;
            DepthRule rule = rules[i];
            _view.Write(at + RuleBlendAt, rule.Blend);
            _view.Write(at + RuleMinWidthAt, rule.MinWidth);
            _view.Write(at + RuleMaxWidthAt, rule.MaxWidth);
            _view.Write(at + RuleMinHeightAt, rule.MinHeight);
            _view.Write(at + RuleMaxHeightAt, rule.MaxHeight);
            _view.Write(at + RuleMinCountAt, rule.MinCount);
            _view.Write(at + RuleMaxCountAt, rule.MaxCount);
            _view.Write(at + RuleMinRatioAt, rule.MinRatio);
            _view.Write(at + RuleWhenAt, rule.When);
            _view.Write(at + RuleLayerAt, rule.Layer);
            _view.Write(at + RuleStartsAt, rule.Starts);
        }
        // Last, so the DLL never reads a rule that is only half written.
        _view.Write(RuleCountAt, (uint)count);
    }

    public DepthInfo Read()
    {
        Thread.MemoryBarrier();
        long room = (_view.Capacity - CandidatesAt) / CandidateSize;
        int count = Math.Clamp(_view.ReadInt32(CandidateCountAt), 0, (int)Math.Min(MaxCandidates, room));
        var candidates = new DepthCandidate[count];
        for (int i = 0; i < count; i++)
        {
            long at = CandidatesAt + (long)i * CandidateSize;
            candidates[i] = new DepthCandidate(_view.ReadInt32(at + CandidateWidthAt), _view.ReadInt32(at + CandidateHeightAt),
                _view.ReadInt32(at + CandidateFormatAt), _view.ReadInt32(at + CandidateSamplesAt),
                _view.ReadSingle(at + CandidateDrawsAt), _view.ReadSingle(at + CandidateClearAt), _view.ReadInt32(at + CandidateChosenAt));
        }
        int layerCount = Math.Clamp(_view.ReadInt32(LayerCountAt), 0, MaxLayers);
        var depths = new float[MaxLayers];
        for (int i = 0; i < depths.Length; i++)
            depths[i] = _view.ReadSingle(LayerDepthsAt + i * 4);
        var info = new DepthInfo((DepthStatus)_view.ReadInt32(StatusAt), _view.ReadInt32(WidthAt), _view.ReadInt32(HeightAt),
            _view.ReadInt32(ReversedAt) != 0, _view.ReadInt64(FramesAt), candidates, _view.ReadUInt32(CostAt) / 1000.0,
            layerCount, _view.ReadInt32(LayerColumnsAt), _view.ReadInt32(TileWidthAt), _view.ReadInt32(TileHeightAt), depths,
            (int)_view.ReadUInt32(SentKindAt), (int)_view.ReadUInt32(PlanIdAt), _view.ReadUInt32(RulesActiveAt) != 0);
        Thread.MemoryBarrier();
        return info;
    }

    public void Dispose()
    {
        _view.Dispose();
        _map.Dispose();
    }
}
