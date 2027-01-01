using System.Text.Json.Nodes;
using UniieWinUI3.Host;
using UniieWinUI3.Host.Protocol;

namespace UniieWinUI3.Host.Rendering;

internal static class TemplateRegistry
{
    private static readonly Dictionary<string, List<NodeSpec>> Templates =
        new(StringComparer.Ordinal);

    public static void Define(string name, List<NodeSpec> nodes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Templates[name] = nodes;
    }

    public static bool TryGet(string name, out List<NodeSpec> nodes) =>
        Templates.TryGetValue(name, out nodes!);

    public static bool Remove(string name) => Templates.Remove(name);

    public static IReadOnlyCollection<string> Names => Templates.Keys;

    public static List<NodeSpec> Expand(
        string name,
        Dictionary<string, string> idMap,
        Dictionary<string, JsonObject>? propsOverride)
    {
        if (!Templates.TryGetValue(name, out var template))
        {
            throw new KeyNotFoundException(L.Fmt("模板 \"{0}\" 未定义", name));
        }

        foreach (var spec in template)
        {
            if (!idMap.ContainsKey(spec.Id))
            {
                throw new ArgumentException(L.Fmt("模板 \"{0}\" 的节点 {1} 缺少 id 映射", name, spec.Id));
            }
        }

        var result = new List<NodeSpec>(template.Count);
        foreach (var spec in template)
        {
            var props = (JsonObject)spec.Props.DeepClone();
            if (propsOverride is not null && propsOverride.TryGetValue(spec.Id, out var over))
            {
                foreach (var pair in over)
                {
                    props[pair.Key] = pair.Value?.DeepClone();
                }
            }

            List<string>? children = null;
            if (spec.Children is not null)
            {
                children = new List<string>(spec.Children.Count);
                foreach (var localId in spec.Children)
                {
                    children.Add(idMap.TryGetValue(localId, out var real)
                        ? real
                        : throw new ArgumentException(
                            L.Fmt("模板 \"{0}\" 的 {1} 引用了未映射的子节点 {2}", name, spec.Id, localId)));
                }
            }

            Dictionary<string, string>? events = null;
            if (spec.Events is not null)
            {
                events = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (eventName, handlerId) in spec.Events)
                {
                    events[eventName] = idMap.TryGetValue(handlerId, out var realHandler)
                        ? realHandler
                        : handlerId;
                }
            }

            result.Add(new NodeSpec
            {
                Id = idMap[spec.Id],
                Type = spec.Type,
                Props = props,
                Children = children,
                Events = events,
            });
        }

        return result;
    }
}
