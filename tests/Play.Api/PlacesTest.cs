using System;
using System.Collections.Generic;
using Godot;
using Xrcade.Cabinets;

/// <summary>Drives CabinetAnchors from places_test.gd without Godot Variant structs.</summary>
public partial class PlacesTest : RefCounted
{
    public bool Ready { get; private set; }
    public string Result { get; private set; } = "";
    public string NewId { get; private set; } = "";

    private void Begin()
    {
        Ready = false;
        Result = "";
        NewId = "";
    }

    private void Finish(string error, string id = "")
    {
        Result = error ?? "";
        NewId = id ?? "";
        Ready = true;
    }

    public void ChangeWorld(Node loader, string id) => ((Xrcade.Worlds.WorldLoader)loader).LoadWorld(Xrcade.Worlds.WorldRegistry.Find(id));

    public void Move(Node anchorsNode, string id, float x, float z, float yaw)
    {
        Begin();
        if (anchorsNode is not CabinetAnchors anchors)
        {
            Finish("This place is gone");
            return;
        }
        anchors.Move(id, new AnchorPose(x, z, yaw), error => Finish(error));
    }

    public void Take(Node anchorsNode, string id, string cabinet)
    {
        Begin();
        if (anchorsNode is not CabinetAnchors anchors)
        {
            Finish("This place is gone");
            return;
        }
        anchors.Take(id, cabinet, error => Finish(error));
    }

    public void Leave(Node anchorsNode, string cabinet)
    {
        Begin();
        if (anchorsNode is not CabinetAnchors anchors)
        {
            Finish("");
            return;
        }
        anchors.Leave(cabinet, error => Finish(error));
    }

    public void AddInFrontOfHead(Node anchorsNode)
    {
        Begin();
        if (anchorsNode is not CabinetAnchors anchors)
        {
            Finish("The player cannot be found");
            return;
        }
        anchors.AddInFrontOfHead((error, id) => Finish(error, id));
    }

    public void AddAt(Node anchorsNode, float x, float z, float yaw)
    {
        Begin();
        if (anchorsNode is not CabinetAnchors anchors)
        {
            Finish("This place is gone");
            return;
        }
        anchors.Add(new AnchorPose(x, z, yaw), (error, id) => Finish(error, id));
    }

    public void Remove(Node anchorsNode, string id)
    {
        Begin();
        if (anchorsNode is not CabinetAnchors anchors)
        {
            Finish("This place is gone");
            return;
        }
        anchors.Remove(id, error => Finish(error));
    }

    public void ApplyChooser(Node anchorsNode, Godot.Collections.Dictionary wanted)
    {
        Begin();
        if (anchorsNode is not CabinetAnchors anchors)
        {
            Finish("");
            return;
        }
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Variant key in wanted.Keys)
            map[key.AsString()] = wanted[key].AsString();
        anchors.ApplyChooser(map, error => Finish(error));
    }

    public void ResetPlaces(Node anchorsNode)
    {
        Begin();
        if (anchorsNode is not CabinetAnchors anchors)
        {
            Finish("This place is gone");
            return;
        }
        anchors.ResetPlaces(error => Finish(error));
    }

    public string ClaimAnchor(Node anchorsNode, string cabinet) =>
        anchorsNode is CabinetAnchors anchors ? anchors.FindClaimOf(cabinet)?.Anchor ?? "" : "";

    public string ClaimCabinet(Node anchorsNode, string id) =>
        anchorsNode is CabinetAnchors anchors ? anchors.FindClaim(id)?.Cabinet ?? "" : "";

    public bool IsForeignClaim(Node anchorsNode, string id) =>
        anchorsNode is CabinetAnchors anchors && anchors.ForeignClaim(id) != null;

    public bool IsOwnClaim(Node anchorsNode, string id) =>
        anchorsNode is CabinetAnchors anchors && anchors.FindClaim(id) is { } claim && claim.Owner == anchors.OwnerNumber;
}
