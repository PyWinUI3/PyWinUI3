using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Svg;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 完整 SVG 控件。
///
/// 不自己手写半个 SVG 渲染器：Win2D 的 <see cref="CanvasSvgDocument"/> 走 Direct2D
/// SVG 文档模型，支持路径、形状、渐变、裁剪、mask、filter、文本和 textPath。
/// 这里负责三件 WinUI/协议侧的事：
/// 1. 从文件路径 / data URI / 原始 XML 得到 SVG 文本；
/// 2. 解析 viewBox 和尺寸，按 preserveAspectRatio 算出绘制矩形；
/// 3. 在 CanvasControl.Draw 里把文档绘制到目标区域。
/// </summary>
internal static class SvgSupport
{
    private sealed class Holder
    {
        public CanvasSvgDocument? Document;

        /// <summary>
        /// Win2D 文档必须在 CanvasDevice 已就绪后创建，所以属性阶段只缓存 XML，
        /// 真正的 LoadFromXml 推迟到 Draw。
        /// </summary>
        public string? PendingXml;
        public string? FailedXml;
        public Action<string>? Warn;
        public Rect ViewBox;
        public bool PreserveAspectRatio = true;
        public string? Error;
    }

    private static readonly ConditionalWeakTable<CanvasControl, Holder> Store = new();
    private const string Tag = "UniieWinUI3.Svg";

    public static CanvasControl Create()
    {
        var control = new CanvasControl
        {
            ClearColor = Microsoft.UI.Colors.Transparent,
            Tag = Tag,
        };
        Store.Add(control, new Holder());
        control.Draw += OnDraw;
        return control;
    }

    public static bool IsSvg(FrameworkElement element) =>
        element is CanvasControl control && Equals(control.Tag, Tag);

    /// <summary>
    /// source 支持文件路径、data URI（base64 / URL 编码）和原始 <svg>...</svg>。
    /// 空串表示清空。解析失败不抛给渲染层，只记录错误并在下一次绘制时给出占位提示。
    /// </summary>
    public static void SetSource(
        FrameworkElement element,
        string? source,
        Action<string> warn)
    {
        if (element is not CanvasControl control || !Store.TryGetValue(control, out var holder))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(source))
        {
            QueueXml(control, holder, null, warn);
            return;
        }

        try
        {
            // 读文件 / 解 data URI 可以现在做；Win2D 文档必须等 Draw 阶段再建。
            QueueXml(control, holder, ResolveXml(source), warn);
        }
        catch (Exception ex)
        {
            holder.Error = ex.Message;
            holder.PendingXml = null;
            warn($"SVG 解析失败: {ex.Message}");
        }
    }

    public static void SetText(
        FrameworkElement element,
        string? xml,
        Action<string> warn)
    {
        if (element is not CanvasControl control || !Store.TryGetValue(control, out var holder))
        {
            return;
        }

        QueueXml(
            control,
            holder,
            string.IsNullOrWhiteSpace(xml) ? null : xml,
            warn);
    }

    public static void SetPreserveAspectRatio(FrameworkElement element, bool preserve)
    {
        if (element is CanvasControl control && Store.TryGetValue(control, out var holder))
        {
            holder.PreserveAspectRatio = preserve;
            control.Invalidate();
        }
    }

    private static void QueueXml(
        CanvasControl control,
        Holder holder,
        string? xml,
        Action<string> warn)
    {
        holder.Document?.Dispose();
        holder.Document = null;
        holder.PendingXml = xml;
        holder.Error = null;
        holder.FailedXml = null;
        holder.Warn = warn;
        if (xml is not null)
        {
            holder.ViewBox = ParseViewBox(xml);
        }
        control.Invalidate();
    }

    private static string ResolveXml(string source)
    {
        var text = source.Trim();
        if (text.StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
        {
            return text;
        }

        if (text.StartsWith("data:image/svg+xml", StringComparison.OrdinalIgnoreCase))
        {
            var comma = text.IndexOf(',');
            if (comma < 0)
            {
                throw new FormatException("data URI 缺少逗号");
            }
            var meta = text[..comma];
            var payload = text[(comma + 1)..];
            if (meta.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            {
                return Encoding.UTF8.GetString(Convert.FromBase64String(payload));
            }
            return Uri.UnescapeDataString(payload);
        }

        var full = System.IO.Path.IsPathRooted(text)
            ? text
            : System.IO.Path.GetFullPath(text);
        if (!System.IO.File.Exists(full))
        {
            throw new System.IO.FileNotFoundException("SVG 文件不存在", full);
        }
        return System.IO.File.ReadAllText(full, Encoding.UTF8);
    }

    private static Rect ParseViewBox(string xml)
    {
        try
        {
            var root = XDocument.Parse(xml).Root;
            var viewBox = root?.Attribute("viewBox")?.Value;
            if (string.IsNullOrWhiteSpace(viewBox))
            {
                return Rect.Empty;
            }
            var parts = viewBox.Split(new[] { ',', ' ', '\t', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 4
                && double.TryParse(parts[0], out var x)
                && double.TryParse(parts[1], out var y)
                && double.TryParse(parts[2], out var w)
                && double.TryParse(parts[3], out var h)
                && w > 0 && h > 0)
            {
                return new Rect(x, y, w, h);
            }
        }
        catch
        {
            // 文档本身能否被 Win2D 解析由 LoadFromXml 决定；viewBox 只影响缩放。
        }
        return Rect.Empty;
    }

    private static void OnDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        if (!Store.TryGetValue(sender, out var holder))
        {
            return;
        }

        // CanvasControl 在属性设置阶段还没有 CanvasDevice；必须等 Draw 回调里
        // 从 DrawingSession 拿资源创建器，再构造 CanvasSvgDocument。
        if (holder.PendingXml is { } pending && holder.Document is null)
        {
            holder.PendingXml = null;
            try
            {
                holder.Document = CanvasSvgDocument.LoadFromXml(args.DrawingSession, pending);
                holder.ViewBox = ParseViewBox(pending);
                holder.Error = null;
            }
            catch (Exception ex)
            {
                holder.Error = ex.Message;
                if (holder.FailedXml != pending)
                {
                    holder.FailedXml = pending;
                    holder.Warn?.Invoke($"SVG 解析失败: {ex.Message}");
                }
            }
        }

        if (holder.Document is not { } document)
        {
            return;
        }

        var target = new Rect(0, 0, sender.Size.Width, sender.Size.Height);
        if (holder.PreserveAspectRatio
            && holder.ViewBox is { IsEmpty: false } viewBox
            && target.Width > 0 && target.Height > 0)
        {
            var scale = Math.Min(target.Width / viewBox.Width, target.Height / viewBox.Height);
            var width = viewBox.Width * scale;
            var height = viewBox.Height * scale;
            target = new Rect(
                (target.Width - width) / 2,
                (target.Height - height) / 2,
                width,
                height);
        }

        args.DrawingSession.DrawSvg(
            document,
            new Size(target.Width, target.Height),
            (float)target.X,
            (float)target.Y);
    }
}
