using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.UI;

namespace Xrcade.Loading;

/// <summary>
/// Takes an old node out of the tree at once, so that its scripts leave while all of it is still
/// there and its ports are closed, and frees its parts a few at a time within the frame budget. An optional loading sign stays until the node is gone.
/// </summary>
public sealed class NodeDisposal
{
    private readonly List<Node> _nodes;
    private int _next;
    private LoadingSign _sign;

    public bool Done { get; private set; }
    public LoadingSign Sign { get => _sign; set => _sign = value; }

    public NodeDisposal(Node node, LoadingSign sign = null)
    {
        _sign = sign;
        node.GetParent()?.RemoveChild(node);
        _nodes = new List<Node>();
        Collect(node, _nodes);
        _nodes.Add(node);
    }

    private static void Collect(Node parent, List<Node> nodes)
    {
        // A segmented control queues a deferred snap when its children change; free it with its buttons.
        if (parent is Segmented)
            return;
        var children = parent.GetChildren();
        // Children that point at earlier siblings exit first, while those siblings still exist.
        for (int i = children.Count - 1; i >= 0; i--)
        {
            Collect(children[i], nodes);
            nodes.Add(children[i]);
        }
    }

    /// <summary>Frees children until the budget is spent; always progresses by at least one child.</summary>
    public bool Step(double budgetMs = LoadingQueue.BudgetMilliseconds)
    {
        if (Done)
            return true;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (_next < _nodes.Count)
        {
            Node node = _nodes[_next++];
            if (GodotObject.IsInstanceValid(node))
            {
                Node parent = node.GetParent();
                if (parent != null)
                    parent.RemoveChild(node);
                node.Free();
            }
            if (_next < _nodes.Count && clock.Elapsed.TotalMilliseconds >= budgetMs)
                break;
        }
        if (_next >= _nodes.Count)
        {
            Done = true;
            if (_sign != null && GodotObject.IsInstanceValid(_sign))
                _sign.End();
        }
        return Done;
    }

    /// <summary>Frees all that is left now.</summary>
    public void Finish() => Step(double.MaxValue);
}
