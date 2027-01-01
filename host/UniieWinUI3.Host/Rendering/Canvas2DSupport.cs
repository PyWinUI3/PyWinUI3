using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Windows.Foundation;
using Windows.UI;

namespace UniieWinUI3.Host.Rendering;

internal static class Canvas2DSupport
{
    private sealed class Holder
    {
        public JsonArray? Shapes;

        public Dictionary<string, int>? Index;
    }

    private static readonly ConditionalWeakTable<CanvasControl, Holder> Store = new();

    public static CanvasControl Create()
    {
        var control = new CanvasControl
        {
            ClearColor = Colors.Transparent,
        };

        control.Draw += OnDraw;
        return control;
    }

    public static void SetShapes(CanvasControl control, JsonArray shapes)
    {
        Store.AddOrUpdate(control, new Holder { Shapes = shapes, Index = null });
        control.Invalidate();
    }

    public static void UpdateShapes(CanvasControl control, JsonArray updates)
    {
        if (!Store.TryGetValue(control, out var holder) || holder.Shapes is null)
        {
            return;
        }

        holder.Index ??= BuildIndex(holder.Shapes);

        var changed = false;

        foreach (var item in updates)
        {
            if (item is not JsonObject patch)
            {
                continue;
            }

            var id = ValueParsers.AsString(patch["id"]);
            if (string.IsNullOrEmpty(id))
            {
                continue;
            }

            if (!holder.Index.TryGetValue(id, out var slot))
            {
                continue;
            }

            if (holder.Shapes[slot] is not JsonObject shape)
            {
                continue;
            }

            foreach (var pair in patch)
            {
                if (pair.Key == "id")
                {
                    continue;
                }

                shape[pair.Key] = pair.Value?.DeepClone();
            }

            changed = true;
        }

        if (changed)
        {
            control.Invalidate();
        }
    }

    private static Dictionary<string, int> BuildIndex(JsonArray shapes)
    {
        var index = new Dictionary<string, int>(shapes.Count);

        for (var i = 0; i < shapes.Count; i++)
        {
            if (shapes[i] is JsonObject obj
                && ValueParsers.AsString(obj["id"]) is { Length: > 0 } id)
            {
                index[id] = i;
            }
        }

        return index;
    }

    private static void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        try
        {
            DrawCore(sender, args);
        }
        catch (Exception ex)
        {
            HostLog.Write(ex, "Canvas2D.Draw");
        }
    }

    private static void DrawCore(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (!Store.TryGetValue(sender, out var holder) || holder.Shapes is null)
        {
            return;
        }

        var session = args.DrawingSession;

        foreach (var node in holder.Shapes)
        {
            if (node is not JsonObject shape)
            {
                continue;
            }

            var type = ValueParsers.AsString(shape["type"]) ?? "";
            var stroke = ValueParsers.AsColor(shape["stroke"]);
            var fill = ValueParsers.AsColor(shape["fill"]);
            var strokeWidth = (float)(ValueParsers.AsDouble(shape["strokeWidth"]) ?? 1);

            switch (type)
            {
                case "line":
                {
                    if (stroke is not { } lineColor)
                    {
                        break;
                    }

                    session.DrawLine(
                        (float)(ValueParsers.AsDouble(shape["x1"]) ?? 0),
                        (float)(ValueParsers.AsDouble(shape["y1"]) ?? 0),
                        (float)(ValueParsers.AsDouble(shape["x2"]) ?? 0),
                        (float)(ValueParsers.AsDouble(shape["y2"]) ?? 0),
                        lineColor,
                        strokeWidth);
                    break;
                }

                case "rect":
                {
                    var x = (float)(ValueParsers.AsDouble(shape["x"]) ?? 0);
                    var y = (float)(ValueParsers.AsDouble(shape["y"]) ?? 0);
                    var w = (float)(ValueParsers.AsDouble(shape["w"]) ?? 0);
                    var h = (float)(ValueParsers.AsDouble(shape["h"]) ?? 0);
                    var radius = (float)(ValueParsers.AsDouble(shape["radius"]) ?? 0);
                    var rect = new Rect(x, y, w, h);

                    if (fill is { } rectFill)
                    {
                        if (radius > 0)
                        {
                            using var rounded = CanvasGeometry.CreateRoundedRectangle(
                                sender, x, y, w, h, radius, radius);
                            session.FillGeometry(rounded, rectFill);
                        }
                        else
                        {
                            session.FillRectangle(rect, rectFill);
                        }
                    }

                    if (stroke is { } rectStroke)
                    {
                        if (radius > 0)
                        {
                            using var rounded = CanvasGeometry.CreateRoundedRectangle(
                                sender, x, y, w, h, radius, radius);
                            session.DrawGeometry(rounded, rectStroke, strokeWidth);
                        }
                        else
                        {
                            session.DrawRectangle(rect, rectStroke, strokeWidth);
                        }
                    }

                    break;
                }

                case "ellipse":
                {
                    var cx = (float)(ValueParsers.AsDouble(shape["cx"]) ?? 0);
                    var cy = (float)(ValueParsers.AsDouble(shape["cy"]) ?? 0);
                    var rx = (float)(ValueParsers.AsDouble(shape["rx"]) ?? 0);
                    var ry = (float)(ValueParsers.AsDouble(shape["ry"]) ?? 0);

                    if (fill is { } ellipseFill)
                    {
                        session.FillEllipse(cx, cy, rx, ry, ellipseFill);
                    }

                    if (stroke is { } ellipseStroke)
                    {
                        session.DrawEllipse(cx, cy, rx, ry, ellipseStroke, strokeWidth);
                    }

                    break;
                }

                case "path":
                {
                    var d = ValueParsers.AsString(shape["d"]);
                    if (string.IsNullOrWhiteSpace(d))
                    {
                        break;
                    }

                    using var geometry = BuildGeometry(sender, d);
                    if (geometry is null)
                    {
                        break;
                    }

                    if (fill is { } pathFill)
                    {
                        session.FillGeometry(geometry, pathFill);
                    }

                    if (stroke is { } pathStroke)
                    {
                        session.DrawGeometry(geometry, pathStroke, strokeWidth);
                    }

                    break;
                }

                // 任意多边形：3D 软件投影出来的面片就是它，比拼 path 字符串省得多
                case "polygon":
                {
                    if (shape["points"] is not JsonArray pointArray || pointArray.Count < 3)
                    {
                        break;
                    }

                    var vertices = new List<System.Numerics.Vector2>(pointArray.Count);
                    foreach (var item in pointArray)
                    {
                        if (item is JsonArray pair && pair.Count >= 2)
                        {
                            vertices.Add(new System.Numerics.Vector2(
                                (float)(ValueParsers.AsDouble(pair[0]) ?? 0),
                                (float)(ValueParsers.AsDouble(pair[1]) ?? 0)));
                        }
                    }

                    if (vertices.Count < 3)
                    {
                        break;
                    }

                    using var polygon = CanvasGeometry.CreatePolygon(sender, vertices.ToArray());

                    if (fill is { } polygonFill)
                    {
                        session.FillGeometry(polygon, polygonFill);
                    }

                    if (stroke is { } polygonStroke)
                    {
                        session.DrawGeometry(polygon, polygonStroke, strokeWidth);
                    }

                    break;
                }

                case "text":
                {
                    var text = ValueParsers.AsString(shape["text"]) ?? "";
                    if (text.Length == 0)
                    {
                        break;
                    }

                    var color = stroke ?? fill ?? Colors.Black;
                    var size = (float)(ValueParsers.AsDouble(shape["size"]) ?? 14);
                    using var format = new CanvasTextFormat
                    {
                        FontSize = size,
                        WordWrapping = CanvasWordWrapping.NoWrap,
                    };

                    session.DrawText(
                        text,
                        (float)(ValueParsers.AsDouble(shape["x"]) ?? 0),
                        (float)(ValueParsers.AsDouble(shape["y"]) ?? 0),
                        color,
                        format);
                    break;
                }
            }
        }
    }

    private static CanvasGeometry? BuildGeometry(ICanvasResourceCreator creator, string d)
    {
        var tokens = ExtendedProperties.TokenizePath(d);
        if (tokens.Count == 0)
        {
            return null;
        }

        var builder = new CanvasPathBuilder(creator);
        var figureOpen = false;
        var index = 0;
        var command = 'M';

        double curX = 0, curY = 0;
        double startX = 0, startY = 0;
        double ctrlX = 0, ctrlY = 0;
        char previous = '\0';

        bool HasNumber() => index < tokens.Count && tokens[index] is double;

        double ReadNumber()
        {
            var value = (double)tokens[index];
            index++;
            return value;
        }

        void EnsureFigure()
        {
            if (figureOpen)
            {
                return;
            }

            builder.BeginFigure(new System.Numerics.Vector2((float)curX, (float)curY));
            figureOpen = true;
        }

        while (index < tokens.Count)
        {
            if (tokens[index] is char explicitCommand)
            {
                command = explicitCommand;
                index++;
            }

            var relative = char.IsLower(command);
            var upper = char.ToUpperInvariant(command);

            switch (upper)
            {
                case 'M':
                {
                    if (!HasNumber())
                    {
                        goto done;
                    }

                    var x = ReadNumber();
                    var y = ReadNumber();
                    if (relative)
                    {
                        x += curX;
                        y += curY;
                    }

                    if (figureOpen)
                    {
                        builder.EndFigure(CanvasFigureLoop.Open);
                        figureOpen = false;
                    }

                    curX = x;
                    curY = y;
                    startX = x;
                    startY = y;
                    builder.BeginFigure(new System.Numerics.Vector2((float)x, (float)y));
                    figureOpen = true;
                    command = relative ? 'l' : 'L';
                    previous = 'M';
                    break;
                }

                case 'L':
                    while (HasNumber())
                    {
                        var x = ReadNumber();
                        var y = ReadNumber();
                        if (relative)
                        {
                            x += curX;
                            y += curY;
                        }

                        curX = x;
                        curY = y;
                        EnsureFigure();
                        builder.AddLine(new System.Numerics.Vector2((float)x, (float)y));
                    }

                    previous = command;
                    break;

                case 'H':
                    while (HasNumber())
                    {
                        var x = ReadNumber();
                        if (relative)
                        {
                            x += curX;
                        }

                        curX = x;
                        EnsureFigure();
                        builder.AddLine(new System.Numerics.Vector2((float)curX, (float)curY));
                    }

                    previous = command;
                    break;

                case 'V':
                    while (HasNumber())
                    {
                        var y = ReadNumber();
                        if (relative)
                        {
                            y += curY;
                        }

                        curY = y;
                        EnsureFigure();
                        builder.AddLine(new System.Numerics.Vector2((float)curX, (float)curY));
                    }

                    previous = command;
                    break;

                case 'C':
                    while (HasNumber())
                    {
                        var x1 = ReadNumber();
                        var y1 = ReadNumber();
                        var x2 = ReadNumber();
                        var y2 = ReadNumber();
                        var x = ReadNumber();
                        var y = ReadNumber();
                        if (relative)
                        {
                            x1 += curX;
                            y1 += curY;
                            x2 += curX;
                            y2 += curY;
                            x += curX;
                            y += curY;
                        }

                        ctrlX = x2;
                        ctrlY = y2;
                        curX = x;
                        curY = y;
                        EnsureFigure();
                        builder.AddCubicBezier(
                            new System.Numerics.Vector2((float)x1, (float)y1),
                            new System.Numerics.Vector2((float)x2, (float)y2),
                            new System.Numerics.Vector2((float)x, (float)y));
                    }

                    previous = command;
                    break;

                case 'S':
                    while (HasNumber())
                    {
                        var reflect = previous is 'C' or 'c' or 'S' or 's';
                        var x1 = reflect ? 2 * curX - ctrlX : curX;
                        var y1 = reflect ? 2 * curY - ctrlY : curY;

                        var x2 = ReadNumber();
                        var y2 = ReadNumber();
                        var x = ReadNumber();
                        var y = ReadNumber();
                        if (relative)
                        {
                            x2 += curX;
                            y2 += curY;
                            x += curX;
                            y += curY;
                        }

                        ctrlX = x2;
                        ctrlY = y2;
                        curX = x;
                        curY = y;
                        EnsureFigure();
                        builder.AddCubicBezier(
                            new System.Numerics.Vector2((float)x1, (float)y1),
                            new System.Numerics.Vector2((float)x2, (float)y2),
                            new System.Numerics.Vector2((float)x, (float)y));
                    }

                    previous = command;
                    break;

                case 'Q':
                    while (HasNumber())
                    {
                        var cx = ReadNumber();
                        var cy = ReadNumber();
                        var x = ReadNumber();
                        var y = ReadNumber();
                        if (relative)
                        {
                            cx += curX;
                            cy += curY;
                            x += curX;
                            y += curY;
                        }

                        ctrlX = cx;
                        ctrlY = cy;
                        curX = x;
                        curY = y;
                        EnsureFigure();
                        builder.AddQuadraticBezier(
                            new System.Numerics.Vector2((float)cx, (float)cy),
                            new System.Numerics.Vector2((float)x, (float)y));
                    }

                    previous = command;
                    break;

                case 'T':
                    while (HasNumber())
                    {
                        var reflect = previous is 'Q' or 'q' or 'T' or 't';
                        var cx = reflect ? 2 * curX - ctrlX : curX;
                        var cy = reflect ? 2 * curY - ctrlY : curY;

                        var x = ReadNumber();
                        var y = ReadNumber();
                        if (relative)
                        {
                            x += curX;
                            y += curY;
                        }

                        ctrlX = cx;
                        ctrlY = cy;
                        curX = x;
                        curY = y;
                        EnsureFigure();
                        builder.AddQuadraticBezier(
                            new System.Numerics.Vector2((float)cx, (float)cy),
                            new System.Numerics.Vector2((float)x, (float)y));
                    }

                    previous = command;
                    break;

                case 'A':
                    while (HasNumber())
                    {
                        var rx = ReadNumber();
                        var ry = ReadNumber();
                        var rotation = ReadNumber();
                        var largeArc = ReadNumber() != 0;
                        var sweep = ReadNumber() != 0;
                        var x = ReadNumber();
                        var y = ReadNumber();
                        if (relative)
                        {
                            x += curX;
                            y += curY;
                        }

                        curX = x;
                        curY = y;
                        EnsureFigure();

                        if (rx <= 0 || ry <= 0)
                        {
                            builder.AddLine(new System.Numerics.Vector2((float)x, (float)y));
                            continue;
                        }

                        builder.AddArc(
                            new System.Numerics.Vector2((float)x, (float)y),
                            (float)rx,
                            (float)ry,
                            (float)rotation,
                            sweep ? CanvasSweepDirection.Clockwise : CanvasSweepDirection.CounterClockwise,
                            largeArc ? CanvasArcSize.Large : CanvasArcSize.Small);
                    }

                    previous = command;
                    break;

                case 'Z':
                    if (figureOpen)
                    {
                        builder.EndFigure(CanvasFigureLoop.Closed);
                        figureOpen = false;
                    }

                    curX = startX;
                    curY = startY;
                    previous = command;
                    break;

                default:
                    goto done;
            }
        }

        done:
        if (figureOpen)
        {
            builder.EndFigure(CanvasFigureLoop.Open);
        }

        try
        {
            return CanvasGeometry.CreatePath(builder);
        }
        catch
        {
            return null;
        }
    }
}
