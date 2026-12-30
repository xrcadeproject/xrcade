using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xrcade.Cabinets;

const int BoardMagic = 0x58414E43;

int failed = 0;
int printed = 0;

void Fail(string message)
{
    failed++;
    if (printed++ < 40)
        Console.WriteLine("FAIL  " + message);
}

void Check(bool ok, string what)
{
    if (!ok)
        Fail(what);
}

void CheckText(string got, string expected, string what)
{
    if (got != expected)
        Fail($"{what}: '{got}', expected '{expected}'");
}

void CheckNear(float got, float expected, string what, float tolerance = 0.001f)
{
    if (MathF.Abs(got - expected) > tolerance)
        Fail($"{what}: {got}, expected {expected}");
}

Floor bigFloor = new(-20, -20, 20, 20);

Anchor PlaceAnchor(string id, float x, float z, float yaw = 0, float maxWidth = 0, bool added = false) =>
    new(id, id, new AnchorPose(x, z, yaw), maxWidth, added);

AnchorBoard Board(params Anchor[] anchors) => new("arcade", bigFloor, anchors);

byte[] Bytes(AnchorBoard board)
{
    using var stream = new MemoryStream();
    using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
        board.Write(writer);
    return stream.ToArray();
}

AnchorBoard RoundTrip(AnchorBoard board)
{
    using var stream = new MemoryStream(Bytes(board));
    using var reader = new BinaryReader(stream, Encoding.UTF8);
    return AnchorBoard.Read(reader);
}

bool SameBoard(AnchorBoard first, AnchorBoard second) =>
    first.Room == second.Room && first.Floor == second.Floor && first.Revision == second.Revision &&
    first.Anchors.SequenceEqual(second.Anchors) && first.Claims.SequenceEqual(second.Claims);

void CheckSameBoard(AnchorBoard got, AnchorBoard expected, string what)
{
    Check(got != null && expected != null && SameBoard(got, expected), what);
}

bool SameState(Anchor[] anchors, Claim[] claims, AnchorBoard board) =>
    anchors.SequenceEqual(board.Anchors) && claims.SequenceEqual(board.Claims);

void Changed(AnchorBoard board, Func<string> call, string what)
{
    Anchor[] anchors = board.Anchors.ToArray();
    Claim[] claims = board.Claims.ToArray();
    int revision = board.Revision;
    string got = call();
    CheckText(got, "", what);
    Check(board.Revision == revision + 1, what + ": revision goes up by one");
    Check(!SameState(anchors, claims, board), what + ": board changed");
}

void Kept(AnchorBoard board, Func<string> call, string what)
{
    byte[] before = Bytes(board);
    int revision = board.Revision;
    string got = call();
    CheckText(got, "", what);
    Check(board.Revision == revision, what + ": revision stays");
    Check(Bytes(board).SequenceEqual(before), what + ": board unchanged");
}

void Refused(AnchorBoard board, Func<string> call, string expected, string what)
{
    byte[] before = Bytes(board);
    int revision = board.Revision;
    string got = call();
    CheckText(got, expected, what);
    Check(board.Revision == revision, what + ": revision stays");
    Check(Bytes(board).SequenceEqual(before), what + ": board unchanged");
}

void RefusedReason(AnchorBoard board, Func<string> call, string what)
{
    byte[] before = Bytes(board);
    int revision = board.Revision;
    string got = call();
    Check(!string.IsNullOrEmpty(got), what + ": gives a reason");
    Check(board.Revision == revision, what + ": revision stays");
    Check(Bytes(board).SequenceEqual(before), what + ": board unchanged");
}

void BadText(Func<List<Anchor>> call, string what)
{
    try
    {
        call();
    }
    catch (IOException)
    {
        return;
    }
    catch (Exception e)
    {
        Fail($"{what}: threw {e.GetType().Name} instead of IOException");
        return;
    }
    Fail($"{what}: accepted");
}

void LeaveResult(AnchorBoard board, Func<bool> call, bool expected, string what)
{
    byte[] before = Bytes(board);
    int revision = board.Revision;
    bool got = call();
    Check(got == expected, what + ": result should be " + expected);
    Check(board.Revision == revision + (expected ? 1 : 0), what + ": revision");
    Check(Bytes(board).SequenceEqual(before) == !expected, what + ": board change");
}

(float X, float Z)[] Corners(AnchorPose pose, float width)
{
    float c = MathF.Cos(pose.Yaw), s = MathF.Sin(pose.Yaw), hw = width / 2f, hd = 0.6f;
    return new[]
    {
        (pose.X + hw * c + hd * s, pose.Z - hw * s + hd * c),
        (pose.X - hw * c + hd * s, pose.Z + hw * s + hd * c),
        (pose.X + hw * c - hd * s, pose.Z - hw * s - hd * c),
        (pose.X - hw * c - hd * s, pose.Z + hw * s - hd * c),
    };
}

bool TestOverlap(AnchorPose first, float widthFirst, AnchorPose second, float widthSecond)
{
    var a = Corners(first, widthFirst);
    var b = Corners(second, widthSecond);
    var axes = new[]
    {
        (MathF.Cos(first.Yaw), -MathF.Sin(first.Yaw)), (MathF.Sin(first.Yaw), MathF.Cos(first.Yaw)),
        (MathF.Cos(second.Yaw), -MathF.Sin(second.Yaw)), (MathF.Sin(second.Yaw), MathF.Cos(second.Yaw)),
    };
    foreach (var (ax, az) in axes)
    {
        float minA = float.MaxValue, maxA = float.MinValue, minB = float.MaxValue, maxB = float.MinValue;
        foreach (var (x, z) in a)
        {
            float value = x * ax + z * az;
            minA = MathF.Min(minA, value);
            maxA = MathF.Max(maxA, value);
        }
        foreach (var (x, z) in b)
        {
            float value = x * ax + z * az;
            minB = MathF.Min(minB, value);
            maxB = MathF.Max(maxB, value);
        }
        float gap = MathF.Max(minB - maxA, minA - maxB);
        if (gap >= 0.05f)
            return false;
    }
    return true;
}

var basic = new AnchorBoard("Arcade", new Floor(-5, -6, 5, 6), new[]
{
    PlaceAnchor("left", -2, 0, 0, 1.5f), PlaceAnchor("right", 2, 0),
});
CheckText(basic.Room, "Arcade", "room kept");
Check(basic.Floor == new Floor(-5, -6, 5, 6), "floor kept");
Check(basic.Revision == 0, "revision starts at zero");
Check(basic.Anchors.Count == 2 && !basic.Anchors[0].Added, "room anchors kept");
Check(basic.Claims.Count == 0, "claims start empty");

Changed(basic, () => basic.Take(1, "Ring", 1f, "LEFT"), "take ignores anchor case");
Check(basic.ClaimAt("left") is Claim taken && taken.Owner == 1 && taken.Cabinet == "Ring" && taken.Width == 1f && taken.Anchor == "left", "claim stores details");
Check(basic.ClaimOf(1, "RING") is Claim found && found.Anchor == "left", "claim of owner ignores cabinet case");
Check(basic.ClaimAt("missing") == null && basic.ClaimOf(2, "ring") == null, "missing claims are null");
Kept(basic, () => basic.Take(1, "ring", 1f, "left"), "same take changes nothing");
Changed(basic, () => basic.Take(1, "Ring", 1.2f, "left"), "take same cabinet here updates width");
Check(basic.ClaimAt("left") is Claim resized && resized.Width == 1.2f && basic.Claims.Count == 1, "claim width updated in place");
Kept(basic, () => basic.Take(1, "Ring", 1.2f, "left"), "same take with same width keeps revision");
Changed(basic, () => basic.Take(1, "Ring", 1f, "right"), "take moves existing claim to another anchor");
Check(basic.ClaimAt("left") == null && basic.ClaimAt("right") is Claim moved && moved.Owner == 1 && basic.Claims.Count == 1, "old place freed, claim moved");

var two = Board(PlaceAnchor("one", 0, 0), PlaceAnchor("two", 5, 0), PlaceAnchor("three", 10, 0));
Changed(two, () => two.Take(1, "ring", 1f, "one"), "owner 1 takes cabinet id");
Changed(two, () => two.Take(2, "ring", 1f, "two"), "owner 2 takes same cabinet id elsewhere");
Check(two.Claims.Count == 2 && two.ClaimOf(1, "ring") is Claim first && first.Anchor == "one" && two.ClaimOf(2, "ring") is Claim second && second.Anchor == "two", "two owners may share a cabinet id");
Refused(two, () => two.Take(1, "ring", 1f, "two"), "Another player has this place", "take occupied by other owner");
Changed(two, () => two.Take(1, "RING", 1f, "three"), "owner 1 moves own cabinet to free place");
Check(two.ClaimAt("one") == null && two.ClaimAt("three") is Claim third && third.Owner == 1, "moved claim of owner 1");

var errors = Board(PlaceAnchor("small", 0, 0, 0, 1.5f), PlaceAnchor("any", 5, 0));
Refused(errors, () => errors.Take(1, "cab", 1f, "gone"), "This place is gone", "take unknown place");
Refused(errors, () => errors.Take(1, "cab", 2f, "small"), "Too wide for this place", "take too wide");
Changed(errors, () => errors.Take(1, "cab", 1.5f, "small"), "take at max width fits");
Refused(errors, () => errors.Take(2, "other", 1f, "small"), "Another player has this place", "take occupied place");
Refused(errors, () => errors.Take(1, "huge", 5.1f, "any"), "Too wide for this place", "take width above five");
Refused(errors, () => errors.Take(1, "nan", float.NaN, "any"), "Too wide for this place", "take NaN width");
Changed(errors, () => errors.Take(1, "wide", 5f, "any"), "max width zero takes any valid width");

var swap = Board(PlaceAnchor("a", 0, 0), PlaceAnchor("b", 5, 0));
Changed(swap, () => swap.Take(1, "one", 1.2f, "a"), "swap setup one");
Changed(swap, () => swap.Take(1, "two", 0.8f, "b"), "swap setup two");
Changed(swap, () => swap.Take(1, "two", 0.8f, "a"), "take swaps the owner's two cabinets");
Check(swap.ClaimAt("a") is Claim swapA && swapA.Cabinet == "two" && swapA.Width == 0.8f && swap.ClaimAt("b") is Claim swapB && swapB.Cabinet == "one" && swapB.Width == 1.2f && swap.Claims.Count == 2, "cabinets changed places");

var noFit = Board(PlaceAnchor("a", 0, 0), PlaceAnchor("b", 5, 0, 0, 1f));
Changed(noFit, () => noFit.Take(1, "one", 1.2f, "a"), "narrow swap setup one");
Changed(noFit, () => noFit.Take(1, "two", 0.8f, "b"), "narrow swap setup two");
Changed(noFit, () => noFit.Take(1, "two", 0.8f, "a"), "swap fails fit and other loses claim");
Check(noFit.ClaimAt("a") is Claim noFitA && noFitA.Cabinet == "two" && noFit.ClaimAt("b") == null && noFit.ClaimOf(1, "one") == null && noFit.Claims.Count == 1, "other cabinet lost claim on fit failure");

var blockedSwap = Board(PlaceAnchor("a", 0, 0), PlaceAnchor("b", 5, 0), PlaceAnchor("c", 6f, 0, 0, 0, true));
Changed(blockedSwap, () => blockedSwap.Take(1, "one", 1.2f, "a"), "blocked swap setup one");
Changed(blockedSwap, () => blockedSwap.Take(1, "two", 0.8f, "b"), "blocked swap setup two");
Changed(blockedSwap, () => blockedSwap.Take(2, "block", 1f, "c"), "blocked swap setup block");
Changed(blockedSwap, () => blockedSwap.Take(1, "two", 0.8f, "a"), "swap fails overlap and other loses claim");
Check(blockedSwap.ClaimAt("a") is Claim blockedA && blockedA.Cabinet == "two" && blockedSwap.ClaimAt("b") == null && blockedSwap.ClaimOf(1, "one") == null && blockedSwap.ClaimAt("c") is Claim blockedC && blockedC.Owner == 2, "other cabinet lost claim on overlap failure");

var refuseSwap = Board(PlaceAnchor("a", 0, 0), PlaceAnchor("b", 5, 0), PlaceAnchor("d", 0.7f, 0, 0, 0, true));
Changed(refuseSwap, () => refuseSwap.Take(1, "one", 0.4f, "a"), "swap refusal setup one");
Changed(refuseSwap, () => refuseSwap.Take(1, "two", 1f, "b"), "swap refusal setup two");
Changed(refuseSwap, () => refuseSwap.Take(2, "guard", 0.4f, "d"), "swap refusal setup guard");
Refused(refuseSwap, () => refuseSwap.Take(1, "two", 1f, "a"), "Too close to another cabinet", "swap refused when moved cabinet overlaps");

var replace = Board(PlaceAnchor("a", 0, 0));
Changed(replace, () => replace.Take(1, "one", 1f, "a"), "replace setup");
Changed(replace, () => replace.Take(1, "fresh", 0.8f, "a"), "take another cabinet replaces own cabinet");
Check(replace.ClaimAt("a") is Claim fresh && fresh.Cabinet == "fresh" && replace.ClaimOf(1, "one") == null && replace.Claims.Count == 1, "own other cabinet lost claim");

var turned = Board(PlaceAnchor("a", 0, 0), PlaceAnchor("b", 1.15f, 0));
Changed(turned, () => turned.Take(1, "one", 1f, "a"), "turned footprint setup one");
Changed(turned, () => turned.Take(2, "two", 1f, "b"), "turned footprint setup two");
Refused(turned, () => turned.Move(2, "b", new AnchorPose(1.15f, 0, MathF.PI / 2)), "Too close to another cabinet", "turned footprint overlaps at 1.15 m");
Check(turned.Anchors[1].Pose.Yaw == 0, "refused turn keeps yaw");
Refused(turned, () => turned.Move(2, "b", new AnchorPose(1.04f, 0, 0)), "Too close to another cabinet", "gap below 5 cm overlaps");
Changed(turned, () => turned.Move(2, "b", new AnchorPose(1.06f, 0, 0)), "gap above 5 cm is clear");
Changed(turned, () => turned.Move(2, "b", new AnchorPose(1.3f, 0, MathF.PI / 2)), "turned footprint at 1.3 m is clear");

var free = Board(PlaceAnchor("claimed", 0, 0), PlaceAnchor("free", 5, 0));
Changed(free, () => free.Take(1, "cab", 1f, "claimed"), "free overlap setup");
Changed(free, () => free.Move(99, "free", new AnchorPose(0, 0, 0)), "free place moves onto claim");
Check(free.Anchors[1].Pose == new AnchorPose(0, 0, 0), "free place may overlap a claim");
Refused(free, () => free.Take(2, "other", 1f, "free"), "Too close to another cabinet", "take at overlapping free place refuses");
string freeId = null;
Changed(free, () => { string made; string result = free.Add(new AnchorPose(0, 0, 0), out made); freeId = made; return result; }, "add free place overlapping claim");
CheckText(freeId, "anchor_1", "added overlapping place gets next id");
Check(free.ClaimAt(freeId) == null, "added overlapping place has no claim");
var overlappingRoom = Board(PlaceAnchor("x", 0, 0), PlaceAnchor("y", 0, 0));
Check(overlappingRoom.Anchors.Count == 2, "room may have overlapping free places");

var closeOwn = Board(PlaceAnchor("left", 0, 0), PlaceAnchor("right", 0.5f, 0), PlaceAnchor("far", 5, 0));
Changed(closeOwn, () => closeOwn.Take(1, "one", 1f, "left"), "close untouched own places: first claim");
Changed(closeOwn, () => closeOwn.Take(1, "two", 1f, "right"), "close untouched own places: second claim is allowed");
Check(closeOwn.ClaimAt("left") is Claim closeLeft && closeLeft.Cabinet == "one" && closeOwn.ClaimAt("right") is Claim closeRight && closeRight.Cabinet == "two", "close untouched own places: both cabinets are claimed");
Refused(closeOwn, () => closeOwn.Move(1, "right", new AnchorPose(0.5f, 0.1f, 0)), "Too close to another cabinet", "close untouched own places: moving one nearby is refused");
var closePlace = Board(PlaceAnchor("left", 0, 0), PlaceAnchor("right", 0.5f, 0), PlaceAnchor("far", 5, 0));
Changed(closePlace, () => closePlace.Take(1, "one", 1f, "left"), "close untouched own places: place setup");
Changed(closePlace, () => closePlace.Place(2, "two", 1f, new AnchorPose(0.5f, 0, 0)), "close untouched own places: Place accepts the close own place");
Check(closePlace.ClaimOf(2, "two") is Claim closePlaced && closePlaced.Anchor == "right", "close untouched own places: Place picked right");
var movedFlag = Board(PlaceAnchor("a", 0, 0), PlaceAnchor("b", 5, 0));
Changed(movedFlag, () => movedFlag.Take(1, "one", 1f, "a"), "moved flag setup");
Changed(movedFlag, () => movedFlag.Move(1, "a", new AnchorPose(0, 0, MathF.PI / 12f)), "moved flag: move changes pose");
Check(movedFlag.Anchors[0].Moved, "moved flag: Move sets Moved");
Kept(movedFlag, () => movedFlag.Move(1, "a", new AnchorPose(0, 0, MathF.PI / 12f)), "moved flag: same pose does not change Moved");
Check(SameBoard(movedFlag, RoundTrip(movedFlag)), "moved flag: write and read keep Moved");

var nominal = Board(PlaceAnchor("wide", 0, 0, 0, 2f, true), PlaceAnchor("claim", 1.2f, 0), PlaceAnchor("other", 5, 0));
Changed(nominal, () => nominal.Take(1, "block", 0.4f, "claim"), "nominal footprint setup");
Changed(nominal, () => nominal.Place(2, "small", 0.4f, new AnchorPose(0, 0, 0)), "place skips free place whose nominal footprint overlaps");
Check(nominal.ClaimOf(2, "small") is Claim nominalClaim && nominalClaim.Anchor == "other", "nominal overlapping free place not used");

var nominalDefault = Board(PlaceAnchor("plain", 0, 0, 0, 0, true), PlaceAnchor("claim", 0.55f, 0), PlaceAnchor("other", 5, 0));
Changed(nominalDefault, () => nominalDefault.Take(1, "block", 0.4f, "claim"), "default nominal footprint setup");
Changed(nominalDefault, () => nominalDefault.Place(2, "small", 0.4f, new AnchorPose(0, 0, 0)), "place skips free place with default 1 m footprint overlapping");
Check(nominalDefault.ClaimOf(2, "small") is Claim nominalDefaultClaim && nominalDefaultClaim.Anchor == "other", "default 1 m footprint overlapping free place not used");

var skip = Board(PlaceAnchor("claim", 0, 0), PlaceAnchor("nearby", 0.3f, 0, 0, 0, true), PlaceAnchor("far", 5, 0));
Changed(skip, () => skip.Take(1, "one", 1f, "claim"), "place skip setup");
Changed(skip, () => skip.Place(2, "two", 1f, new AnchorPose(1.2f, 0, 0)), "place skips free place whose cabinet overlaps");
Check(skip.ClaimOf(2, "two") is Claim skipClaim && skipClaim.Anchor == "far", "far place chosen");

var mv = new AnchorBoard("room", new Floor(0, 0, 4, 4), new[]
{
    PlaceAnchor("free", 2, 2), PlaceAnchor("taken", 1, 1), PlaceAnchor("other", 3, 1),
});
Changed(mv, () => mv.Move(99, "free", new AnchorPose(0, 0, 0)), "free place moves by anybody to floor edge");
Changed(mv, () => mv.Move(99, "free", new AnchorPose(4, 4, 0)), "free place moves to other floor edge");
Refused(mv, () => mv.Move(99, "free", new AnchorPose(-0.1f, 2, 0)), "Outside of the room", "move outside floor x");
Refused(mv, () => mv.Move(99, "free", new AnchorPose(2, 4.1f, 0)), "Outside of the room", "move outside floor z");
Changed(mv, () => mv.Take(1, "cab", 0.6f, "taken"), "claimed move setup");
Changed(mv, () => mv.Move(1, "taken", new AnchorPose(1, 2, 0)), "owner moves claimed place");
Refused(mv, () => mv.Move(2, "taken", new AnchorPose(1, 1, 0)), "Another player has this place", "other player cannot move claimed place");
Refused(mv, () => mv.Move(1, "gone", new AnchorPose(1, 1, 0)), "This place is gone", "move unknown place");
Kept(mv, () => mv.Move(1, "taken", new AnchorPose(1, 2, 0)), "move to same pose changes nothing");
Changed(mv, () => mv.Move(1, "taken", new AnchorPose(1, 2, 1.5f * MathF.PI)), "move wraps yaw above pi");
CheckNear(mv.Anchors[1].Pose.Yaw, -MathF.PI / 2, "yaw 3pi/2 becomes -pi/2");
Changed(mv, () => mv.Move(1, "taken", new AnchorPose(1, 2, -1.5f * MathF.PI)), "move wraps yaw below -pi");
CheckNear(mv.Anchors[1].Pose.Yaw, MathF.PI / 2, "yaw -3pi/2 becomes pi/2");
Changed(mv, () => mv.Move(1, "taken", new AnchorPose(1, 2, 2 * MathF.PI + 0.4f)), "move wraps yaw two pi");
CheckNear(mv.Anchors[1].Pose.Yaw, 0.4f, "yaw 2pi+0.4 becomes 0.4");
Changed(mv, () => mv.Move(1, "taken", new AnchorPose(1, 2, -MathF.PI)), "move wraps yaw -pi");
CheckNear(MathF.Abs(mv.Anchors[1].Pose.Yaw), MathF.PI, "yaw stays in -pi..pi at the edge");
RefusedReason(mv, () => mv.Move(1, "taken", new AnchorPose(float.NaN, 2, 0)), "move refuses NaN x");
RefusedReason(mv, () => mv.Move(1, "taken", new AnchorPose(1, float.PositiveInfinity, 0)), "move refuses infinite z");
RefusedReason(mv, () => mv.Move(99, "free", new AnchorPose(2, 2, float.NaN)), "free move refuses NaN yaw");
RefusedReason(mv, () => mv.Move(99, "free", new AnchorPose(float.NegativeInfinity, 2, 0)), "free move refuses infinite x");
RefusedReason(mv, () => mv.Add(new AnchorPose(float.NaN, 0, 0), out _), "add refuses NaN pose");

var moveOverlap = Board(PlaceAnchor("a", 0, 0), PlaceAnchor("b", 5, 0));
Changed(moveOverlap, () => moveOverlap.Take(1, "one", 1f, "a"), "move overlap setup a");
Changed(moveOverlap, () => moveOverlap.Take(2, "two", 1f, "b"), "move overlap setup b");
Refused(moveOverlap, () => moveOverlap.Move(2, "b", new AnchorPose(1.04f, 0, 0)), "Too close to another cabinet", "claimed move refuses overlap");

var add = Board(PlaceAnchor("anchor_1", 0, 0));
string addedId = null;
Changed(add, () => { string made; string result = add.Add(new AnchorPose(2, 3, 0.5f), out made); addedId = made; return result; }, "add skips used id");
CheckText(addedId, "anchor_2", "first unused id");
Check(add.Anchors.Count == 2 && add.Anchors[1] is Anchor created && created.Id == "anchor_2" && created.Label == "Place 2" && created.Added && created.MaxWidth == 0 && created.Pose == new AnchorPose(2, 3, 0.5f), "added place details");
Changed(add, () => add.Remove("ANCHOR_2"), "remove ignores anchor case");
Check(add.Anchors.Count == 1, "place removed");

var reuse = Board();
string reuseOne = null, reuseTwo = null, reused = null;
Changed(reuse, () => { string made; string result = reuse.Add(new AnchorPose(0, 0, 0), out made); reuseOne = made; return result; }, "add first");
Changed(reuse, () => { string made; string result = reuse.Add(new AnchorPose(3, 0, 0), out made); reuseTwo = made; return result; }, "add second");
CheckText(reuseOne, "anchor_1", "first id is anchor_1");
CheckText(reuseTwo, "anchor_2", "second id is anchor_2");
Changed(reuse, () => reuse.Remove("anchor_1"), "remove anchor_1");
Changed(reuse, () => { string made; string result = reuse.Add(new AnchorPose(4, 0, 0), out made); reused = made; return result; }, "add again reuses first free id");
CheckText(reused, "anchor_1", "first unused id is anchor_1 again");
Check(reuse.Anchors.Last() is Anchor reuseAnchor && reuseAnchor.Label == "Place 1", "label follows reused number");

var full = Board();
for (int i = 0; i < AnchorBoard.Most; i++)
{
    string made = null;
    int index = i;
    Changed(full, () => { string id; string result = full.Add(new AnchorPose(index * 3, 0, 0), out id); made = id; return result; }, "add fills board " + i);
    CheckText(made, $"anchor_{i + 1}", "id while filling " + i);
}
string fullId = null;
Refused(full, () => { string made; string result = full.Add(new AnchorPose(0, 0, 0), out made); fullId = made; return result; }, "No more places in this room", "add at Most refuses");
CheckText(fullId, "", "refused add leaves id empty");

var remove = Board(PlaceAnchor("room", 0, 0));
Changed(remove, () => remove.Place(1, "cab", 0.5f, new AnchorPose(0, 0, 0)), "remove setup claim");
RefusedReason(remove, () => remove.Remove("room"), "remove room place refused");
Check(remove.ClaimAt("room") != null, "room place kept after refused remove");

var removeAdded = Board();
string removeId = null;
Changed(removeAdded, () => { string made; string result = removeAdded.Add(new AnchorPose(2, 2, 0), out made); removeId = made; return result; }, "remove added setup add");
Changed(removeAdded, () => removeAdded.Take(1, "cab", 0.5f, removeId), "remove added setup take");
RefusedReason(removeAdded, () => removeAdded.Remove(removeId), "remove claimed added place refused");
Check(removeAdded.Anchors.Count == 1 && removeAdded.ClaimAt(removeId) != null, "claimed added place kept");
RefusedReason(removeAdded, () => removeAdded.Remove("missing"), "remove unknown place refused");

var leave = Board(PlaceAnchor("a", 0, 0), PlaceAnchor("b", 5, 0), PlaceAnchor("c", 10, 0));
Changed(leave, () => leave.Take(1, "one", 0.6f, "a"), "leave setup one");
Changed(leave, () => leave.Take(1, "two", 0.6f, "b"), "leave setup two");
Changed(leave, () => leave.Take(2, "three", 0.6f, "c"), "leave setup three");
LeaveResult(leave, () => leave.Leave(1, "ONE"), true, "leave own cabinet ignores case");
Check(leave.ClaimAt("a") == null && leave.ClaimOf(1, "one") == null, "left claim removed");
LeaveResult(leave, () => leave.Leave(1, "one"), false, "leave missing claim is false");
LeaveResult(leave, () => leave.Leave(2, "one"), false, "leave other owner's cabinet is false");
LeaveResult(leave, () => leave.LeaveAll(1), true, "leave all owner removes remaining cabinet");
Check(leave.Claims.Count == 1 && leave.ClaimAt("b") == null && leave.ClaimAt("c") is Claim keepC, "only owner's claims removed");
LeaveResult(leave, () => leave.LeaveAll(1), false, "leave all with nothing is false");
LeaveResult(leave, () => leave.LeaveAll(2), true, "leave all removes another owner's cabinet");
Check(leave.Claims.Count == 0, "no claims left");

var leaveMany = Board(PlaceAnchor("a", 0, 0), PlaceAnchor("b", 5, 0));
Changed(leaveMany, () => leaveMany.Take(2, "one", 0.6f, "a"), "leave many setup one");
Changed(leaveMany, () => leaveMany.Take(2, "two", 0.6f, "b"), "leave many setup two");
LeaveResult(leaveMany, () => leaveMany.LeaveAll(2), true, "leave all removes several claims");
Check(leaveMany.Claims.Count == 0 && leaveMany.Revision == 3, "leave all bumps revision once");

var place = Board(PlaceAnchor("a", 0, 0), PlaceAnchor("b", 5, 0));
Changed(place, () => place.Take(1, "cab", 1f, "a"), "place keeps setup");
Kept(place, () => place.Place(1, "CAB", 2f, new AnchorPose(5, 0, 0)), "place keeps the claim it has");
Check(place.ClaimOf(1, "cab") is Claim kept && kept.Anchor == "a" && kept.Width == 1f, "kept claim unchanged");

var pick = Board(
    PlaceAnchor("narrow", 2, 0, 0, 0.5f), PlaceAnchor("claimed", 2.5f, 0.5f),
    PlaceAnchor("blocked", 2, 0.5f, 0, 0, true), PlaceAnchor("best", 1.5f, 0), PlaceAnchor("far", -2, 0));
Changed(pick, () => pick.Take(9, "guard", 0.4f, "claimed"), "place nearest setup claim");
Changed(pick, () => pick.Place(1, "new", 1f, new AnchorPose(2.5f, 0, 0)), "place picks nearest usable fitting place");
Check(pick.ClaimOf(1, "new") is Claim picked && picked.Anchor == "best" && pick.Anchors.Count == 5, "best fitting place chosen");

var tie = Board(PlaceAnchor("first", 0, 1), PlaceAnchor("second", 0, -1));
Changed(tie, () => tie.Place(1, "cab", 0.5f, new AnchorPose(0, 0, 0)), "place equal distance setup");
Check(tie.ClaimOf(1, "cab") is Claim tied && tied.Anchor == "first", "equal distance uses fixed order");

var freshPlace = new AnchorBoard("room", new Floor(0, 0, 4, 4), Array.Empty<Anchor>());
Changed(freshPlace, () => freshPlace.Place(1, "cab", 1f, new AnchorPose(1.1f, 1.1f, 0.5f)), "place creates place on free floor");
Check(freshPlace.Anchors.Count == 1 && freshPlace.Claims.Count == 1, "new place and claim");
Check(freshPlace.Anchors[0] is Anchor floorAnchor && floorAnchor.Id == "anchor_1" && floorAnchor.Label == "Place 1" && floorAnchor.Added && floorAnchor.MaxWidth == 0, "new floor place details");
Check(freshPlace.Anchors[0].Pose == new AnchorPose(1f, 1f, 0.5f), "new floor place at nearest grid point with near yaw");
Check(freshPlace.ClaimOf(1, "cab") is Claim placed && placed.Anchor == "anchor_1" && placed.Width == 1f, "new floor place claimed");

var yawPlace = new AnchorBoard("room", new Floor(0, 0, 6, 6), Array.Empty<Anchor>());
Changed(yawPlace, () => yawPlace.Place(1, "cab", 1f, new AnchorPose(3, 3, 1.5f * MathF.PI)), "place normalises near yaw");
CheckNear(yawPlace.Anchors[0].Pose.Yaw, -MathF.PI / 2, "placed yaw in -pi..pi");

var tight = new AnchorBoard("room", new Floor(0, 0, 1.2f, 1.2f), Array.Empty<Anchor>());
RefusedReason(tight, () => tight.Place(1, "cab", 1f, new AnchorPose(0.6f, 0.6f, MathF.PI / 2)), "place refuses when rotated footprint cannot fit grid");
Check(tight.Anchors.Count == 0 && tight.Claims.Count == 0 && tight.Revision == 0, "refused place changed nothing");

var noClearFloor = new AnchorBoard("room", new Floor(0, 0, 2, 2), new[] { PlaceAnchor("claim", 1, 1) });
Changed(noClearFloor, () => noClearFloor.Take(1, "block", 1.8f, "claim"), "place blocked floor setup");
RefusedReason(noClearFloor, () => noClearFloor.Place(2, "cab", 1f, new AnchorPose(1, 1, 0)), "place refuses when claims block all free floor");
Check(noClearFloor.Anchors.Count == 1 && noClearFloor.Claims.Count == 1, "blocked place changed nothing");

var roomFull = new AnchorBoard("room", new Floor(0, 0, 20, 20),
    Enumerable.Range(0, AnchorBoard.Most).Select(i => new Anchor("s" + i, "S" + i, new AnchorPose(i * 2, 0, 0), 0, false)));
for (int i = 0; i < AnchorBoard.Most; i++)
{
    string spot = "s" + i;
    Changed(roomFull, () => roomFull.Take(9, "cab" + spot, 0.8f, spot), "room full setup " + i);
}
Refused(roomFull, () => roomFull.Place(1, "new", 0.5f, new AnchorPose(0, 0, 0)), "No more places in this room", "place with no free place and all Most used");

var avoid = new AnchorBoard("room", new Floor(0, 0, 3, 3), new[] { PlaceAnchor("spot", 1, 1) });
Changed(avoid, () => avoid.Take(1, "block", 1.2f, "spot"), "place avoid setup");
Changed(avoid, () => avoid.Place(2, "cab", 1f, new AnchorPose(1, 1, 0)), "place creates new place clear of claim");
Check(avoid.Anchors.Count == 2 && avoid.Claims.Count == 2, "avoid added place and claim");
Anchor avoidNew = avoid.Anchors.First(a => a.Id != "spot");
Check(avoidNew.Id == "anchor_1" && avoidNew.Label == "Place 1" && avoidNew.Added && avoidNew.MaxWidth == 0, "avoid new place details");
CheckNear(avoidNew.Pose.X / 0.25f, MathF.Round(avoidNew.Pose.X / 0.25f), "new x on 0.25 grid");
CheckNear(avoidNew.Pose.Z / 0.25f, MathF.Round(avoidNew.Pose.Z / 0.25f), "new z on 0.25 grid");
Check(!TestOverlap(avoidNew.Pose, 1f, new AnchorPose(1, 1, 0), 1.2f), "new place clear of claim");
{
    bool any = false;
    float bestDistance = float.MaxValue;
    float bestX = 0, bestZ = 0;
    for (int zi = 0; zi <= 12; zi++)
    {
        for (int xi = 0; xi <= 12; xi++)
        {
            float x = xi * 0.25f, z = zi * 0.25f;
            if (x - 0.5f < 0 || x + 0.5f > 3 || z - 0.6f < 0 || z + 0.6f > 3)
                continue;
            if (TestOverlap(new AnchorPose(x, z, 0), 1f, new AnchorPose(1, 1, 0), 1.2f))
                continue;
            float distance = (x - 1) * (x - 1) + (z - 1) * (z - 1);
            if (!any || distance < bestDistance)
            {
                any = true;
                bestDistance = distance;
                bestX = x;
                bestZ = z;
            }
        }
    }
    Check(any && MathF.Abs(bestX - avoidNew.Pose.X) < 0.0001f && MathF.Abs(bestZ - avoidNew.Pose.Z) < 0.0001f, "new place at nearest valid grid point");
}

AnchorPose snapped = AnchorBoard.Snap(new AnchorPose(0.12f, -0.13f, 0.25f));
CheckNear(snapped.X, 0.10f, "snap x to 5 cm");
CheckNear(snapped.Z, -0.15f, "snap z to 5 cm");
CheckNear(snapped.Yaw, MathF.PI / 12f, "snap yaw to 15 degrees");
AnchorPose snappedSmall = AnchorBoard.Snap(new AnchorPose(0.024f, 0.026f, 7f));
CheckNear(snappedSmall.X, 0f, "snap x rounds down");
CheckNear(snappedSmall.Z, 0.05f, "snap z rounds up");
CheckNear(snappedSmall.Yaw, MathF.PI / 4f, "snap yaw wraps 405 degrees to 45");
AnchorPose snappedNegative = AnchorBoard.Snap(new AnchorPose(-0.12f, 0.12f, -0.25f));
CheckNear(snappedNegative.X, -0.10f, "snap negative x");
CheckNear(snappedNegative.Z, 0.10f, "snap positive z");
CheckNear(snappedNegative.Yaw, -MathF.PI / 12f, "snap negative yaw");

var textSource = new[]
{
    new Anchor("left", "Left", new AnchorPose(-1.25f, 0.3f, MathF.PI / 12f), 1.5f, false, true),
    new Anchor("anchor_1", "Place 1", new AnchorPose(2.5f, 1f, -MathF.PI / 2f), 0f, true),
};
string textExample = AnchorText.Write(textSource);
CheckText(textExample, "left=-1.25,0.3,15;anchor_1=2.5,1,-90,Place 1", "text write format example");
var textRead = AnchorText.Read(textExample, new[] { "left" });
Check(textRead.Count == 2 && textRead[0].Id == "left" && !textRead[0].Added && textRead[0].Moved && textRead[0].Label == "" && textRead[1].Id == "anchor_1" && textRead[1].Added && textRead[1].Label == "Place 1", "text read keeps ids, added labels and moved flags");
CheckNear(textRead[0].Pose.X, -1.25f, "text read x");
CheckNear(textRead[0].Pose.Z, 0.3f, "text read z");
CheckNear(textRead[0].Pose.Yaw, MathF.PI / 12f, "text read yaw", 0.0001f);
CheckNear(textRead[1].Pose.Yaw, -MathF.PI / 2f, "text read negative yaw", 0.0001f);
CheckText(AnchorText.Write(textRead), textExample, "text roundtrip keeps exact snapped text");

string punctuationLabel = "Left, right; x=y";
var punctuationSource = new[]
{
    new Anchor("anchor_1", punctuationLabel, new AnchorPose(2.5f, 1f, -MathF.PI / 2f), 0f, true),
};
string punctuationText = AnchorText.Write(punctuationSource);
var punctuationRead = AnchorText.Read(punctuationText);
Check(punctuationRead.Count == 1 && punctuationRead[0].Label == punctuationLabel, "text label with comma, semicolon and equals survives roundtrip");
CheckText(AnchorText.Write(punctuationRead), punctuationText, "text label with punctuation roundtrips to the same text");
var unquotedPunctuation = AnchorText.Read("anchor_1=2.5,1,-90,Place, 1 = left");
Check(unquotedPunctuation.Count == 1 && unquotedPunctuation[0].Label == "Place, 1 = left", "text reads unquoted comma and equals in a label");
var quotedPunctuation = AnchorText.Read("anchor_1=2.5,1,-90,\"A, B; C=D \\\"quote\\\"\"");
Check(quotedPunctuation.Count == 1 && quotedPunctuation[0].Label == "A, B; C=D \"quote\"", "text reads quoted punctuation and escapes");

var knownOwn = AnchorText.Read("left=-1.25,0.3,15;gone=2,0,0;anchor_1=2.5,1,-90,Place 1", new[] { "left" });
Check(knownOwn.Count == 2 && knownOwn[0].Id == "left" && knownOwn[1].Id == "anchor_1", "text keeps unknown own ids out without harm");
CheckText(AnchorText.Write(knownOwn), textExample, "text write after unknown own id omits it");
Check(AnchorText.Read("   ") is { Count: 0 }, "text empty and whitespace read as no places");

Anchor[] snappedSource =
{
    new("a", "A", AnchorBoard.Snap(new AnchorPose(-1.234f, 0.777f, 2.8f)), 0, false, true),
    new("anchor_1", "A, B; C=D", AnchorBoard.Snap(new AnchorPose(2.5f, 1f, -MathF.PI / 2f)), 0, true),
};
string snappedText = AnchorText.Write(snappedSource);
var snappedRead = AnchorText.Read(snappedText);
Check(snappedRead.Count == 2, "text snapped roundtrip count");
for (int i = 0; i < snappedRead.Count && i < snappedSource.Length; i++)
{
    AnchorPose expected = AnchorBoard.Snap(snappedSource[i].Pose);
    AnchorPose actual = AnchorBoard.Snap(snappedRead[i].Pose);
    Check(actual == expected, "text snapped roundtrip pose " + i);
}
CheckText(AnchorText.Write(snappedRead), snappedText, "text snapped roundtrip changes nothing");

BadText(() => AnchorText.Read("left"), "text broken: missing equals");
BadText(() => AnchorText.Read("left="), "text broken: empty pose");
BadText(() => AnchorText.Read("left=1,2"), "text broken: too few numbers");
BadText(() => AnchorText.Read("left=1,2,3,"), "text broken: missing added label");
BadText(() => AnchorText.Read("=1,2,3"), "text broken: missing id");
BadText(() => AnchorText.Read("left=1,2,3;LEFT=4,5,6"), "text broken: repeated ids ignoring case");
BadText(() => AnchorText.Read("left=NaN,2,3"), "text broken: NaN x");
BadText(() => AnchorText.Read("left=1,Infinity,3"), "text broken: infinite z");
BadText(() => AnchorText.Read("left=1,2,NaN"), "text broken: NaN yaw");
BadText(() => AnchorText.Read("left=1,2,3;overflow=1,2,3e38"), "text broken: yaw overflow");
BadText(() => AnchorText.Read("anchor_1=1,2,3," + new string('l', 65)), "text broken: label too long");
BadText(() => AnchorText.Read(new string('i', 65) + "=1,2,3"), "text broken: id too long");
BadText(() => AnchorText.Read("anchor_1=1,2,3,\"not closed"), "text broken: label quote not closed");
BadText(() => AnchorText.Read("anchor_1=1,2,3,\"bad\\q\""), "text broken: unknown label escape");
BadText(() => AnchorText.Read(string.Join(";", Enumerable.Range(0, AnchorBoard.MaxRead + 1).Select(i => $"anchor_{i}=1,2,3,Place {i}"))), "text broken: too many places");
Check(AnchorText.Read("left=1,2,3;") is { Count: 1 }, "text allows a trailing semicolon");

var roundtrip = new AnchorBoard("Arcade", new Floor(-20, -20, 20, 20), new[]
{
    PlaceAnchor("a", 0, 0, 0, 2f), PlaceAnchor("b", 5, 0, 0, 0),
});
Changed(roundtrip, () => roundtrip.Take(1, "Ring", 1f, "a"), "roundtrip setup claim");
Changed(roundtrip, () => roundtrip.Take(3, "Other", 0.8f, "b"), "roundtrip setup second claim");
Changed(roundtrip, () => roundtrip.Move(1, "a", new AnchorPose(0.5f, 0.25f, -2f)), "roundtrip move");
Changed(roundtrip, () => roundtrip.Place(2, "Washer", 1.5f, new AnchorPose(8, 8, 0.7f)), "roundtrip place new");
string roundtripAdded = null;
Changed(roundtrip, () => { string made; string result = roundtrip.Add(new AnchorPose(-3, 3, 2.5f), out made); roundtripAdded = made; return result; }, "roundtrip add");
AnchorBoard readBack = RoundTrip(roundtrip);
Check(SameBoard(roundtrip, readBack), "write and read give the same board");
Check(readBack.ClaimOf(1, "ring") is Claim readClaim && readClaim.Anchor == "a" && readClaim.Width == 1f, "read board answers claim lookup");
Check(readBack.ClaimAt(roundtripAdded) == null, "read board keeps free added place");
var empty = new AnchorBoard("", new Floor(0, 0, 1, 1), Array.Empty<Anchor>());
Check(SameBoard(empty, RoundTrip(empty)), "empty board roundtrip");
var unicode = new AnchorBoard("Raum Ü", new Floor(-5, -5, 5, 5), new[]
{
    new Anchor("id", new string('é', 64), new AnchorPose(0, 0, 0), 0, false),
});
Check(SameBoard(unicode, RoundTrip(unicode)), "64 non-ASCII characters roundtrip");
var manyOwn = new AnchorBoard("many", new Floor(0, 0, 140, 10),
    Enumerable.Range(0, AnchorBoard.MaxRead).Select(i => new Anchor("s" + i, "S" + i, new AnchorPose(1 + i * 2, 5, 0), 0, false)));
for (int i = 0; i < AnchorBoard.MaxRead; i++)
{
    int index = i;
    Changed(manyOwn, () => manyOwn.Take(index + 1, "cab" + index, 0.5f, "s" + index), "many own anchors claim " + index);
}
AnchorBoard manyRead = RoundTrip(manyOwn);
Check(manyRead.Anchors.Count == AnchorBoard.MaxRead && manyRead.Claims.Count == AnchorBoard.MaxRead, "read accepts 64 anchors and 64 claims");
Check(SameBoard(manyOwn, manyRead), "64 anchors and claims roundtrip");
var tooManyOwn = new AnchorBoard("many", new Floor(0, 0, 140, 10),
    Enumerable.Range(0, AnchorBoard.MaxRead + 1).Select(i => new Anchor("s" + i, "S" + i, new AnchorPose(i * 2, 0, 0), 0, false)));
BadRead(Bytes(tooManyOwn), "read rejects 65 anchors");
long roundtripLength = Bytes(roundtrip).Length;
using (var trailing = new MemoryStream())
{
    using (var writer = new BinaryWriter(trailing, Encoding.UTF8, true))
    {
        roundtrip.Write(writer);
        writer.Write(12345);
        writer.Flush();
    }
    trailing.Position = 0;
    using var reader = new BinaryReader(trailing, Encoding.UTF8);
    AnchorBoard embedded = AnchorBoard.Read(reader);
    Check(SameBoard(roundtrip, embedded), "read ignores data after the board");
    Check(trailing.Position == roundtripLength, "read stops after the board");
}

byte[] Payload(Action<BinaryWriter> write)
{
    using var stream = new MemoryStream();
    using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
        write(writer);
    return stream.ToArray();
}

void WriteHeader(BinaryWriter writer, string room, float minX, float minZ, float maxX, float maxZ, int revision)
{
    writer.Write(BoardMagic);
    writer.Write(room);
    writer.Write(minX);
    writer.Write(minZ);
    writer.Write(maxX);
    writer.Write(maxZ);
    writer.Write(revision);
}

void WriteAnchor(BinaryWriter writer, string id, string label, float x, float z, float yaw, float maxWidth, byte added, byte moved = 0)
{
    writer.Write(id);
    writer.Write(label);
    writer.Write(x);
    writer.Write(z);
    writer.Write(yaw);
    writer.Write(maxWidth);
    writer.Write(added);
    writer.Write(moved);
}

void WriteClaim(BinaryWriter writer, string anchor, int owner, string cabinet, float width)
{
    writer.Write(anchor);
    writer.Write(owner);
    writer.Write(cabinet);
    writer.Write(width);
}

void BadRead(byte[] bytes, string what)
{
    try
    {
        using var stream = new MemoryStream(bytes);
        using var reader = new BinaryReader(stream, Encoding.UTF8);
        AnchorBoard.Read(reader);
    }
    catch (IOException)
    {
        return;
    }
    catch (Exception e)
    {
        Fail($"{what}: threw {e.GetType().Name} instead of IOException");
        return;
    }
    Fail($"{what}: accepted");
}

void GoodRead(byte[] bytes, string what)
{
    try
    {
        using var stream = new MemoryStream(bytes);
        using var reader = new BinaryReader(stream, Encoding.UTF8);
        AnchorBoard.Read(reader);
    }
    catch (Exception e)
    {
        Fail($"{what}: threw {e.GetType().Name}: {e.Message}");
    }
}

BadRead(Array.Empty<byte>(), "read empty data");
BadRead(Payload(w => w.Write(0)), "read wrong magic");
BadRead(Payload(w => { WriteHeader(w, new string('r', 65), -5, -5, 5, 5, 0); w.Write(0); w.Write(0); }), "read room longer than 64");
BadRead(Payload(w => { WriteHeader(w, "room", float.NaN, -5, 5, 5, 0); w.Write(0); w.Write(0); }), "read NaN floor");
BadRead(Payload(w => { WriteHeader(w, "room", -5, -5, float.PositiveInfinity, 5, 0); w.Write(0); w.Write(0); }), "read infinite floor");
BadRead(Payload(w => { WriteHeader(w, "room", 5, -5, 4, 5, 0); w.Write(0); w.Write(0); }), "read inverted floor");
BadRead(Payload(w => { WriteHeader(w, "room", -5, -5, 5, 5, -1); w.Write(0); w.Write(0); }), "read negative revision");
BadRead(Payload(w => { WriteHeader(w, "room", -5, -5, 5, 5, 0); w.Write(-1); w.Write(0); }), "read negative anchor count");
BadRead(Payload(w => { WriteHeader(w, "room", -5, -5, 5, 5, 0); w.Write(AnchorBoard.MaxRead + 1); w.Write(0); }), "read too many anchors");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, new string('i', 65), "L", 0, 0, 0, 0, 0);
    w.Write(0);
}), "read anchor id longer than 64");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "id", new string('l', 65), 0, 0, 0, 0, 0);
    w.Write(0);
}), "read anchor label longer than 64");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "id", "L", float.NaN, 0, 0, 0, 0);
    w.Write(0);
}), "read NaN anchor pose");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "id", "L", 0, float.PositiveInfinity, 0, 0, 0);
    w.Write(0);
}), "read infinite anchor z");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "id", "L", 0, 0, float.NaN, 0, 0);
    w.Write(0);
}), "read NaN anchor yaw");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "id", "L", 0, 0, 0, float.NaN, 0);
    w.Write(0);
}), "read NaN max width");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "id", "L", 0, 0, 0, -0.1f, 0);
    w.Write(0);
}), "read negative max width");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "id", "L", 0, 0, 0, 5.1f, 0);
    w.Write(0);
}), "read max width above five");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(2);
    WriteAnchor(w, "left", "L", 0, 0, 0, 0, 0);
    WriteAnchor(w, "LEFT", "L2", 5, 0, 0, 0, 0);
    w.Write(0);
}), "read duplicate anchor ids ignoring case");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "id", "L", 0, 0, 0, 0, 2);
    w.Write(0);
}), "read bad added flag");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "id", "L", 0, 0, 0, 0, 0, 2);
    w.Write(0);
}), "read bad moved flag");
BadRead(Payload(w => { WriteHeader(w, "room", -5, -5, 5, 5, 0); w.Write(0); w.Write(-1); }), "read negative claim count");
BadRead(Payload(w => { WriteHeader(w, "room", -5, -5, 5, 5, 0); w.Write(0); w.Write(1); }), "read claim count above anchors");
BadRead(Payload(w => { WriteHeader(w, "room", -5, -5, 5, 5, 0); w.Write(0); w.Write(AnchorBoard.MaxRead + 1); }), "read too many claims");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "left", "L", 0, 0, 0, 0, 0);
    w.Write(1);
    WriteClaim(w, "gone", 1, "Cab", 0.8f);
}), "read claim at unknown anchor");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "left", "L", 0, 0, 0, 0, 0);
    w.Write(1);
    WriteClaim(w, "left", 1, "Cab", float.NaN);
}), "read NaN claim width");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "left", "L", 0, 0, 0, 0, 0);
    w.Write(1);
    WriteClaim(w, "left", 1, "Cab", -0.1f);
}), "read negative claim width");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "left", "L", 0, 0, 0, 0, 0);
    w.Write(1);
    WriteClaim(w, "left", 1, "Cab", 5.1f);
}), "read claim width above five");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "left", "L", 0, 0, 0, 0.5f, 0);
    w.Write(1);
    WriteClaim(w, "left", 1, "Cab", 1f);
}), "read claim too wide for anchor");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(2);
    WriteAnchor(w, "left", "L", -2, 0, 0, 0, 0);
    WriteAnchor(w, "right", "R", 2, 0, 0, 0, 0);
    w.Write(2);
    WriteClaim(w, "left", 1, "One", 0.5f);
    WriteClaim(w, "LEFT", 2, "Two", 0.5f);
}), "read two claims on one anchor");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(2);
    WriteAnchor(w, "left", "L", -2, 0, 0, 0, 0);
    WriteAnchor(w, "right", "R", 2, 0, 0, 0, 0);
    w.Write(2);
    WriteClaim(w, "left", 1, "Cab", 0.5f);
    WriteClaim(w, "right", 1, "CAB", 0.5f);
}), "read two claims of one owner and cabinet ignoring case");
GoodRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(2);
    WriteAnchor(w, "left", "L", 0, 0, 0, 0, 0);
    WriteAnchor(w, "right", "R", 1, 0, 0, 0, 0);
    w.Write(2);
    WriteClaim(w, "left", 1, "One", 1f);
    WriteClaim(w, "right", 2, "Two", 1f);
}), "read overlapping claims on untouched own places");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(2);
    WriteAnchor(w, "left", "L", 0, 0, 0, 0, 0);
    WriteAnchor(w, "right", "R", 1, 0, 0, 0, 0, 1);
    w.Write(2);
    WriteClaim(w, "left", 1, "One", 1f);
    WriteClaim(w, "right", 2, "Two", 1f);
}), "read overlapping claims with a moved own place");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "left", "L", 0, 0, 0, 0, 0);
    w.Write(1);
    WriteClaim(w, "left", 1, new string('c', 65), 0.5f);
}), "read cabinet id longer than 64");
BadRead(Payload(w =>
{
    w.Write(BoardMagic);
    w.Write((byte)2);
    w.Write((byte)0xC3);
    w.Write((byte)0x28);
}), "read invalid UTF-8");

byte[] validBytes = Bytes(roundtrip);
for (int cut = 0; cut < validBytes.Length; cut++)
    BadRead(validBytes[..cut], "read truncated at " + cut);

byte[] mixedCase = Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 1);
    w.Write(1);
    WriteAnchor(w, "left", "Left", -2, 0, 0, 0, 0);
    w.Write(1);
    WriteClaim(w, "LEFT", 1, "Cab", 0.8f);
});
using (var mixedStream = new MemoryStream(mixedCase))
using (var mixedReader = new BinaryReader(mixedStream, Encoding.UTF8))
{
    AnchorBoard mixed = AnchorBoard.Read(mixedReader);
    Check(mixed.ClaimAt("left") is Claim mixedClaim && mixedClaim.Anchor == "left", "read accepts claim anchor id without case");
}
GoodRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 0);
    w.Write(1);
    WriteAnchor(w, "left", "Left", -2, 0, 0, 0, 0);
    w.Write(1);
    WriteClaim(w, "left", 1, "Cab", 0.8f);
}), "read valid hand-built board");
GoodRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 10, 5, 2);
    w.Write(2);
    WriteAnchor(w, "zero", "Zero", -2, 0, 0, 0, 0);
    WriteAnchor(w, "five", "Five", 4, 0, 0, 5, 0);
    w.Write(2);
    WriteClaim(w, "zero", 1, "Tiny", 0f);
    WriteClaim(w, "five", 2, "Huge", 5f);
}), "read accepts width boundaries zero and five");
BadRead(Payload(w =>
{
    WriteHeader(w, "room", -5, -5, 5, 5, 1);
    w.Write(2);
    WriteAnchor(w, "a", "A", 0, 0, 0, 0, 1);
    WriteAnchor(w, "b", "B", 1, 0, 0, 0, 1);
    w.Write(2);
    WriteClaim(w, "a", 1, "One", 1f);
    WriteClaim(w, "b", 2, "Two", 1f);
}), "read rejects overlapping added places");

var randomBytes = new Random(20261229);
byte[] magicBytes = { 0x43, 0x4E, 0x41, 0x58 };
for (int i = 0; i < 2000; i++)
{
    int length = randomBytes.Next(0, 180);
    byte[] data = new byte[length];
    randomBytes.NextBytes(data);
    if (i >= 1500 && length >= 4)
        magicBytes.CopyTo(data, 0);
    BadRead(data, "random bytes " + i);
}

void CheckInvariants(AnchorBoard board, string label)
{
    Check(board.Anchors.Count <= AnchorBoard.MaxRead, label + ": at most MaxRead anchors");
    var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (Anchor anchor in board.Anchors)
    {
        Check(anchor.Id != null && anchor.Label != null && anchor.Id.Length <= 64 && anchor.Label.Length <= 64, label + ": text lengths");
        Check(ids.Add(anchor.Id), label + ": anchor ids unique ignoring case");
        Check(float.IsFinite(anchor.Pose.X) && float.IsFinite(anchor.Pose.Z) && float.IsFinite(anchor.Pose.Yaw), label + ": finite pose");
        Check(anchor.Pose.Yaw >= -MathF.PI - 0.0001f && anchor.Pose.Yaw <= MathF.PI + 0.0001f, label + ": yaw normalised");
        Check(float.IsFinite(anchor.MaxWidth) && anchor.MaxWidth >= 0 && anchor.MaxWidth <= 5, label + ": anchor width 0..5");
    }
    var claimedAnchors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (Claim claim in board.Claims)
    {
        Anchor anchor = board.Anchors.FirstOrDefault(a => string.Equals(a.Id, claim.Anchor, StringComparison.OrdinalIgnoreCase));
        Check(anchor != null, label + ": claim anchor known");
        Check(claim.Anchor != null && claimedAnchors.Add(claim.Anchor), label + ": one claim per anchor");
        Check(claim.Cabinet != null && claim.Cabinet.Length <= 64, label + ": cabinet length");
        Check(float.IsFinite(claim.Width) && claim.Width >= 0 && claim.Width <= 5, label + ": claim width 0..5");
        if (anchor != null)
            Check(anchor.MaxWidth <= 0 || claim.Width <= anchor.MaxWidth + 0.0001f, label + ": claim fits anchor");
    }
    for (int i = 0; i < board.Claims.Count; i++)
    {
        Claim first = board.Claims[i];
        Anchor firstAnchor = board.Anchors.First(a => string.Equals(a.Id, first.Anchor, StringComparison.OrdinalIgnoreCase));
        for (int j = i + 1; j < board.Claims.Count; j++)
        {
            Claim second = board.Claims[j];
            Anchor secondAnchor = board.Anchors.First(a => string.Equals(a.Id, second.Anchor, StringComparison.OrdinalIgnoreCase));
            Check(first.Owner != second.Owner || !string.Equals(first.Cabinet, second.Cabinet, StringComparison.OrdinalIgnoreCase), label + ": one claim per owner and cabinet");
            if (!firstAnchor.Added && !firstAnchor.Moved && !secondAnchor.Added && !secondAnchor.Moved)
                continue;
            Check(!TestOverlap(firstAnchor.Pose, first.Width, secondAnchor.Pose, second.Width), label + ": claimed footprints clear");
        }
    }
}

var randomBoard = new AnchorBoard("random", new Floor(-6, -6, 6, 6), new[]
{
    new Anchor("left", "Left", new AnchorPose(-3, -2, 0), 1.5f, false),
    new Anchor("mid", "Middle", new AnchorPose(0, 0, 0), 0, false),
    new Anchor("right", "Right", new AnchorPose(3, 2, MathF.PI / 2), 2f, false),
    new Anchor("small", "Small", new AnchorPose(2, -3, 0), 0.9f, false),
});
var random = new Random(20261229);
string[] randomCabinets = { "alpha", "beta", "gamma", "Delta" };
float[] randomWidths = { 0.4f, 0.8f, 1f, 1.2f, 1.8f };
int changes = 0, roundtrips = 0;
for (int step = 0; step < 1000; step++)
{
    int op = random.Next(0, 8);
    if (op == 7)
    {
        CheckInvariants(randomBoard, "random step " + step);
        Check(SameBoard(randomBoard, RoundTrip(randomBoard)), "random step " + step + ": roundtrip");
        roundtrips++;
        continue;
    }
    Anchor[] anchorsBefore = randomBoard.Anchors.ToArray();
    Claim[] claimsBefore = randomBoard.Claims.ToArray();
    int revisionBefore = randomBoard.Revision;
    string pickName = randomBoard.Anchors.Count == 0 ? "missing" : randomBoard.Anchors[random.Next(randomBoard.Anchors.Count)].Id;
    if (op == 0 && random.Next(5) == 0)
        pickName = "missing";
    if (op == 0 && random.Next(4) == 0)
        pickName = pickName.ToUpperInvariant();
    switch (op)
    {
        case 0:
            randomBoard.Take(random.Next(1, 5), randomCabinets[random.Next(randomCabinets.Length)], randomWidths[random.Next(randomWidths.Length)], pickName);
            break;
        case 1:
        {
            float nx = (float)(random.NextDouble() * 16 - 8);
            float nz = (float)(random.NextDouble() * 16 - 8);
            float ny = (float)(random.NextDouble() * 14 - 7);
            if (random.Next(20) == 0)
                nx = float.NaN;
            randomBoard.Place(random.Next(1, 5), randomCabinets[random.Next(randomCabinets.Length)], randomWidths[random.Next(randomWidths.Length)], new AnchorPose(nx, nz, ny));
            break;
        }
        case 2:
        {
            float mx = (float)(random.NextDouble() * 16 - 8);
            float mz = (float)(random.NextDouble() * 16 - 8);
            float my = (float)(random.NextDouble() * 20 - 10);
            if (random.Next(20) == 0)
                mz = float.PositiveInfinity;
            randomBoard.Move(random.Next(0, 5), pickName, new AnchorPose(mx, mz, my));
            break;
        }
        case 3:
        {
            float ax = (float)(random.NextDouble() * 14 - 7);
            float az = (float)(random.NextDouble() * 14 - 7);
            float ay = (float)(random.NextDouble() * 14 - 7);
            if (random.Next(25) == 0)
                ay = float.NaN;
            randomBoard.Add(new AnchorPose(ax, az, ay), out _);
            break;
        }
        case 4:
            randomBoard.Remove(pickName);
            break;
        case 5:
            randomBoard.Leave(random.Next(1, 5), randomCabinets[random.Next(randomCabinets.Length)]);
            break;
        case 6:
            randomBoard.LeaveAll(random.Next(1, 5));
            break;
    }
    bool changed = !SameState(anchorsBefore, claimsBefore, randomBoard);
    if (changed)
        changes++;
    Check(randomBoard.Revision == revisionBefore + (changed ? 1 : 0), "random step " + step + " op " + op + ": revision tracks change");
    if (step % 10 == 0)
        CheckInvariants(randomBoard, "random step " + step);
}
CheckInvariants(randomBoard, "random final");
Check(SameBoard(randomBoard, RoundTrip(randomBoard)), "random final: write and read give the same board");
Check(changes > 200, "random calls changed the board often enough");
Check(roundtrips > 50, "random calls included roundtrips");

// ---- shared places: anchor host and guest without Godot --------------------

byte[] RequestBytes(AnchorShare.Request request)
{
    using var stream = new MemoryStream();
    using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
        request.Write(writer);
    return stream.ToArray();
}

AnchorShare.Request RequestFromWire(AnchorShare.Request request)
{
    using var reader = new BinaryReader(new MemoryStream(RequestBytes(request)), Encoding.UTF8);
    return AnchorShare.Request.TryRead(reader, out AnchorShare.Request read) ? read : null;
}

byte[] AnswerBytes(AnchorShare.Answer answer)
{
    using var stream = new MemoryStream();
    using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
        answer.Write(writer);
    return stream.ToArray();
}

AnchorShare.Answer AnswerFromWire(AnchorShare.Answer answer)
{
    using var reader = new BinaryReader(new MemoryStream(AnswerBytes(answer)), Encoding.UTF8);
    return AnchorShare.Answer.TryRead(reader, out AnchorShare.Answer read) ? read : null;
}

AnchorBoard SharedBoard()
{
    var board = Board(
        PlaceAnchor("left", -2, 0),
        PlaceAnchor("middle", 0, 0),
        PlaceAnchor("right", 2, 0));
    board.Take(1, "ring", 1.2f, "left");
    return board;
}

// Wire format: every request kind and answers with a board survive and keep their fields.
{
    AnchorShare.Request[] requests =
    {
        new() { Number = 7, Room = "arcade", Kind = AnchorShare.Kind.Join, Cabinets = new[] { new AnchorShare.SharedCabinet("washer", 1.05f, "left") } },
        new() { Number = 8, Room = "arcade", Kind = AnchorShare.Kind.Claim, Anchor = "middle", Cabinet = "washer", Width = 1.05f },
        new() { Number = 9, Room = "arcade", Kind = AnchorShare.Kind.Leave, Cabinet = "washer" },
        new() { Number = 10, Room = "arcade", Kind = AnchorShare.Kind.Move, Anchor = "middle", Pose = new AnchorPose(1.5f, -2f, 0.5f) },
        new() { Number = 11, Room = "arcade", Kind = AnchorShare.Kind.Add, Pose = new AnchorPose(3f, 4f, -1f) },
        new() { Number = 12, Room = "arcade", Kind = AnchorShare.Kind.Remove, Anchor = "anchor_1" },
    };
    foreach (AnchorShare.Request request in requests)
    {
        AnchorShare.Request read = RequestFromWire(request);
        Check(read != null, "request roundtrip " + request.Kind);
        if (read == null)
            continue;
        Check(read.Number == request.Number && read.Room == request.Room && read.Kind == request.Kind, "request header " + request.Kind);
        Check(read.Anchor == request.Anchor && read.Cabinet == request.Cabinet && read.Width == request.Width && read.Pose == request.Pose, "request values " + request.Kind);
        Check(read.Cabinets.SequenceEqual(request.Cabinets), "request cabinets " + request.Kind);
    }
    AnchorBoard board = SharedBoard();
    board.Take(2, "washer", 1.05f, "middle");
    var answer = new AnchorShare.Answer { Number = 7, To = 2, Reason = "This place is taken", Board = board };
    AnchorShare.Answer readAnswer = AnswerFromWire(answer);
    Check(readAnswer != null, "answer roundtrip");
    Check(readAnswer != null && readAnswer.Number == 7 && readAnswer.To == 2 && readAnswer.Reason == answer.Reason && SameBoard(readAnswer.Board, board), "answer keeps board and fields");
}

// Broken bytes and truncated messages are refused without an exception.
{
    var shareRandom = new Random(20261230);
    for (int i = 0; i < 500; i++)
    {
        byte[] data = new byte[shareRandom.Next(0, 120)];
        shareRandom.NextBytes(data);
        try
        {
            using var reader = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            AnchorShare.Request.TryRead(reader, out _);
        }
        catch (Exception e)
        {
            Fail($"request bytes {i}: threw {e.GetType().Name}");
        }
        try
        {
            using var reader = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
            AnchorShare.Answer.TryRead(reader, out _);
        }
        catch (Exception e)
        {
            Fail($"answer bytes {i}: threw {e.GetType().Name}");
        }
    }
    byte[] goodRequest = RequestBytes(new AnchorShare.Request { Number = 3, Room = "arcade", Kind = AnchorShare.Kind.Claim, Anchor = "left", Cabinet = "washer", Width = 1f });
    for (int cut = 0; cut < goodRequest.Length; cut++)
    {
        using var reader = new BinaryReader(new MemoryStream(goodRequest[..cut]), Encoding.UTF8);
        Check(!AnchorShare.Request.TryRead(reader, out _), "cut request at " + cut);
    }
    byte[] goodAnswer = AnswerBytes(new AnchorShare.Answer { Number = 3, To = 2, Reason = "", Board = SharedBoard() });
    for (int cut = 0; cut < goodAnswer.Length; cut++)
    {
        using var reader = new BinaryReader(new MemoryStream(goodAnswer[..cut]), Encoding.UTF8);
        Check(!AnchorShare.Answer.TryRead(reader, out _), "cut answer at " + cut);
    }
    byte[] trailingRequest = goodRequest.Concat(new byte[] { 0 }).ToArray();
    using (var reader = new BinaryReader(new MemoryStream(trailingRequest), Encoding.UTF8))
        Check(!AnchorShare.Request.TryRead(reader, out _), "request with trailing bytes is refused");
    byte[] trailingAnswer = goodAnswer.Concat(new byte[] { 0 }).ToArray();
    using (var reader = new BinaryReader(new MemoryStream(trailingAnswer), Encoding.UTF8))
        Check(!AnchorShare.Answer.TryRead(reader, out _), "answer with trailing bytes is refused");
    byte[] badKind = { 1, 0, 0, 0, 6, (byte)'a', (byte)'r', (byte)'c', (byte)'a', (byte)'d', (byte)'e', 99, 0, 0, 0, 0 };
    using (var reader = new BinaryReader(new MemoryStream(badKind), Encoding.UTF8))
        Check(!AnchorShare.Request.TryRead(reader, out _), "unknown request kind is refused");
    byte[] hugeText = { 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F };
    using (var reader = new BinaryReader(new MemoryStream(hugeText), Encoding.UTF8))
        Check(!AnchorShare.Request.TryRead(reader, out _), "huge text length is refused");
}

// Two players: wish taken, next free place, duplicate requests, revision check.
{
    AnchorBoard board = SharedBoard();
    var host = new AnchorShare.Host(board);
    var guest = new AnchorShare.Guest(2);
    double now = 0;

    AnchorShare.Request join = guest.BeginJoin("arcade", new[] { new AnchorShare.SharedCabinet("washer", 1.05f, "left") }, "join", now);
    AnchorShare.Host.Reply reply = host.Receive(2, RequestFromWire(join), now);
    Check(reply != null && !reply.Dropped && reply.BoardChanged, "guest join is handled");
    CheckText(reply.Answer.Reason, "", "guest join succeeds");
    Check(reply.Answer.Number == join.Number && reply.Answer.To == 2, "answer names request and player");
    Check(reply.Board.ClaimOf(2, "washer") is Claim guestClaim && guestClaim.Anchor == "middle" && guestClaim.Width == 1.05f && guestClaim.Owner == 2,
        "taken wish gets the next free place for the guest");
    Check(reply.Board.ClaimOf(1, "ring") is Claim hostClaim && hostClaim.Anchor == "left", "opener keeps its claim");
    Check(host.JoinedCount == 1 && host.IsJoined(2), "host remembers the joined guest");
    Check(SameBoard(reply.Board, RoundTrip(reply.Board)), "shared board survives the wire");

    AnchorShare.Guest.Outcome joined = guest.Receive(AnswerFromWire(reply.Answer), now);
    Check(joined != null && joined.JoinSucceeded && joined.Applied != null && guest.Joined, "guest joins with the whole board");
    CheckSameBoard(guest.Board, reply.Board, "guest takes the joined board");
    Check(guest.Revision == reply.Board.Revision, "guest revision follows the board");

    // Repeated request number: the same answer, no second change.
    byte[] beforeRepeat = Bytes(host.Board);
    int revision = host.Board.Revision;
    AnchorShare.Host.Reply repeat = host.Receive(2, RequestFromWire(join), now + 0.1);
    Check(repeat != null && !repeat.Dropped && !repeat.BoardChanged, "repeated join is not applied twice");
    CheckText(repeat.Answer.Reason, "", "repeated join keeps its answer");
    Check(host.Board.Revision == revision && Bytes(host.Board).SequenceEqual(beforeRepeat), "repeated join leaves the board as it was");

    // A guest ignores boards that are not newer.
    AnchorBoard current = guest.Board;
    AnchorShare.Guest.Outcome same = guest.Receive(AnswerFromWire(new AnchorShare.Answer { Number = 0, To = 0, Reason = "", Board = current }), now + 0.2);
    Check(same == null, "same revision is ignored");
    AnchorShare.Request moveRequest = guest.BeginMove("arcade", "middle", new AnchorPose(1.5f, -1f, 0.25f), "move", now + 0.3);
    AnchorShare.Host.Reply movedReply = host.Receive(2, RequestFromWire(moveRequest), now + 0.3);
    Check(movedReply != null && !movedReply.Dropped && movedReply.BoardChanged, "guest moves its place");
    CheckText(movedReply.Answer.Reason, "", "guest move is accepted");
    AnchorShare.Guest.Outcome moveOutcome = guest.Receive(AnswerFromWire(movedReply.Answer), now + 0.3);
    Check(moveOutcome != null && moveOutcome.Completed != null && moveOutcome.Applied != null && !moveOutcome.JoinSucceeded, "guest applies the moved board");
    Check(guest.Board.Anchors.Any(a => a.Id == "middle" && a.Pose == new AnchorPose(1.5f, -1f, 0.25f)), "guest board has the new pose");
    Check(guest.Board.Revision > current.Revision, "guest revision went up");
    AnchorShare.Guest.Outcome old = guest.Receive(AnswerFromWire(new AnchorShare.Answer { Number = 0, To = 0, Reason = "", Board = current }), now + 0.4);
    Check(old == null && ReferenceEquals(guest.Board, guest.Board), "older revision is ignored");
    Check(guest.Board.Revision == movedReply.Board.Revision, "older board did not replace the newer one");

    // Lost answer: the request times out after 3 seconds.
    AnchorShare.Request lost = guest.BeginMove("arcade", "middle", new AnchorPose(0.5f, -1f, 0f), "lost", now + 1);
    Check(guest.Tick(now + 3.9).Count == 0, "no timeout before 3 s");
    List<AnchorShare.Guest.TimedOut> expired = guest.Tick(now + 4.0);
    Check(expired.Count == 1 && ReferenceEquals(expired[0].Pending.State, "lost") && expired[0].Reason == AnchorShare.NoAnswer, "lost request times out with the message");
    Check(guest.PendingCount == 0, "timed out request is gone");
    // A late answer still carries a newer board but completes no request.
    AnchorShare.Host.Reply late = host.Receive(2, RequestFromWire(lost), now + 4.1);
    AnchorShare.Guest.Outcome lateOutcome = guest.Receive(AnswerFromWire(late.Answer), now + 4.1);
    Check(lateOutcome != null && lateOutcome.Completed == null && lateOutcome.Applied != null, "late answer updates the board but completes nothing");
    Check(guest.PendingCount == 0, "late answer does not complete a timed out request");
}

// Three players: first takes the place, second is refused with "This place is taken".
{
    AnchorBoard board = SharedBoard();
    var host = new AnchorShare.Host(board);
    var guest2 = new AnchorShare.Guest(2);
    var guest3 = new AnchorShare.Guest(3);
    double now = 0;
    AnchorShare.Request j2 = guest2.BeginJoin("arcade", new[] { new AnchorShare.SharedCabinet("washer", 1.05f, "middle") }, "j2", now);
    AnchorShare.Request j3 = guest3.BeginJoin("arcade", new[] { new AnchorShare.SharedCabinet("washer", 1.05f, "middle") }, "j3", now + 0.01);
    AnchorShare.Host.Reply r2 = host.Receive(2, RequestFromWire(j2), now);
    AnchorShare.Host.Reply r3 = host.Receive(3, RequestFromWire(j3), now + 0.01);
    CheckText(r2.Answer.Reason, "", "first guest joins");
    CheckText(r3.Answer.Reason, "", "second guest joins on another place");
    Claim? c2 = r2.Board.ClaimOf(2, "washer"), c3 = r3.Board.ClaimOf(3, "washer");
    Check(c2 is { } firstClaim && c3 is { } secondClaim && firstClaim.Anchor != secondClaim.Anchor && firstClaim.Anchor == "middle" && secondClaim.Anchor == "right",
        $"first guest keeps the wished place, second gets another ({c2?.Anchor}, {c3?.Anchor})");
    guest2.Receive(AnswerFromWire(r2.Answer), now);
    guest2.Receive(AnswerFromWire(r3.Answer), now + 0.01);
    guest3.Receive(AnswerFromWire(r3.Answer), now + 0.01);
    Check(guest2.Joined && guest3.Joined && guest2.Revision == r3.Board.Revision, "both guests follow the same latest board revision");
    CheckSameBoard(guest2.Board, host.Board, "guest 2 has the shared board");
    CheckSameBoard(guest3.Board, host.Board, "guest 3 has the shared board");

    // Same place claimed by two requests: first wins, second gets the exact refusal.
    AnchorBoard raceBoard = Board(PlaceAnchor("left", -2, 0), PlaceAnchor("middle", 0, 0), PlaceAnchor("right", 2, 0), PlaceAnchor("far", 5, 0));
    raceBoard.Take(1, "ring", 1.2f, "left");
    var raceHost = new AnchorShare.Host(raceBoard);
    var g2 = new AnchorShare.Guest(2);
    var g3 = new AnchorShare.Guest(3);
    AnchorShare.Host.Reply jr2 = raceHost.Receive(2, RequestFromWire(g2.BeginJoin("arcade", Array.Empty<AnchorShare.SharedCabinet>(), "j2", 0)), 0);
    AnchorShare.Host.Reply jr3 = raceHost.Receive(3, RequestFromWire(g3.BeginJoin("arcade", Array.Empty<AnchorShare.SharedCabinet>(), "j3", 0)), 0);
    g2.Receive(AnswerFromWire(jr2.Answer), 0);
    g3.Receive(AnswerFromWire(jr3.Answer), 0);
    AnchorShare.Request claim2 = g2.BeginClaim("arcade", "middle", "washer", 1.05f, "claim2", 1);
    AnchorShare.Request claim3 = g3.BeginClaim("arcade", "middle", "washer", 1.05f, "claim3", 1);
    AnchorShare.Host.Reply cr2 = raceHost.Receive(2, RequestFromWire(claim2), 1);
    AnchorShare.Host.Reply cr3 = raceHost.Receive(3, RequestFromWire(claim3), 1);
    CheckText(cr2.Answer.Reason, "", "first claim of one place wins");
    CheckText(cr3.Answer.Reason, AnchorShare.Taken, "second claim gets 'This place is taken'");
    Check(raceHost.Board.ClaimAt("middle") is Claim winner && winner.Owner == 2 && !cr3.BoardChanged, "second claim leaves the winner on the place");
    g2.Receive(AnswerFromWire(cr2.Answer), 1);
    g3.Receive(AnswerFromWire(cr3.Answer), 1);
    Check(g3.Board.ClaimAt("middle") is Claim seen && seen.Owner == 2, "third player sees the winner's claim");

    // Moving another player's place is refused with the same network text.
    AnchorShare.Request foreignMove = g3.BeginMove("arcade", "middle", new AnchorPose(0.5f, 0, 0), "m3", 2);
    AnchorShare.Host.Reply fm = raceHost.Receive(3, RequestFromWire(foreignMove), 2);
    CheckText(fm.Answer.Reason, AnchorShare.Taken, "moving another player's place says 'This place is taken'");
    Check(!fm.BoardChanged, "refused move changes nothing");

    // A guest-added place goes away when its player leaves; the other guest stays.
    AnchorBoard fullBoard = new("arcade", bigFloor, new[] { PlaceAnchor("solo", 0, 0) });
    var fullHost = new AnchorShare.Host(fullBoard);
    var f2 = new AnchorShare.Guest(2);
    var f3 = new AnchorShare.Guest(3);
    fullHost.Receive(2, RequestFromWire(f2.BeginJoin("arcade", new[] { new AnchorShare.SharedCabinet("washer", 1.05f, "solo") }, "j2", 0)), 0);
    Check(fullHost.JoinedCount == 1, "guest 2 got the only room place");
    AnchorShare.Request jf3 = f3.BeginJoin("arcade", new[] { new AnchorShare.SharedCabinet("ring", 1.2f, "") }, "j3", 0.1);
    AnchorShare.Host.Reply rf3 = fullHost.Receive(3, RequestFromWire(jf3), 0.1);
    CheckText(rf3.Answer.Reason, "", "guest 3 gets an added place");
    Check(rf3.Board.ClaimOf(3, "ring") is Claim addedClaim, "guest 3 has a claim");
    string guestAddedId = rf3.Board.ClaimOf(3, "ring")?.Anchor;
    Check(guestAddedId != null && guestAddedId != "solo" && rf3.Board.Anchors.Any(a => a.Id == guestAddedId && a.Added), "the added place is on the board");
    Check(fullHost.IsGuestAnchor(guestAddedId), "the added place is remembered as made for a guest");
    f2.Receive(AnswerFromWire(fullHost.Receive(2, RequestFromWire(f2.BeginJoin("arcade", new[] { new AnchorShare.SharedCabinet("washer", 1.05f, "solo") }, "j2b", 0.2)), 0.2).Answer), 0.2);
    AnchorShare.Host.Reply left2 = fullHost.PlayerLeft(2);
    Check(left2 != null && left2.BoardChanged && left2.Answer != null, "leaving releases claims");
    Check(left2.Board.ClaimOf(2, "washer") == null, "left player's claim is gone");
    Check(left2.Board.ClaimAt("solo") == null, "left player's place is free again");
    Check(left2.Board.ClaimOf(3, "ring") is Claim still && still.Anchor == guestAddedId, "other guest keeps its claim");
    Check(fullHost.JoinedCount == 1, "only the other guest is still joined");
    // Guest 3 left too.
    AnchorShare.Host.Reply left3 = fullHost.PlayerLeft(3);
    Check(fullHost.JoinedCount == 0 && !fullHost.IsGuestAnchor(guestAddedId), "last guest leaving removes its added place");
    Check(fullHost.Board.Anchors.Count == 1 && fullHost.Board.Anchors[0].Id == "solo", "no guest places remain");
}

// Join rollback: no cabinet gets a place when not all fit.
{
    var tiny = new AnchorBoard("arcade", new Floor(0, 0, 0.5f, 0.5f), Array.Empty<Anchor>());
    var host = new AnchorShare.Host(tiny);
    var guest = new AnchorShare.Guest(2);
    AnchorShare.Request join = guest.BeginJoin("arcade", new[]
    {
        new AnchorShare.SharedCabinet("ring", 0.5f, ""),
        new AnchorShare.SharedCabinet("washer", 0.5f, ""),
    }, "join", 0);
    AnchorShare.Host.Reply reply = host.Receive(2, RequestFromWire(join), 0);
    CheckText(reply.Answer.Reason, AnchorShare.NoRoom, "join with no room says why");
    Check(!reply.BoardChanged && host.Board.Anchors.Count == 0 && host.Board.Claims.Count == 0 && host.Board.Revision == 0,
        "a failed join gives none a place");
    Check(host.JoinedCount == 0, "a failed join does not join");
    AnchorShare.Guest.Outcome outcome = guest.Receive(AnswerFromWire(reply.Answer), 0);
    Check(outcome != null && outcome.Completed != null && outcome.Reason == AnchorShare.NoRoom && !outcome.JoinSucceeded && !guest.Joined, "guest stays local after a failed join");
}

// Other world: not joined, no claims, and old claims are released.
{
    AnchorBoard board = SharedBoard();
    var host = new AnchorShare.Host(board);
    var guest = new AnchorShare.Guest(2);
    AnchorShare.Request join = guest.BeginJoin("arcade", new[] { new AnchorShare.SharedCabinet("washer", 1.05f, "middle") }, "join", 0);
    AnchorShare.Host.Reply reply = host.Receive(2, RequestFromWire(join), 0);
    guest.Receive(AnswerFromWire(reply.Answer), 0);
    Check(guest.Joined && host.Board.ClaimOf(2, "washer") != null, "guest is in the arcade");
    AnchorShare.Request away = guest.BeginJoin("midnight", new[] { new AnchorShare.SharedCabinet("washer", 1.05f, "middle") }, "away", 1);
    AnchorShare.Host.Reply gone = host.Receive(2, RequestFromWire(away), 1);
    CheckText(gone.Answer.Reason, AnchorShare.OtherRoom, "another world is refused");
    Check(gone.BoardChanged && host.Board.ClaimOf(2, "washer") == null && host.JoinedCount == 0, "changing the world releases the old claims");
    AnchorShare.Guest.Outcome outAway = guest.Receive(AnswerFromWire(gone.Answer), 1);
    Check(outAway != null && outAway.Reason == AnchorShare.OtherRoom && !guest.Joined, "guest leaves the shared board on another world");
    AnchorShare.Request claim = guest.BeginClaim("midnight", "middle", "washer", 1.05f, "claim", 2);
    AnchorShare.Host.Reply wrong = host.Receive(2, RequestFromWire(claim), 2);
    CheckText(wrong.Answer.Reason, AnchorShare.OtherRoom, "requests from another world are not applied");
    Check(!wrong.BoardChanged, "another world's claim changes nothing");
}

// A guest that starts over goes on with its numbers. A used number would be answered without being applied.
{
    var host = new AnchorShare.Host(SharedBoard());
    var earlier = new AnchorShare.Guest(2);
    host.Receive(2, RequestFromWire(earlier.BeginJoin("arcade", new[] { new AnchorShare.SharedCabinet("washer", 1.05f, "middle") }, "j", 0)), 0);
    earlier.Cancel("");
    var again = new AnchorShare.Guest(2, earlier.NextRequest);
    AnchorShare.Host.Reply away = host.Receive(2, RequestFromWire(again.BeginJoin("midnight", Array.Empty<AnchorShare.SharedCabinet>(), "j", 1)), 1);
    CheckText(away.Answer.Reason, AnchorShare.OtherRoom, "a guest that starts over is asked afresh");
    Check(host.Board.ClaimOf(2, "washer") == null, "its old claim is released");
}

// Rate limit: 20 requests a second per player, more are dropped.
{
    var host = new AnchorShare.Host(SharedBoard());
    var guest = new AnchorShare.Guest(2);
    host.Receive(2, RequestFromWire(guest.BeginJoin("arcade", Array.Empty<AnchorShare.SharedCabinet>(), "j", 0)), 0);
    int accepted = 0, dropped = 0;
    for (int i = 0; i < 20; i++)
    {
        AnchorShare.Request moveRequest = guest.BeginMove("arcade", "middle", new AnchorPose(i % 2 == 0 ? 1f : 2f, 1, 0), "a" + i, 1.0);
        AnchorShare.Host.Reply r = host.Receive(2, RequestFromWire(moveRequest), 1.0);
        if (r != null && !r.Dropped && r.Answer.Reason.Length == 0)
            accepted++;
    }
    for (int i = 0; i < 5; i++)
    {
        AnchorShare.Request moveRequest = guest.BeginMove("arcade", "middle", new AnchorPose(2f, 2, 0), "b" + i, 1.1);
        AnchorShare.Host.Reply r = host.Receive(2, RequestFromWire(moveRequest), 1.1);
        if (r != null && r.Dropped)
            dropped++;
    }
    Check(accepted == 20 && dropped == 5, $"20 requests per second pass, the rest drop ({accepted}, {dropped})");
    AnchorShare.Request later = guest.BeginMove("arcade", "middle", new AnchorPose(2f, 2, 0), "later", 2.2);
    AnchorShare.Host.Reply okLater = host.Receive(2, RequestFromWire(later), 2.2);
    Check(okLater != null && !okLater.Dropped && okLater.Answer.Reason.Length == 0, "after a second requests pass again");
}

// Untrusted values reach the board checks and never throw out of the host.
{
    var host = new AnchorShare.Host(SharedBoard());
    var guest = new AnchorShare.Guest(2);
    host.Receive(2, RequestFromWire(guest.BeginJoin("arcade", Array.Empty<AnchorShare.SharedCabinet>(), "j", 0)), 0);
    int revision = host.Board.Revision;
    AnchorShare.Request[] bad =
    {
        new() { Number = 50, Room = "arcade", Kind = AnchorShare.Kind.Move, Anchor = "missing", Pose = new AnchorPose(0, 0, 0) },
        new() { Number = 51, Room = "arcade", Kind = AnchorShare.Kind.Move, Anchor = "middle", Pose = new AnchorPose(float.NaN, 0, 0) },
        new() { Number = 52, Room = "arcade", Kind = AnchorShare.Kind.Claim, Anchor = "middle", Cabinet = "washer", Width = float.NaN },
        new() { Number = 53, Room = "arcade", Kind = AnchorShare.Kind.Claim, Anchor = "missing", Cabinet = "washer", Width = 1f },
        new() { Number = 54, Room = "arcade", Kind = AnchorShare.Kind.Add, Pose = new AnchorPose(float.PositiveInfinity, 0, 0) },
        new() { Number = 55, Room = "arcade", Kind = AnchorShare.Kind.Remove, Anchor = "left" },
        new() { Number = 57, Room = "arcade", Kind = AnchorShare.Kind.Claim, Anchor = null, Cabinet = null, Width = -1 },
        new() { Number = 59, Room = "arcade", Kind = AnchorShare.Kind.Claim, Anchor = "middle", Cabinet = "", Width = 1f },
    };
    foreach (AnchorShare.Request request in bad)
    {
        try
        {
            AnchorShare.Host.Reply r = host.Receive(2, request, 2 + request.Number);
            Check(r != null && (r.Dropped || r.Answer.Reason.Length > 0), "bad request refused " + request.Number);
        }
        catch (Exception e)
        {
            Fail($"bad request {request.Number} threw {e.GetType().Name}");
        }
    }
    Check(host.Board.Revision == revision, "bad requests leave the board unchanged");
    Check(host.Board.ClaimAt("left")?.Owner == 1, "the room's place stays with the opener");
    AnchorShare.Host.Reply nullRequest = host.Receive(2, null, 10);
    Check(nullRequest != null && nullRequest.Dropped, "a null request is dropped");
    AnchorShare.Host.Reply nullLeave = host.Receive(2, new AnchorShare.Request { Number = 58, Room = "arcade", Kind = AnchorShare.Kind.Leave, Cabinet = null }, 10.1);
    Check(nullLeave != null && !nullLeave.Dropped && nullLeave.Answer.Reason.Length == 0 && !nullLeave.BoardChanged, "leaving a missing cabinet is harmless");
}

// Guest-added free places are tracked and go away when their guest leaves.
{
    AnchorBoard board = SharedBoard();
    var host = new AnchorShare.Host(board);
    var guest = new AnchorShare.Guest(2);
    host.Receive(2, RequestFromWire(guest.BeginJoin("arcade", Array.Empty<AnchorShare.SharedCabinet>(), "j", 0)), 0);
    AnchorShare.Request guestAddRequest = guest.BeginAdd("arcade", new AnchorPose(0, 3, 0), "add", 1);
    AnchorShare.Host.Reply guestAddedReply = host.Receive(2, RequestFromWire(guestAddRequest), 1);
    string guestAddedId = guestAddedReply?.Board?.Anchors.LastOrDefault(a => a.Added)?.Id;
    CheckText(guestAddedReply?.Answer?.Reason ?? "", "", "guest adds a free place");
    Check(guestAddedId != null && guestAddedReply.Board.ClaimAt(guestAddedId) == null && host.IsGuestAnchor(guestAddedId),
        "guest-added free place is remembered");
    AnchorShare.Host.Reply left = host.PlayerLeft(2);
    Check(left != null && left.BoardChanged && guestAddedId != null && left.Board.Anchors.All(a => a.Id != guestAddedId)
        && !host.IsGuestAnchor(guestAddedId), "unclaimed guest-added place goes away when the guest leaves");
}

// A guest cannot add a place outside the floor.
{
    AnchorBoard board = SharedBoard();
    var host = new AnchorShare.Host(board);
    var guest = new AnchorShare.Guest(2);
    host.Receive(2, RequestFromWire(guest.BeginJoin("arcade", Array.Empty<AnchorShare.SharedCabinet>(), "j", 0)), 0);
    int revision = host.Board.Revision;
    AnchorShare.Request away = guest.BeginAdd("arcade", new AnchorPose(100, 100, 0), "away", 1);
    AnchorShare.Host.Reply reply = host.Receive(2, RequestFromWire(away), 1);
    CheckText(reply.Answer.Reason, "Outside of the room", "guest add outside the floor is refused");
    Check(!reply.BoardChanged && host.Board.Revision == revision, "refused guest add changes nothing");
}

// A failed rejoin gives the guest no place and releases its old claims.
{
    var room = new AnchorBoard("arcade", new Floor(0, 0, 2, 2), new[] { PlaceAnchor("a", 1, 1) });
    var host = new AnchorShare.Host(room);
    var guest = new AnchorShare.Guest(2);
    AnchorShare.Host.Reply firstJoin = host.Receive(2, RequestFromWire(guest.BeginJoin("arcade",
        new[] { new AnchorShare.SharedCabinet("washer", 0.5f, "a") }, "j1", 0)), 0);
    CheckText(firstJoin.Answer.Reason, "", "guest joins before the failed rejoin");
    AnchorShare.Host.Reply again = host.Receive(2, RequestFromWire(guest.BeginJoin("arcade",
        new[] { new AnchorShare.SharedCabinet("ring", 0.5f, ""), new AnchorShare.SharedCabinet("huge", 5f, "") }, "j2", 0.1)), 0.1);
    CheckText(again.Answer.Reason, AnchorShare.NoRoom, "failed rejoin says there is no room");
    Check(again.BoardChanged && !host.IsJoined(2) && host.Board.ClaimOf(2, "washer") == null
        && host.Board.ClaimOf(2, "ring") == null && host.Board.Anchors.Count == 1,
        "failed rejoin releases the old claim and adds none");
}

Console.WriteLine(failed == 0 ? "anchor board: all checks passed" : $"anchor board: {failed} checks FAILED");
return failed;
