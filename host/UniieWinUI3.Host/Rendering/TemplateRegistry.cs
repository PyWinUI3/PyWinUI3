using System.Text.Json.Nodes;
using UniieWinUI3.Host.Protocol;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 控件模板注册表：名字 → 一组带局部 id 的节点声明。
///
/// 模板由 Python 用 templateDefine 下发，宿主只保存，不做属性解析；真正展开在
/// FormRenderer.InstantiateTemplate：按 idMap 把局部 id 换成真实 id、套用属性覆盖、
/// 走和 render/insert 一样的建节点→应用属性→组装父子→挂事件管线。
///
/// 同名模板重复定义以最后一次为准，方便运行期替换整套 UI 片段。
/// </summary>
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

    /// <summary>
    /// 按 idMap 深拷贝一份模板节点，局部 id 换成真实 id，children/events 的引用同步重映射，
    /// props 按 override 合并（override 优先）。返回的节点可以直接交给渲染管线。
    /// </summary>
    public static List<NodeSpec> Expand(
        string name,
        Dictionary<string, string> idMap,
        Dictionary<string, JsonObject>? propsOverride)
    {
        if (!Templates.TryGetValue(name, out var template))
        {
            throw new KeyNotFoundException($"模板 \"{name}\" 未定义");
        }

        // 先校验映射完整：模板里出现的每个局部 id 都必须有真实 id
        foreach (var spec in template)
        {
            if (!idMap.ContainsKey(spec.Id))
            {
                throw new ArgumentException($"模板 \"{name}\" 的节点 {spec.Id} 缺少 id 映射");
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
                            $"模板 \"{name}\" 的 {spec.Id} 引用了未映射的子节点 {localId}"));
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
                        : handlerId; // handler id 是 Python 早已注册的，不需要重映射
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
