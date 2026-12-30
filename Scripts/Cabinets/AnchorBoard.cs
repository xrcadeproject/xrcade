using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Xrcade.Cabinets;

/// <summary>Where a cabinet stands and which way it faces. No Godot types, see tests/Anchors.Tests.</summary>
public readonly record struct AnchorPose(float X, float Z, float Yaw);

/// <summary>The floor of a room, in metres.</summary>
public readonly record struct Floor(float MinX, float MinZ, float MaxX, float MaxZ);

/// <summary>A place for a cabinet. MaxWidth 0: any. Added: made by a player, not by the room. Moved: its pose was changed.</summary>
public sealed record Anchor(string Id, string Label, AnchorPose Pose, float MaxWidth, bool Added, bool Moved = false);

/// <summary>A cabinet of a player standing at a place.</summary>
public readonly record struct Claim(string Anchor, int Owner, string Cabinet, float Width);

/// <summary>Movable cabinet places that the players of one room share. No Godot types, see tests/Anchors.Tests.</summary>
public sealed class AnchorBoard
{
    public const int Most = 8;
    public const int MaxRead = 64;

    private const int LongestText = 64, LongestTextBytes = LongestText * 4;
    private const float Depth = 1.2f, Clear = 0.05f, Grid = 0.25f, SnapLength = 0.05f, SnapAngle = MathF.PI / 12f;
    private const float FloorTolerance = 0.00001f;
    private const int Magic = 0x58414E43;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private readonly List<Anchor> _anchors;
    private readonly List<Claim> _claims;
    private readonly IReadOnlyList<Anchor> _anchorView;
    private readonly IReadOnlyList<Claim> _claimView;

    public string Room { get; }
    public Floor Floor { get; }
    /// <summary>Goes up by one with every change.</summary>
    public int Revision { get; private set; }
    public IReadOnlyList<Anchor> Anchors { get; }
    public IReadOnlyList<Claim> Claims { get; }

    /// <summary>Keeps the revision going up when a shared room replaces its board.</summary>
    internal void RaiseRevision(int atLeast)
    {
        if (Revision < atLeast)
            Revision = atLeast;
    }

    public AnchorBoard(string room, Floor floor, IEnumerable<Anchor> anchors)
    {
        _anchors = new List<Anchor>();
        if (anchors != null)
            _anchors.AddRange(anchors);
        _anchorView = _anchors.AsReadOnly();
        _claims = new List<Claim>();
        _claimView = _claims.AsReadOnly();
        Room = room ?? "";
        Floor = floor;
        Anchors = _anchorView;
        Claims = _claimView;
    }

    /// <summary>Puts a player's cabinet on a place. "" when done, else a sentence for the player.</summary>
    public string Take(int owner, string cabinet, float width, string anchor)
    {
        int anchorIndex = IndexOf(anchor);
        if (anchorIndex < 0)
            return "This place is gone";
        Anchor target = _anchors[anchorIndex];
        int targetClaim = ClaimIndexAt(target.Id);
        if (targetClaim >= 0 && _claims[targetClaim].Owner != owner)
            return "Another player has this place";
        if (cabinet == null)
            return "That cabinet has no name";
        if (!ValidWidth(width) || !Fits(target, width))
            return "Too wide for this place";

        int existingIndex = ClaimIndexOf(owner, cabinet);
        Claim? existing = existingIndex >= 0 ? _claims[existingIndex] : null;
        Claim? ownOther = targetClaim >= 0 ? _claims[targetClaim] : null;
        if (ownOther is { } here && Same(here.Cabinet, cabinet))
        {
            if (OverlapsAny(target, width, targetClaim, -1))
                return "Too close to another cabinet";
            if (here.Width == width)
                return "";
            _claims[targetClaim] = here with { Width = width };
            Revision++;
            return "";
        }

        if (OverlapsAny(target, width, targetClaim, existingIndex))
            return "Too close to another cabinet";

        var next = new List<Claim>(_claims.Count + 1);
        for (int i = 0; i < _claims.Count; i++)
        {
            if (i != targetClaim && i != existingIndex)
                next.Add(_claims[i]);
        }
        Claim moved = new(target.Id, owner, cabinet, width);
        if (ownOther is { } displaced && existing is { } from)
        {
            Anchor oldAnchor = _anchors[IndexOf(from.Anchor)];
            if (Fits(oldAnchor, displaced.Width))
            {
                var swap = new List<Claim>(next)
                {
                    moved,
                    new Claim(oldAnchor.Id, displaced.Owner, displaced.Cabinet, displaced.Width),
                };
                if (ClaimsValid(swap))
                {
                    _claims.Clear();
                    _claims.AddRange(swap);
                    Revision++;
                    return "";
                }
            }
        }
        next.Add(moved);
        _claims.Clear();
        _claims.AddRange(next);
        Revision++;
        return "";
    }

    /// <summary>
    /// Keeps the cabinet where it already stands, else takes the nearest free fitting place, else makes a
    /// new place on free floor. "" when done, else a sentence for the player.
    /// </summary>
    public string Place(int owner, string cabinet, float width, AnchorPose near)
    {
        if (cabinet == null)
            return "That cabinet has no name";
        if (ClaimOf(owner, cabinet) is not null)
            return "";
        if (!ValidWidth(width))
            return "Too wide for this place";
        if (!Finite(near))
            return "That is not a place";

        Anchor best = null;
        float bestDistance = float.PositiveInfinity;
        foreach (Anchor anchor in _anchors)
        {
            if (ClaimIndexAt(anchor.Id) >= 0 || !Fits(anchor, width) || !UsableForPlace(anchor, width))
                continue;
            float dx = anchor.Pose.X - near.X, dz = anchor.Pose.Z - near.Z;
            float distance = dx * dx + dz * dz;
            if (best == null || distance < bestDistance)
            {
                best = anchor;
                bestDistance = distance;
            }
        }
        if (best != null)
        {
            _claims.Add(new Claim(best.Id, owner, cabinet, width));
            Revision++;
            return "";
        }

        if (_anchors.Count >= Most)
            return "No more places in this room";

        float yaw = Wrap(near.Yaw);
        float cos = MathF.Abs(MathF.Cos(yaw)), sin = MathF.Abs(MathF.Sin(yaw));
        float halfWidth = width / 2f, halfDepth = Depth / 2f;
        float extendsX = cos * halfWidth + sin * halfDepth;
        float extendsZ = sin * halfWidth + cos * halfDepth;
        int fromX = (int)MathF.Ceiling(Floor.MinX / Grid - FloorTolerance / Grid);
        int toX = (int)MathF.Floor(Floor.MaxX / Grid + FloorTolerance / Grid);
        int fromZ = (int)MathF.Ceiling(Floor.MinZ / Grid - FloorTolerance / Grid);
        int toZ = (int)MathF.Floor(Floor.MaxZ / Grid + FloorTolerance / Grid);
        AnchorPose chosen = default;
        float chosenDistance = float.PositiveInfinity;
        bool found = false;
        for (int zi = fromZ; zi <= toZ; zi++)
        {
            float z = zi * Grid;
            if (z - extendsZ < Floor.MinZ - FloorTolerance || z + extendsZ > Floor.MaxZ + FloorTolerance)
                continue;
            for (int xi = fromX; xi <= toX; xi++)
            {
                float x = xi * Grid;
                if (x - extendsX < Floor.MinX - FloorTolerance || x + extendsX > Floor.MaxX + FloorTolerance)
                    continue;
                var candidate = new AnchorPose(x, z, yaw);
                if (OverlapsClaim(candidate, width))
                    continue;
                float dx = x - near.X, dz = z - near.Z;
                float distance = dx * dx + dz * dz;
                if (!found || distance < chosenDistance)
                {
                    found = true;
                    chosen = candidate;
                    chosenDistance = distance;
                }
            }
        }
        if (!found)
            return "No room for this cabinet";

        int number = 1;
        while (HasAnchor($"anchor_{number}"))
            number++;
        string id = $"anchor_{number}";
        _anchors.Add(new Anchor(id, $"Place {number}", chosen, 0, true));
        _claims.Add(new Claim(id, owner, cabinet, width));
        Revision++;
        return "";
    }

    /// <summary>Removes a player's cabinet from the place it stands on.</summary>
    public bool Leave(int owner, string cabinet)
    {
        int index = ClaimIndexOf(owner, cabinet);
        if (index < 0)
            return false;
        _claims.RemoveAt(index);
        Revision++;
        return true;
    }

    /// <summary>Removes all cabinets of a player.</summary>
    public bool LeaveAll(int owner)
    {
        if (_claims.RemoveAll(c => c.Owner == owner) == 0)
            return false;
        Revision++;
        return true;
    }

    /// <summary>Moves a place. A claimed place only by its owner. "" when done, else a sentence.</summary>
    public string Move(int by, string anchor, AnchorPose pose)
    {
        int anchorIndex = IndexOf(anchor);
        if (anchorIndex < 0)
            return "This place is gone";
        Anchor current = _anchors[anchorIndex];
        int claimIndex = ClaimIndexAt(current.Id);
        if (claimIndex >= 0 && _claims[claimIndex].Owner != by)
            return "Another player has this place";
        if (!Finite(pose))
            return "That is not a place";
        if (!Inside(pose))
            return "Outside of the room";
        AnchorPose turned = new(pose.X, pose.Z, Wrap(pose.Yaw));
        if (turned == current.Pose)
            return "";
        if (claimIndex >= 0)
        {
            Claim claim = _claims[claimIndex];
            for (int i = 0; i < _claims.Count; i++)
            {
                if (i == claimIndex)
                    continue;
                Anchor other = _anchors[IndexOf(_claims[i].Anchor)];
                if (TooClose(turned, claim.Width, other.Pose, _claims[i].Width))
                    return "Too close to another cabinet";
            }
        }
        _anchors[anchorIndex] = current with { Pose = turned, Moved = true };
        Revision++;
        return "";
    }

    /// <summary>Adds a place for a player. Its id is anchor_1, anchor_2 and so on, the first unused one.</summary>
    public string Add(AnchorPose pose, out string id)
    {
        id = "";
        if (_anchors.Count >= Most)
            return "No more places in this room";
        if (!Finite(pose))
            return "That is not a place";
        int number = 1;
        while (HasAnchor($"anchor_{number}"))
            number++;
        string newId = $"anchor_{number}";
        _anchors.Add(new Anchor(newId, $"Place {number}", new AnchorPose(pose.X, pose.Z, Wrap(pose.Yaw)), 0, true));
        Revision++;
        id = newId;
        return "";
    }

    /// <summary>Removes a place made by a player, when no cabinet stands on it.</summary>
    public string Remove(string anchor)
    {
        int index = IndexOf(anchor);
        if (index < 0)
            return "This place is gone";
        Anchor found = _anchors[index];
        if (!found.Added)
            return "This place belongs to the room";
        if (ClaimIndexAt(found.Id) >= 0)
            return "A cabinet stands here";
        _anchors.RemoveAt(index);
        Revision++;
        return "";
    }

    public Claim? ClaimAt(string anchor)
    {
        int index = ClaimIndexAt(anchor);
        return index >= 0 ? _claims[index] : null;
    }

    public Claim? ClaimOf(int owner, string cabinet)
    {
        int index = ClaimIndexOf(owner, cabinet);
        return index >= 0 ? _claims[index] : null;
    }

    public void Write(BinaryWriter to)
    {
        if (to == null)
            throw new ArgumentNullException(nameof(to));
        to.Write(Magic);
        to.Write(Room);
        to.Write(Floor.MinX);
        to.Write(Floor.MinZ);
        to.Write(Floor.MaxX);
        to.Write(Floor.MaxZ);
        to.Write(Revision);
        to.Write(Anchors.Count);
        foreach (Anchor anchor in Anchors)
        {
            to.Write(anchor.Id);
            to.Write(anchor.Label);
            to.Write(anchor.Pose.X);
            to.Write(anchor.Pose.Z);
            to.Write(anchor.Pose.Yaw);
            to.Write(anchor.MaxWidth);
            to.Write(anchor.Added);
            to.Write(anchor.Moved);
        }
        to.Write(Claims.Count);
        foreach (Claim claim in Claims)
        {
            to.Write(claim.Anchor);
            to.Write(claim.Owner);
            to.Write(claim.Cabinet);
            to.Write(claim.Width);
        }
    }

    /// <summary>Reads what <see cref="Write"/> wrote. Anything wrong throws IOException.</summary>
    public static AnchorBoard Read(BinaryReader from)
    {
        if (from == null)
            throw new IOException("No reader");
        try
        {
            if (from.ReadInt32() != Magic)
                throw new IOException("Not an anchor board");
            string room = ReadText(from);
            var floor = new Floor(from.ReadSingle(), from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
            if (!ValidFloor(floor))
                throw new IOException("The floor is not valid");
            int revision = from.ReadInt32();
            if (revision < 0)
                throw new IOException("The revision is negative");
            int anchorCount = from.ReadInt32();
            if (anchorCount < 0 || anchorCount > MaxRead)
                throw new IOException("The number of places is wrong");
            var anchors = new List<Anchor>(anchorCount);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < anchorCount; i++)
            {
                string id = ReadText(from);
                string label = ReadText(from);
                var pose = new AnchorPose(from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
                float maxWidth = from.ReadSingle();
                int added = from.ReadByte();
                if (added < 0 || added > 1)
                    throw new IOException("The added flag is wrong");
                int moved = from.ReadByte();
                if (moved < 0 || moved > 1)
                    throw new IOException("The moved flag is wrong");
                var anchor = new Anchor(id, label, pose, maxWidth, added == 1, moved == 1);
                if (!ValidAnchor(anchor) || !ids.Add(anchor.Id))
                    throw new IOException("A place is not valid");
                anchors.Add(anchor);
            }
            int claimCount = from.ReadInt32();
            if (claimCount < 0 || claimCount > MaxRead || claimCount > anchorCount)
                throw new IOException("The number of claims is wrong");
            var claims = new List<Claim>(claimCount);
            var claimedAnchors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < claimCount; i++)
            {
                string anchorId = ReadText(from);
                int owner = from.ReadInt32();
                string cabinet = ReadText(from);
                float width = from.ReadSingle();
                Anchor anchor = FindAnchor(anchors, anchorId);
                if (anchor == null || !ValidWidth(width) || !Fits(anchor, width)
                    || !claimedAnchors.Add(anchor.Id))
                    throw new IOException("A claim is not valid");
                foreach (Claim other in claims)
                {
                    if (other.Owner == owner && Same(other.Cabinet, cabinet))
                        throw new IOException("Two claims use the same cabinet");
                }
                claims.Add(new Claim(anchor.Id, owner, cabinet, width));
            }
            for (int i = 0; i < claims.Count; i++)
            {
                Anchor first = FindAnchor(anchors, claims[i].Anchor);
                for (int j = i + 1; j < claims.Count; j++)
                {
                    Anchor second = FindAnchor(anchors, claims[j].Anchor);
                    if (UntouchedOwn(first, second))
                        continue;
                    if (TooClose(first.Pose, claims[i].Width, second.Pose, claims[j].Width))
                        throw new IOException("Two claimed cabinets overlap");
                }
            }
            var board = new AnchorBoard(room, floor, anchors);
            board.Revision = revision;
            board._claims.AddRange(claims);
            return board;
        }
        catch (IOException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new IOException("The anchor board is damaged", e);
        }
    }

    /// <summary>Rounds to 5 cm and 15 degrees, with the yaw in -pi..pi.</summary>
    public static AnchorPose Snap(AnchorPose pose)
    {
        return new AnchorPose(
            SnapTo(pose.X, SnapLength),
            SnapTo(pose.Z, SnapLength),
            Wrap(SnapTo(pose.Yaw, SnapAngle)));
    }

    private static float SnapTo(float value, float step) => MathF.Round(value / step) * step;

    private static float Wrap(float yaw)
    {
        yaw %= MathF.Tau;
        if (yaw > MathF.PI)
            yaw -= MathF.Tau;
        else if (yaw <= -MathF.PI)
            yaw += MathF.Tau;
        return yaw;
    }

    private static bool Finite(AnchorPose pose) =>
        float.IsFinite(pose.X) && float.IsFinite(pose.Z) && float.IsFinite(pose.Yaw);

    private static bool ValidWidth(float width) =>
        float.IsFinite(width) && width >= 0 && width <= 5;

    private static bool ValidFloor(Floor floor) =>
        float.IsFinite(floor.MinX) && float.IsFinite(floor.MinZ) &&
        float.IsFinite(floor.MaxX) && float.IsFinite(floor.MaxZ) &&
        floor.MinX <= floor.MaxX && floor.MinZ <= floor.MaxZ;

    private static bool ValidAnchor(Anchor anchor) =>
        anchor.Id != null && anchor.Id.Length <= LongestText &&
        anchor.Label != null && anchor.Label.Length <= LongestText &&
        Finite(anchor.Pose) && float.IsFinite(anchor.MaxWidth) && anchor.MaxWidth >= 0 && anchor.MaxWidth <= 5;

    private static bool Fits(Anchor anchor, float width) =>
        anchor.MaxWidth <= 0 || width <= anchor.MaxWidth;

    private static bool Same(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private bool HasAnchor(string id) => IndexOf(id) >= 0;

    private static Anchor FindAnchor(IReadOnlyList<Anchor> anchors, string id)
    {
        for (int i = 0; i < anchors.Count; i++)
        {
            if (Same(anchors[i].Id, id))
                return anchors[i];
        }
        return null;
    }

    private int IndexOf(string id)
    {
        for (int i = 0; i < _anchors.Count; i++)
        {
            if (Same(_anchors[i].Id, id))
                return i;
        }
        return -1;
    }

    private int ClaimIndexAt(string anchor)
    {
        for (int i = 0; i < _claims.Count; i++)
        {
            if (Same(_claims[i].Anchor, anchor))
                return i;
        }
        return -1;
    }

    private int ClaimIndexOf(int owner, string cabinet)
    {
        for (int i = 0; i < _claims.Count; i++)
        {
            if (_claims[i].Owner == owner && Same(_claims[i].Cabinet, cabinet))
                return i;
        }
        return -1;
    }

    private bool Inside(AnchorPose pose) =>
        pose.X >= Floor.MinX - FloorTolerance && pose.X <= Floor.MaxX + FloorTolerance &&
        pose.Z >= Floor.MinZ - FloorTolerance && pose.Z <= Floor.MaxZ + FloorTolerance;

    private bool OverlapsAny(Anchor target, float width, int skipFirst, int skipSecond)
    {
        for (int i = 0; i < _claims.Count; i++)
        {
            if (i == skipFirst || i == skipSecond)
                continue;
            Anchor other = _anchors[IndexOf(_claims[i].Anchor)];
            if (UntouchedOwn(target, other))
                continue;
            if (TooClose(target.Pose, width, other.Pose, _claims[i].Width))
                return true;
        }
        return false;
    }

    private bool OverlapsClaim(Anchor target, float width)
    {
        for (int i = 0; i < _claims.Count; i++)
        {
            Anchor other = _anchors[IndexOf(_claims[i].Anchor)];
            if (UntouchedOwn(target, other))
                continue;
            if (TooClose(target.Pose, width, other.Pose, _claims[i].Width))
                return true;
        }
        return false;
    }

    private bool OverlapsClaim(AnchorPose pose, float width)
    {
        for (int i = 0; i < _claims.Count; i++)
        {
            Anchor other = _anchors[IndexOf(_claims[i].Anchor)];
            if (TooClose(pose, width, other.Pose, _claims[i].Width))
                return true;
        }
        return false;
    }

    private bool UsableForPlace(Anchor anchor, float width)
    {
        if (OverlapsClaim(anchor, width))
            return false;
        float reserved = anchor.MaxWidth > 0 ? anchor.MaxWidth : 1f;
        return !OverlapsClaim(anchor, reserved);
    }

    private bool ClaimsValid(List<Claim> claims)
    {
        for (int i = 0; i < claims.Count; i++)
        {
            Anchor first = _anchors[IndexOf(claims[i].Anchor)];
            for (int j = i + 1; j < claims.Count; j++)
            {
                if (Same(claims[i].Anchor, claims[j].Anchor))
                    return false;
                if (claims[i].Owner == claims[j].Owner && Same(claims[i].Cabinet, claims[j].Cabinet))
                    return false;
                Anchor second = _anchors[IndexOf(claims[j].Anchor)];
                if (UntouchedOwn(first, second))
                    continue;
                if (TooClose(first.Pose, claims[i].Width, second.Pose, claims[j].Width))
                    return false;
            }
        }
        return true;
    }

    private static bool UntouchedOwn(Anchor first, Anchor second) =>
        !first.Added && !first.Moved && !second.Added && !second.Moved;

    private static bool TooClose(AnchorPose a, float widthA, AnchorPose b, float widthB)
    {
        float cosA = MathF.Cos(a.Yaw), sinA = MathF.Sin(a.Yaw);
        float cosB = MathF.Cos(b.Yaw), sinB = MathF.Sin(b.Yaw);
        float dx = b.X - a.X, dz = b.Z - a.Z;
        if (ClearOn(dx, dz, cosA, -sinA, cosA, -sinA, sinA, cosA, widthA, cosB, -sinB, sinB, cosB, widthB))
            return false;
        if (ClearOn(dx, dz, sinA, cosA, cosA, -sinA, sinA, cosA, widthA, cosB, -sinB, sinB, cosB, widthB))
            return false;
        if (ClearOn(dx, dz, cosB, -sinB, cosA, -sinA, sinA, cosA, widthA, cosB, -sinB, sinB, cosB, widthB))
            return false;
        if (ClearOn(dx, dz, sinB, cosB, cosA, -sinA, sinA, cosA, widthA, cosB, -sinB, sinB, cosB, widthB))
            return false;
        return true;
    }

    private static bool ClearOn(float dx, float dz, float nx, float nz,
        float uAx, float uAz, float vAx, float vAz, float widthA,
        float uBx, float uBz, float vBx, float vBz, float widthB)
    {
        float distance = MathF.Abs(dx * nx + dz * nz);
        float radiusA = MathF.Abs(uAx * nx + uAz * nz) * (widthA / 2f) + MathF.Abs(vAx * nx + vAz * nz) * (Depth / 2f);
        float radiusB = MathF.Abs(uBx * nx + uBz * nz) * (widthB / 2f) + MathF.Abs(vBx * nx + vBz * nz) * (Depth / 2f);
        return distance - (radiusA + radiusB) >= Clear;
    }

    private static string ReadText(BinaryReader from)
    {
        int count = 0, shift = 0;
        bool done = false;
        for (int i = 0; i < 5; i++)
        {
            int value = from.ReadByte();
            if (value < 0)
                throw new EndOfStreamException("the data ends in a text");
            count |= (value & 0x7F) << shift;
            if ((value & 0x80) == 0)
            {
                done = true;
                break;
            }
            shift += 7;
        }
        if (!done || count < 0 || count > LongestTextBytes)
            throw new IOException("the text length is wrong");
        byte[] bytes = from.ReadBytes(count);
        if (bytes.Length != count)
            throw new EndOfStreamException("the data ends in a text");
        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException e)
        {
            throw new IOException("the text is not UTF-8", e);
        }
        if (text.Length > LongestText)
            throw new IOException("the text is too long");
        return text;
    }
}
