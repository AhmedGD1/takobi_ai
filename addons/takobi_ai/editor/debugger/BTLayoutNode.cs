#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace TakobiAI.Editor;

/// <summary>
/// Tidy tree layout for the debugger graph. Parents are centered above their children, siblings never overlap,
/// and subtrees are packed as tightly as their contours allow.
/// </summary>
/// <remarks>
/// Port of the layout used by Beehave's debugger, itself based on
/// https://rachel53461.wordpress.com/2014/04/20/algorithm-for-drawing-trees/.
/// Build the tree with <see cref="AddChild"/>, set <see cref="Size"/> on every node, then call
/// <see cref="UpdatePositions"/> on the root and read <see cref="X"/> and <see cref="Y"/>.
/// </remarks>
internal sealed class BTLayoutNode
{
    /// <summary>Final position (top-left corner) after <see cref="UpdatePositions"/>.</summary>
    public float X, Y;

    /// <summary>Size of the visual node. Fill in before laying out.</summary>
    public Vector2 Size;

    public readonly List<BTLayoutNode> Children = [];
    public BTLayoutNode Parent;

    private readonly float siblingGap;
    private readonly float levelGap;

    private float mod;
    private int siblingIndex;
    private bool horizontal;

    /// <param name="siblingGap">Minimum space between neighbours on the same level.</param>
    /// <param name="levelGap">Space between a level and the next one.</param>
    public BTLayoutNode(float siblingGap, float levelGap)
    {
        this.siblingGap = siblingGap;
        this.levelGap = levelGap;
    }

    private float LayoutSize => horizontal ? Size.Y : Size.X;

    private bool IsLeaf => Children.Count == 0;
    private bool IsMostLeft => Parent is null || siblingIndex == 0;
    private bool IsMostRight => Parent is null || siblingIndex == Parent.Children.Count - 1;

    private BTLayoutNode PreviousSibling => IsMostLeft ? null : Parent.Children[siblingIndex - 1];
    private BTLayoutNode NextSibling => IsMostRight ? null : Parent.Children[siblingIndex + 1];
    private BTLayoutNode MostLeftSibling => Parent?.Children[0];

    public void AddChild(BTLayoutNode child)
    {
        child.Parent = this;
        child.siblingIndex = Children.Count;
        Children.Add(child);
    }

    /// <summary>Lays out this node and everything below it. <paramref name="horizontally"/> grows the tree left to right instead of top to bottom.</summary>
    public void UpdatePositions(bool horizontally)
    {
        SetOrientation(this, horizontally);
        Initialize(this, 0);
        CalculateInitialX(this);
        CheckAllChildrenOnScreen(this);
        CalculateFinalPositions(this, 0);

        if (horizontally)
        {
            SwapXY(this);
            CalculateX(this, 0);
        }
        else
        {
            CalculateY(this, 0);
        }
    }

    private static void SetOrientation(BTLayoutNode node, bool horizontally)
    {
        node.horizontal = horizontally;

        foreach (var child in node.Children)
            SetOrientation(child, horizontally);
    }

    private static void Initialize(BTLayoutNode node, int depth)
    {
        node.X = -1;
        node.Y = depth;
        node.mod = 0;

        foreach (var child in node.Children)
            Initialize(child, depth + 1);
    }

    private static void CalculateInitialX(BTLayoutNode node)
    {
        foreach (var child in node.Children)
            CalculateInitialX(child);

        if (node.IsLeaf)
        {
            node.X = node.IsMostLeft
                ? 0
                : node.PreviousSibling.X + node.PreviousSibling.LayoutSize + node.siblingGap;
        }
        else
        {
            float mid;

            if (node.Children.Count == 1)
            {
                var only = node.Children[0];
                mid = only.X + (only.LayoutSize - node.LayoutSize) / 2f;
            }
            else
            {
                var left = node.Children[0];
                var right = node.Children[^1];
                mid = (left.X + right.X + right.LayoutSize - node.LayoutSize) / 2f;
            }

            if (node.IsMostLeft)
            {
                node.X = mid;
            }
            else
            {
                node.X = node.PreviousSibling.X + node.PreviousSibling.LayoutSize + node.siblingGap;
                node.mod = node.X - mid;
            }
        }

        if (!node.IsLeaf && !node.IsMostLeft)
            CheckForConflicts(node);
    }

    private static void CalculateFinalPositions(BTLayoutNode node, float modSum)
    {
        node.X += modSum;
        modSum += node.mod;

        foreach (var child in node.Children)
            CalculateFinalPositions(child, modSum);
    }

    private static void CheckAllChildrenOnScreen(BTLayoutNode node)
    {
        var contour = new Dictionary<int, float>();
        LeftContour(node, 0, contour);

        float shift = 0;
        foreach (float left in contour.Values)
        {
            if (left + shift < 0)
                shift = -left;
        }

        if (shift > 0)
        {
            node.X += shift;
            node.mod += shift;
        }
    }

    private static void CheckForConflicts(BTLayoutNode node)
    {
        float minDistance = node.siblingGap;
        float shiftValue = 0;
        BTLayoutNode shiftSibling = null;

        var nodeContour = new Dictionary<int, float>();
        LeftContour(node, 0, nodeContour);

        for (var sibling = node.MostLeftSibling; sibling is not null && sibling != node; sibling = sibling.NextSibling)
        {
            var siblingContour = new Dictionary<int, float>();
            RightContour(sibling, 0, siblingContour);

            int firstLevel = (int)node.Y + 1;
            int lastLevel = Math.Min(siblingContour.Keys.Max(), nodeContour.Keys.Max());

            for (int level = firstLevel; level <= lastLevel; level++)
            {
                float distance = nodeContour[level] - siblingContour[level];

                if (distance + shiftValue < minDistance)
                {
                    shiftValue = minDistance - distance;
                    shiftSibling = sibling;
                }
            }
        }

        if (shiftValue > 0)
        {
            node.X += shiftValue;
            node.mod += shiftValue;
            CenterNodesBetween(shiftSibling, node);
        }
    }

    /// <summary>Spreads the siblings that sit between two nodes evenly, after the right one was pushed away.</summary>
    private static void CenterNodesBetween(BTLayoutNode left, BTLayoutNode right)
    {
        var siblings = left.Parent.Children;
        int leftIndex = left.siblingIndex;
        int rightIndex = right.siblingIndex;

        int between = rightIndex - leftIndex - 1;
        if (between <= 0)
            return;

        float space = right.X - left.X - left.LayoutSize;
        for (int i = leftIndex + 1; i < rightIndex; i++)
            space -= siblings[i].LayoutSize;

        float gap = space / (between + 1);

        var previous = left;
        for (var middle = left.NextSibling; middle != right; middle = middle.NextSibling)
        {
            float offset = previous.X + previous.LayoutSize + gap - middle.X;
            middle.X += offset;
            middle.mod += offset;
            previous = middle;
        }
    }

    private static void LeftContour(BTLayoutNode node, float modSum, Dictionary<int, float> values)
    {
        float left = node.X + modSum;
        int depth = (int)node.Y;

        values[depth] = values.TryGetValue(depth, out float current) ? Math.Min(current, left) : left;

        modSum += node.mod;
        foreach (var child in node.Children)
            LeftContour(child, modSum, values);
    }

    private static void RightContour(BTLayoutNode node, float modSum, Dictionary<int, float> values)
    {
        float right = node.X + modSum + node.LayoutSize;
        int depth = (int)node.Y;

        values[depth] = values.TryGetValue(depth, out float current) ? Math.Max(current, right) : right;

        modSum += node.mod;
        foreach (var child in node.Children)
            RightContour(child, modSum, values);
    }

    private static void SwapXY(BTLayoutNode node)
    {
        foreach (var child in node.Children)
            SwapXY(child);

        (node.X, node.Y) = (node.Y, node.X);
    }

    /// <summary>Horizontal layout: places each level after the widest node of the previous one.</summary>
    private static void CalculateX(BTLayoutNode node, float offset)
    {
        node.X = offset;

        float maxSize = node.Size.X;
        for (var sibling = node.MostLeftSibling; sibling is not null; sibling = sibling.NextSibling)
            maxSize = Math.Max(maxSize, sibling.Size.X);

        foreach (var child in node.Children)
            CalculateX(child, maxSize + offset + node.levelGap);
    }

    /// <summary>Vertical layout: places each level below the tallest node of the previous one.</summary>
    private static void CalculateY(BTLayoutNode node, float offset)
    {
        node.Y = offset;

        float maxSize = node.Size.Y;
        for (var sibling = node.MostLeftSibling; sibling is not null; sibling = sibling.NextSibling)
            maxSize = Math.Max(maxSize, sibling.Size.Y);

        foreach (var child in node.Children)
            CalculateY(child, maxSize + offset + node.levelGap);
    }
}
#endif
