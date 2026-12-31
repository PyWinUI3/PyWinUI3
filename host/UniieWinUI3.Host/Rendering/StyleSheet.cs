using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 样式匹配所需的最小节点快照。样式引擎只认协议层信息，不直接碰 XAML 控件，
/// 这样解析器可以在 UI 线程之外单测，也不会把 WinUI 类型泄漏进协议层。
/// </summary>
internal sealed record StyleNodeInfo(
    string Id,
    string Type,
    string ElementType,
    JsonObject Props,
    IReadOnlySet<string> States);

internal sealed record StyleParseIssue(int Line, string Message);

internal enum StyleCombinator
{
    Descendant,
    Child,
}

internal sealed class StyleSelectorPart
{
    public string? Type { get; set; }
    public string? Id { get; set; }
    public List<string> Classes { get; } = new();
    public List<StyleAttributeSelector> Attributes { get; } = new();

    public int Specificity
    {
        get
        {
            var score = Type is null ? 0 : 1;
            if (Id is not null) score += 100;
            score += Classes.Count * 10;
            score += Attributes.Count * 10;
            foreach (var pseudo in PseudoList)
            {
                // ::before / ::after 这类伪元素按 CSS/QSS 惯例按类型计权。
                if (pseudo.IsElement) score += 1;
                else score += 10;
            }
            return score;
        }
    }

    public bool IsUniversal => Type is null && Id is null && Classes.Count == 0
        && Attributes.Count == 0 && PseudoList.Count == 0;

    internal readonly List<StylePseudoEntry> PseudoList = new();
}

internal sealed class StylePseudoEntry
{
    public required string Name { get; init; }
    public string? Argument { get; init; }
    public bool IsElement { get; init; }
    public StyleCompoundSelector? NotSelector { get; init; }
}

internal sealed class StyleCompoundSelector
{
    public List<StyleSelectorPart> Parts { get; } = new();
}

internal sealed class StyleSelector
{
    public required List<StyleSelectorPart> Parts { get; init; }
    public required List<bool> ChildCombinators { get; init; }
    public required int Specificity { get; init; }
    public required int Order { get; init; }
}

internal sealed class StyleDeclaration
{
    public required string Name { get; init; }
    public required JsonNode? Value { get; init; }
    public required bool Important { get; init; }
    public int OrderOrder { get; init; }
}

internal sealed class StyleRule
{
    public required List<StyleSelector> Selectors { get; init; }
    public required List<StyleDeclaration> Declarations { get; init; }
}

/// <summary>
/// C# 端 QSS 样式引擎。Python 只负责把原始样式表文本送过来，
/// 选择器、层叠、伪状态、值转换全部在这里完成。
/// </summary>
internal sealed class StyleEngine
{
    private readonly List<StyleRule> _rules = new();
    private readonly List<StyleParseIssue> _issues = new();
    private int _revision;

    public int Revision => _revision;
    public IReadOnlyList<StyleParseIssue> Issues => _issues;

    public void SetStyleSheet(string? text)
    {
        _rules.Clear();
        _issues.Clear();
        _revision++;

        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var cleaned = StripComments(text);
        var order = 0;
        var position = 0;

        while (position < cleaned.Length)
        {
            var brace = IndexOfOutsideQuotes(cleaned, '{', position);
            if (brace < 0)
            {
                if (!string.IsNullOrWhiteSpace(cleaned[position..]))
                {
                    AddIssue(cleaned, position, "样式表缺少 '{'，后面的内容已忽略");
                }
                break;
            }

            var close = FindMatchingBrace(cleaned, brace);
            if (close < 0)
            {
                AddIssue(cleaned, brace, "声明块缺少 '}'");
                break;
            }

            var selectorText = cleaned[position..brace].Trim();
            var body = cleaned[(brace + 1)..close];
            position = close + 1;

            if (selectorText.Length == 0)
            {
                continue;
            }

            var selectors = ParseSelectorGroup(selectorText, out var selectorIssues);
            foreach (var issue in selectorIssues)
            {
                AddIssue(cleaned, position, issue);
            }

            var declarations = ParseDeclarations(body, order, out var declarationIssues);
            foreach (var issue in declarationIssues)
            {
                AddIssue(cleaned, position, issue);
            }

            if (selectors.Count > 0 && declarations.Count > 0)
            {
                _rules.Add(new StyleRule
                {
                    Selectors = selectors,
                    Declarations = declarations,
                });
                order++;
            }
        }
    }

    /// <summary>
    /// 计算某个节点最终生效的样式属性（不含 Python 显式属性）。
    /// </summary>
    public JsonObject Compute(StyleNodeInfo node, IReadOnlyList<StyleNodeInfo> ancestors)
    {
        var chain = new List<StyleNodeInfo>(ancestors.Count + 1);
        chain.AddRange(ancestors);
        chain.Add(node);

        var winners = new Dictionary<string, (int Important, int Specificity, int Order, JsonNode? Value)>(
            StringComparer.Ordinal);

        foreach (var rule in _rules)
        {
            foreach (var selector in rule.Selectors)
            {
                if (!Matches(selector, chain))
                {
                    continue;
                }

                foreach (var declaration in rule.Declarations)
                {
                    var important = declaration.Important ? 1 : 0;
                    var specificity = selector.Specificity;
                    var order = declaration.OrderOrder;
                    if (!winners.TryGetValue(declaration.Name, out var current))
                    {
                        winners[declaration.Name] = (important, specificity, order, declaration.Value);
                        continue;
                    }

                    if (important > current.Important
                        || (important == current.Important && specificity > current.Specificity)
                        || (important == current.Important && specificity == current.Specificity && order > current.Order))
                    {
                        winners[declaration.Name] = (important, specificity, order, declaration.Value);
                    }
                }
            }
        }

        var result = new JsonObject();
        foreach (var pair in winners)
        {
            result[pair.Key] = pair.Value.Value?.DeepClone();
        }

        // QSS 的字体/文字颜色继承。这些属性没被节点自己命中时才从最近的祖先拿。
        for (var i = chain.Count - 2; i >= 0; i--)
        {
            var inheritedAncestor = ComputeOwn(chain[i]);
            foreach (var key in InheritedProperties)
            {
                if (result.ContainsKey(key))
                {
                    continue;
                }
                if (inheritedAncestor.TryGetPropertyValue(key, out var value) && value is not null)
                {
                    result[key] = value.DeepClone();
                }
            }
            if (InheritedProperties.All(result.ContainsKey))
            {
                break;
            }
        }

        return result;
    }

    private JsonObject ComputeOwn(StyleNodeInfo node)
    {
        var winners = new Dictionary<string, (int Important, int Specificity, int Order, JsonNode? Value)>(
            StringComparer.Ordinal);

        foreach (var rule in _rules)
        {
            foreach (var selector in rule.Selectors)
            {
                if (selector.Parts.Count != 1 || !MatchesPart(selector.Parts[0], node))
                {
                    continue;
                }

                foreach (var declaration in rule.Declarations)
                {
                    var important = declaration.Important ? 1 : 0;
                    var specificity = selector.Specificity;
                    var order = declaration.OrderOrder;
                    if (!winners.TryGetValue(declaration.Name, out var current))
                    {
                        winners[declaration.Name] = (important, specificity, order, declaration.Value);
                        continue;
                    }
                    if (important > current.Important
                        || (important == current.Important && specificity > current.Specificity)
                        || (important == current.Important && specificity == current.Specificity && order > current.Order))
                    {
                        winners[declaration.Name] = (important, specificity, order, declaration.Value);
                    }
                }
            }
        }

        var result = new JsonObject();
        foreach (var pair in winners)
        {
            result[pair.Key] = pair.Value.Value?.DeepClone();
        }
        return result;
    }

    private static readonly string[] InheritedProperties =
    {
        "foreground", "fontFamily", "fontSize", "weight", "italic", "textAlign",
    };

    private static bool Matches(StyleSelector selector, IReadOnlyList<StyleNodeInfo> chain)
    {
        if (chain.Count == 0 || selector.Parts.Count == 0)
        {
            return false;
        }

        var partIndex = selector.Parts.Count - 1;
        var nodeIndex = chain.Count - 1;
        if (!MatchesPart(selector.Parts[partIndex], chain[nodeIndex]))
        {
            return false;
        }

        while (partIndex > 0)
        {
            var childOnly = selector.ChildCombinators[partIndex - 1];
            var found = false;
            for (var i = nodeIndex - 1; i >= 0; i--)
            {
                if (MatchesPart(selector.Parts[partIndex - 1], chain[i]))
                {
                    partIndex--;
                    nodeIndex = i;
                    found = true;
                    break;
                }
                if (childOnly)
                {
                    break;
                }
            }
            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesPart(StyleSelectorPart part, StyleNodeInfo node)
    {
        if (part.Type is not null)
        {
            var expected = NormalizeType(part.Type);
            if (!string.Equals(expected, NormalizeType(node.Type), StringComparison.OrdinalIgnoreCase)
                && !string.Equals(expected, NormalizeType(node.ElementType), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (part.Id is not null)
        {
            var id = GetId(node);
            if (id is null || !string.Equals(id, part.Id, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        var classes = GetClasses(node);
        foreach (var cls in part.Classes)
        {
            if (!classes.Contains(cls, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        foreach (var attribute in part.Attributes)
        {
            if (!attribute.Matches(node.Props))
            {
                return false;
            }
        }

        foreach (var pseudo in part.PseudoList)
        {
            if (pseudo.IsElement)
            {
                // 伪元素映射到 UniieWinUI3 自己绘制的子部分。当前统一落在宿主节点上，
                // 只有 ::text / ::item / ::window 这类整体样式会命中。
                if (pseudo.Name is not ("text" or "item" or "window" or "icon" or "button"))
                {
                    return false;
                }
                continue;
            }

            if (pseudo.NotSelector is not null)
            {
                if (pseudo.NotSelector.Parts.Count == 1
                    && MatchesPart(pseudo.NotSelector.Parts[0], node))
                {
                    return false;
                }
                continue;
            }

            if (pseudo.Argument is not null)
            {
                if (pseudo.Name is "nth-child" or "nth-last-child")
                {
                    var prefix = pseudo.Name == "nth-child"
                        ? "nth-child-index:"
                        : "nth-last-child-index:";
                    var indexState = node.States.FirstOrDefault(s => s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                    if (indexState is null
                        || !int.TryParse(indexState[prefix.Length..], out var index)
                        || !MatchesNth(pseudo.Argument, index))
                    {
                        return false;
                    }
                }
                else if (!node.States.Contains(pseudo.Name + "(" + pseudo.Argument + ")"))
                {
                    return false;
                }
            }
            else if (!node.States.Contains(pseudo.Name))
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesNth(string expression, int index)
    {
        var text = expression.Trim().ToLowerInvariant().Replace(" ", string.Empty);
        if (text == "odd") return index % 2 == 1;
        if (text == "even") return index % 2 == 0;
        if (int.TryParse(text, out var exact)) return index == exact;

        // CSS nth 公式 an+b。a 可以省略（n、n+2），b 可以为负。
        var nIndex = text.IndexOf('n');
        if (nIndex < 0) return false;
        var aText = text[..nIndex];
        var bText = text[(nIndex + 1)..];
        var a = aText.Length == 0 || aText == "+"
            ? 1
            : aText == "-"
                ? -1
                : int.TryParse(aText, out var parsedA) ? parsedA : 0;
        var b = bText.Length == 0 ? 0 : int.TryParse(bText, out var parsedB) ? parsedB : 0;
        if (a == 0) return index == b;
        var delta = index - b;
        return a != 0 && delta % a == 0 && delta / a >= 0;
    }

    private static string? GetId(StyleNodeInfo node)
    {
        if (TryPropString(node.Props, "name", out var name) && !string.IsNullOrEmpty(name))
        {
            return name;
        }
        if (TryPropString(node.Props, "id", out var id) && !string.IsNullOrEmpty(id))
        {
            return id;
        }
        return node.Id;
    }

    private static HashSet<string> GetClasses(StyleNodeInfo node)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in new[] { "class", "classes", "className", "styleClass" })
        {
            if (!node.Props.TryGetPropertyValue(key, out var value) || value is null)
            {
                continue;
            }
            switch (value)
            {
                case JsonValue scalar when scalar.TryGetValue<string>(out var text):
                    foreach (var item in text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        set.Add(item);
                    break;
                case JsonArray array:
                    foreach (var item in array)
                    {
                        if (item is JsonValue itemValue && itemValue.TryGetValue<string>(out var itemText))
                            set.Add(itemText);
                    }
                    break;
            }
        }
        return set;
    }

    private static bool TryPropString(JsonObject props, string key, out string? value)
    {
        value = null;
        if (!props.TryGetPropertyValue(key, out var node) || node is not JsonValue jsonValue)
        {
            return false;
        }
        return jsonValue.TryGetValue<string>(out value);
    }

    internal static string NormalizeType(string type)
    {
        var value = type.Trim().Replace("_", "");
        if (value.StartsWith("Q", StringComparison.Ordinal) && value.Length > 1)
        {
            value = value[1..];
        }
        return value.ToLowerInvariant() switch
        {
            "pushbutton" or "toolbutton" => "button",
            "label" or "textlabel" => "label",
            "lineedit" => "entry",
            "checkbox" => "checkbox",
            "radiobutton" => "radio",
            "scrollarea" => "scroll",
            "slider" => "slider",
            "combobox" => "combobox",
            "listwidget" or "listview" => "listbox",
            "frame" or "widget" or "groupbox" => "grid",
            _ => value.ToLowerInvariant(),
        };
    }

    internal static string ToCamel(string name)
    {
        var cleaned = name.Trim();
        if (cleaned.StartsWith("qproperty-", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned["qproperty-".Length..];
        }
        cleaned = cleaned.Replace("-", "_");
        var parts = cleaned.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return string.Empty;
        }
        var sb = new StringBuilder(parts[0]);
        for (var i = 1; i < parts.Length; i++)
        {
            if (parts[i].Length > 0)
            {
                sb.Append(char.ToUpperInvariant(parts[i][0]));
                sb.Append(parts[i], 1, parts[i].Length - 1);
            }
        }
        return sb.ToString();
    }

    private List<StyleSelector> ParseSelectorGroup(string text, out List<string> issues)
    {
        issues = new List<string>();
        var selectors = new List<StyleSelector>();
        var order = 0;
        foreach (var raw in SplitTopLevel(text, ','))
        {
            var selector = ParseSelector(raw.Trim(), order, issues);
            if (selector is not null)
            {
                selectors.Add(selector);
                order++;
            }
        }
        return selectors;
    }

    private static StyleSelector? ParseSelector(string text, int order, List<string> issues)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = new List<StyleSelectorPart>();
        var combinators = new List<bool>();
        var index = 0;
        var expectingPart = true;

        while (index < text.Length)
        {
            var c = text[index];
            if (char.IsWhiteSpace(c))
            {
                index++;
                continue;
            }

            if (c == '>')
            {
                if (parts.Count == 0)
                {
                    issues.Add("选择器以 '>' 开头");
                    return null;
                }
                combinators.Add(true);
                expectingPart = true;
                index++;
                continue;
            }

            if (!expectingPart)
            {
                combinators.Add(false);
                expectingPart = true;
            }

            var part = new StyleSelectorPart();
            if (!ParseCompound(text, ref index, part, issues))
            {
                return null;
            }
            parts.Add(part);
            expectingPart = false;
        }

        if (parts.Count == 0 || parts[^1].IsUniversal && parts.Count > 1)
        {
            return null;
        }

        var specificity = 0;
        foreach (var part in parts)
        {
            specificity += part.Specificity;
        }

        return new StyleSelector
        {
            Parts = parts,
            ChildCombinators = combinators,
            Specificity = specificity,
            Order = order,
        };
    }

    private static bool ParseCompound(string text, ref int index, StyleSelectorPart part, List<string> issues)
    {
        var sawAnything = false;
        while (index < text.Length)
        {
            var c = text[index];
            if (char.IsWhiteSpace(c) || c == '>' || c == ',')
            {
                break;
            }

            if (c == '*')
            {
                index++;
                sawAnything = true;
                continue;
            }

            if (c == '#')
            {
                index++;
                part.Id = ReadIdentifier(text, ref index);
                if (string.IsNullOrEmpty(part.Id))
                {
                    issues.Add("'#' 后面缺少 id");
                    return false;
                }
                sawAnything = true;
                continue;
            }

            if (c == '.')
            {
                index++;
                var cls = ReadIdentifier(text, ref index);
                if (string.IsNullOrEmpty(cls))
                {
                    issues.Add("'.' 后面缺少 class");
                    return false;
                }
                part.Classes.Add(cls);
                sawAnything = true;
                continue;
            }

            if (c == '[')
            {
                index++;
                var attribute = ReadUntilOutsideQuotes(text, ref index, ']');
                if (attribute is null)
                {
                    issues.Add("属性选择器缺少 ']'");
                    return false;
                }
                var parsed = ParseAttribute(attribute);
                if (parsed is null)
                {
                    issues.Add($"无法解析属性选择器 [{attribute}]");
                    return false;
                }
                part.Attributes.Add(parsed);
                sawAnything = true;
                continue;
            }

            if (c == ':')
            {
                var isElement = index + 1 < text.Length && text[index + 1] == ':';
                index += isElement ? 2 : 1;
                var name = ReadIdentifier(text, ref index);
                if (string.IsNullOrEmpty(name))
                {
                    issues.Add("伪选择器缺少名称");
                    return false;
                }

                string? argument = null;
                if (index < text.Length && text[index] == '(')
                {
                    argument = ReadParenthesized(text, ref index);
                    if (argument is null)
                    {
                        issues.Add($"伪选择器 :{name} 缺少 ')'");
                        return false;
                    }
                }

                StyleCompoundSelector? notSelector = null;
                if (!isElement && string.Equals(name, "not", StringComparison.OrdinalIgnoreCase)
                    && argument is not null)
                {
                    var notIssues = new List<string>();
                    notSelector = new StyleCompoundSelector();
                    var first = ParseSelector(argument, 0, notIssues);
                    if (first is not null)
                    {
                        notSelector.Parts.AddRange(first.Parts);
                    }
                }

                part.PseudoList.Add(new StylePseudoEntry
                {
                    Name = name.ToLowerInvariant(),
                    Argument = argument?.Trim(),
                    IsElement = isElement,
                    NotSelector = notSelector,
                });
                sawAnything = true;
                continue;
            }

            var type = ReadIdentifier(text, ref index);
            if (type.Length == 0)
            {
                issues.Add($"选择器里有无法识别的字符 '{c}'");
                return false;
            }
            if (part.Type is not null)
            {
                issues.Add("一个复合选择器只能有一个类型名");
                return false;
            }
            part.Type = type;
            sawAnything = true;
        }

        return sawAnything;
    }

    private static StyleAttributeSelector? ParseAttribute(string text)
    {
        foreach (var op in new[] { "~=", "^=", "$=", "*=", "=", "" })
        {
            var position = op.Length == 0 ? text.Length : text.IndexOf(op, StringComparison.Ordinal);
            if (position < 0)
            {
                continue;
            }
            var name = text[..position].Trim();
            if (name.Length == 0)
            {
                return null;
            }
            var value = op.Length == 0
                ? string.Empty
                : TrimQuotes(text[(position + op.Length)..].Trim());
            return new StyleAttributeSelector(name, op, value);
        }
        return null;
    }

    private static List<StyleDeclaration> ParseDeclarations(
        string body,
        int ruleOrder,
        out List<string> issues)
    {
        issues = new List<string>();
        var declarations = new List<StyleDeclaration>();
        var order = 0;
        foreach (var raw in SplitSemicolons(body))
        {
            var text = raw.Trim();
            if (text.Length == 0)
            {
                continue;
            }
            var colon = IndexOfOutsideQuotes(text, ':', 0);
            if (colon < 0)
            {
                issues.Add($"声明 '{text}' 缺少 ':'");
                continue;
            }

            var property = text[..colon].Trim().ToLowerInvariant();
            var valueText = text[(colon + 1)..].Trim();
            var important = false;
            var marker = valueText.LastIndexOf("!important", StringComparison.OrdinalIgnoreCase);
            if (marker >= 0)
            {
                important = true;
                valueText = valueText[..marker].Trim();
            }
            if (valueText.Length == 0)
            {
                continue;
            }

            var converted = ConvertDeclaration(property, valueText, important, ruleOrder * 1000 + order, issues);
            declarations.AddRange(converted);
            order++;
        }
        return declarations;
    }

    private static List<StyleDeclaration> ConvertDeclaration(
        string property,
        string rawValue,
        bool important,
        int order,
        List<string> issues)
    {
        var result = new List<StyleDeclaration>();
        var value = rawValue.Trim();

        void Add(string name, JsonNode? node) =>
            result.Add(new StyleDeclaration
            {
                Name = name,
                Value = node,
                Important = important,
                OrderOrder = order,
            });

        switch (property)
        {
            case "color":
            case "foreground":
                Add("foreground", ParseColor(value));
                break;
            case "background":
            case "background-color":
                if (value.StartsWith("linear-gradient", StringComparison.OrdinalIgnoreCase)
                    || value.StartsWith("radial-gradient", StringComparison.OrdinalIgnoreCase)
                    || value.StartsWith("qlineargradient", StringComparison.OrdinalIgnoreCase))
                {
                    Add("background", ParseGradient(value, issues));
                }
                else
                {
                    Add("background", ParseColor(TakeColorToken(value)));
                }
                break;
            case "border-color":
                Add("borderColor", ParseColor(TakeColorToken(value)));
                break;
            case "border-width":
                Add("borderWidth", ParseLength(TakeLengthToken(value)));
                break;
            case "border":
                ParseBorder(value, Add);
                break;
            case "border-radius":
                Add("cornerRadius", ParseLengthList(value));
                break;
            case "font-size":
                Add("fontSize", ParseLength(TakeFontSizeToken(value)));
                break;
            case "font-family":
                Add("fontFamily", JsonValue.Create(TrimQuotes(TakeFontFamily(value))));
                break;
            case "font-weight":
                Add("weight", JsonValue.Create(NormalizeFontWeight(value)));
                break;
            case "font-style":
                Add("italic", JsonValue.Create(value.Contains("italic", StringComparison.OrdinalIgnoreCase)));
                break;
            case "font":
                ParseFont(value, Add);
                break;
            case "text-align":
                Add("textAlign", JsonValue.Create(NormalizeTextAlign(value)));
                break;
            case "margin":
                Add("margin", ParseThickness(value));
                break;
            case "padding":
                Add("padding", ParseThickness(value));
                break;
            case "h-align":
            case "horizontal-alignment":
                Add("hAlign", JsonValue.Create(value));
                break;
            case "v-align":
            case "vertical-alignment":
                Add("vAlign", JsonValue.Create(value));
                break;
            case "spacing":
            case "row-gap":
            case "column-gap":
            case "rowgap":
            case "columngap":
                Add(ToCamel(property), ParseLength(TakeLengthToken(value)));
                break;
            case "opacity":
                Add("opacity", JsonValue.Create(ParseDoubleOrNull(value) ?? 1.0));
                break;
            case "visible":
            case "visibility":
                Add("visible", JsonValue.Create(
                    !value.Equals("hidden", StringComparison.OrdinalIgnoreCase)
                    && !value.Equals("collapse", StringComparison.OrdinalIgnoreCase)));
                break;
            case "width":
            case "height":
            case "min-width":
            case "min-height":
            case "max-width":
            case "max-height":
                Add(ToCamel(property), ParseLength(TakeLengthToken(value)));
                break;
            case "qproperty-width":
            case "qproperty-height":
                Add(ToCamel(property), ParseLength(TakeLengthToken(value)));
                break;
            default:
                if (property.StartsWith("qproperty-", StringComparison.OrdinalIgnoreCase)
                    || property.StartsWith("py-", StringComparison.OrdinalIgnoreCase))
                {
                    var name = ToCamel(property);
                    if (name.StartsWith("py", StringComparison.OrdinalIgnoreCase))
                    {
                        name = char.ToLowerInvariant(name[0]) + name[1..];
                    }
                    Add(name, ParseGenericValue(value));
                }
                else if (property.StartsWith("-qt-", StringComparison.OrdinalIgnoreCase))
                {
                    // Qt 内部属性在 UniieWinUI3 没有对应渲染语义，明确提示而不是假装修了。
                    issues.Add($"样式属性 '{property}' 在 UniieWinUI3 中没有对应实现，已忽略");
                }
                else
                {
                    Add(ToCamel(property), ParseGenericValue(value));
                }
                break;
        }

        return result;
    }

    private static JsonNode? ParseGenericValue(string value)
    {
        var text = value.Trim();
        if (double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            return JsonValue.Create(number);
        }
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase)
            || text.Equals("false", StringComparison.OrdinalIgnoreCase))
        {
            return JsonValue.Create(text.Equals("true", StringComparison.OrdinalIgnoreCase));
        }
        return JsonValue.Create(TrimQuotes(text));
    }

    private static void ParseBorder(string value, Action<string, JsonNode?> add)
    {
        var tokens = SplitCssTokens(value);
        string? color = null;
        double? width = null;
        foreach (var token in tokens)
        {
            if (IsBorderStyle(token))
            {
                continue;
            }
            var length = ParseDoubleOrNull(token);
            if (length is not null)
            {
                width ??= length;
                continue;
            }
            var parsedColor = ParseColor(token);
            if (parsedColor is not null)
            {
                color = token;
            }
        }
        if (width is not null)
        {
            add("borderWidth", JsonValue.Create(width.Value));
        }
        if (color is not null)
        {
            add("borderColor", ParseColor(color));
        }
    }

    private static void ParseFont(string value, Action<string, JsonNode?> add)
    {
        var tokens = SplitCssTokens(value);
        var italic = false;
        string? weight = null;
        string? size = null;
        var family = new List<string>();

        foreach (var token in tokens)
        {
            var lower = token.ToLowerInvariant();
            if (lower == "italic" || lower == "oblique")
            {
                italic = true;
            }
            else if (lower is "normal" or "bold" or "lighter" or "bolder"
                     || int.TryParse(lower, out _))
            {
                weight = NormalizeFontWeight(token);
            }
            else if (ParseDoubleOrNull(token) is not null && !token.Contains("\""))
            {
                size = token;
            }
            else
            {
                family.Add(token);
            }
        }

        if (italic)
        {
            add("italic", JsonValue.Create(true));
        }
        if (weight is not null)
        {
            add("weight", JsonValue.Create(weight));
        }
        if (size is not null)
        {
            add("fontSize", ParseLength(size));
        }
        if (family.Count > 0)
        {
            add("fontFamily", JsonValue.Create(TrimQuotes(string.Join(' ', family))));
        }
    }

    private static JsonNode? ParseGradient(string value, List<string> issues)
    {
        var open = value.IndexOf('(');
        var close = value.LastIndexOf(')');
        if (open < 0 || close <= open)
        {
            return null;
        }
        var inside = value[(open + 1)..close];
        var isRadial = value.StartsWith("radial-gradient", StringComparison.OrdinalIgnoreCase);
        var isQt = value.StartsWith("qlineargradient", StringComparison.OrdinalIgnoreCase);

        var gradient = new JsonObject
        {
            ["gradient"] = isRadial ? "radial" : "linear",
        };

        var stopSource = inside;
        if (isQt)
        {
            var x1 = ReadNamedNumber(inside, "x1") ?? 0;
            var y1 = ReadNamedNumber(inside, "y1") ?? 0;
            var x2 = ReadNamedNumber(inside, "x2") ?? 1;
            var y2 = ReadNamedNumber(inside, "y2") ?? 1;
            gradient["start"] = new JsonArray { x1, y1 };
            gradient["end"] = new JsonArray { x2, y2 };
        }
        else if (!isRadial)
        {
            var firstComma = IndexOfOutsideQuotes(inside, ',', 0);
            var direction = firstComma < 0 ? "180deg" : inside[..firstComma].Trim();
            gradient["angle"] = ParseCssAngle(direction);
            if (firstComma >= 0)
            {
                stopSource = inside[(firstComma + 1)..].Trim();
            }
        }

        var stops = new JsonArray();
        foreach (var stopText in SplitTopLevel(stopSource, ','))
        {
            var stop = ParseGradientStop(stopText);
            if (stop is not null)
            {
                stops.Add(stop);
            }
        }
        if (stops.Count < 2)
        {
            issues.Add($"渐变 '{value}' 至少需要两个颜色停靠点");
            return null;
        }
        gradient["stops"] = stops;
        return gradient;
    }

    private static JsonNode? ParseGradientStop(string text)
    {
        var trimmed = text.Trim();
        double? offset = null;
        var colorText = trimmed;

        var named = ReadNamedNumber(trimmed, "stop");
        if (named is not null)
        {
            offset = named.Value;
            var comma = trimmed.IndexOf(',');
            if (comma >= 0)
            {
                colorText = trimmed[(comma + 1)..].Trim();
            }
        }
        else
        {
            var tokens = SplitCssTokens(trimmed);
            if (tokens.Count >= 2)
            {
                var possible = ParseDoubleOrNull(tokens[0]);
                if (possible is not null)
                {
                    offset = possible / 100.0;
                    colorText = tokens[1];
                }
            }
        }

        var color = ParseColor(colorText);
        if (color is null)
        {
            return null;
        }
        return new JsonObject
        {
            ["offset"] = offset ?? 0.0,
            ["color"] = color,
        };
    }

    private static double ParseCssAngle(string direction)
    {
        var text = direction.Trim().ToLowerInvariant();
        if (text.EndsWith("deg", StringComparison.Ordinal)
            && double.TryParse(text[..^3], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var angle))
        {
            return angle;
        }
        return text switch
        {
            "to top" => 0,
            "to right" => 90,
            "to bottom" => 180,
            "to left" => 270,
            _ => 180,
        };
    }

    private static double? ReadNamedNumber(string text, string name)
    {
        var marker = name + ":";
        var index = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return null;
        }
        index += marker.Length;
        while (index < text.Length && char.IsWhiteSpace(text[index]))
        {
            index++;
        }
        var start = index;
        while (index < text.Length && (char.IsDigit(text[index]) || text[index] is '.' or '-' or '+'))
        {
            index++;
        }
        return ParseDoubleOrNull(text[start..index]);
    }

    private static JsonNode? ParseColor(string value)
    {
        var text = value.Trim();
        if (text.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase))
        {
            var open = text.IndexOf('(');
            var close = text.LastIndexOf(')');
            if (close <= open)
            {
                return null;
            }
            var parts = SplitTopLevel(text[(open + 1)..close], ',');
            if (parts.Count < 3)
            {
                return null;
            }
            var r = ParseChannel(parts[0]);
            var g = ParseChannel(parts[1]);
            var b = ParseChannel(parts[2]);
            var a = parts.Count > 3 ? ParseAlpha(parts[3]) : 1.0;
            if (r is null || g is null || b is null)
            {
                return null;
            }
            return new JsonObject
            {
                ["r"] = r.Value,
                ["g"] = g.Value,
                ["b"] = b.Value,
                ["a"] = (int)Math.Round(Math.Clamp(a, 0, 1) * 255),
            };
        }

        if (text.StartsWith("hsl(", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("hsla(", StringComparison.OrdinalIgnoreCase))
        {
            var open = text.IndexOf('(');
            var close = text.LastIndexOf(')');
            if (close <= open)
            {
                return null;
            }
            var parts = SplitTopLevel(text[(open + 1)..close], ',');
            if (parts.Count < 3)
            {
                return null;
            }
            var h = ParseDoubleOrNull(parts[0]);
            var s = ParsePercent(parts[1]);
            var l = ParsePercent(parts[2]);
            var a = parts.Count > 3 ? ParseAlpha(parts[3]) : 1.0;
            if (h is null || s is null || l is null)
            {
                return null;
            }
            var (r, g, b) = HslToRgb(h.Value, s.Value, l.Value);
            return new JsonObject
            {
                ["r"] = r,
                ["g"] = g,
                ["b"] = b,
                ["a"] = (int)Math.Round(Math.Clamp(a, 0, 1) * 255),
            };
        }

        return JsonValue.Create(TrimQuotes(text));
    }

    private static double? ParseChannel(string text)
    {
        var value = ParseDoubleOrNull(text.Trim());
        if (value is null)
        {
            return null;
        }
        return Math.Round(Math.Clamp(value.Value, 0, 255));
    }

    private static double ParseAlpha(string text)
    {
        var trimmed = text.Trim();
        var value = ParseDoubleOrNull(trimmed);
        if (value is null)
        {
            return 1;
        }
        return trimmed.EndsWith('%') ? value.Value / 100.0 : value.Value;
    }

    private static double? ParsePercent(string text)
    {
        var trimmed = text.Trim();
        var value = ParseDoubleOrNull(trimmed);
        if (value is null)
        {
            return null;
        }
        return trimmed.EndsWith('%') ? value.Value / 100.0 : value.Value;
    }

    private static (int R, int G, int B) HslToRgb(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360 / 360.0;
        if (s <= 0)
        {
            var gray = (int)Math.Round(l * 255);
            return (gray, gray, gray);
        }
        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        static double Hue(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 1.0 / 2) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }
        return (
            (int)Math.Round(Hue(p, q, h + 1.0 / 3) * 255),
            (int)Math.Round(Hue(p, q, h) * 255),
            (int)Math.Round(Hue(p, q, h - 1.0 / 3) * 255));
    }

    private static JsonNode? ParseLength(string value)
    {
        var number = ParseDoubleOrNull(value);
        return number is null ? null : JsonValue.Create(number.Value);
    }

    private static JsonNode? ParseLengthList(string value)
    {
        var tokens = SplitCssTokens(value);
        if (tokens.Count == 0)
        {
            return null;
        }
        if (tokens.Count == 1)
        {
            return ParseLength(tokens[0]);
        }
        var array = new JsonArray();
        foreach (var token in tokens.Take(4))
        {
            array.Add(ParseLength(token));
        }
        return array;
    }

    private static JsonNode? ParseThickness(string value)
    {
        var tokens = SplitCssTokens(value);
        if (tokens.Count == 0)
        {
            return null;
        }
        var values = tokens.Take(4).Select(t => ParseDoubleOrNull(t) ?? 0).ToArray();
        return values.Length switch
        {
            1 => JsonValue.Create(values[0]),
            2 => new JsonArray { values[1], values[0], values[1], values[0] },
            3 => new JsonArray { values[1], values[0], values[2], values[1] },
            _ => new JsonArray { values[3], values[0], values[1], values[2] },
        };
    }

    private static double? ParseDoubleOrNull(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var text = value.Trim();
        var index = 0;
        while (index < text.Length
               && (char.IsDigit(text[index]) || text[index] is '.' or '-' or '+'))
        {
            index++;
        }
        var number = text[..index];
        if (double.TryParse(number, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var result))
        {
            return result;
        }
        return null;
    }

    private static string TakeLengthToken(string value) => SplitCssTokens(value).FirstOrDefault() ?? value;

    private static string TakeColorToken(string value) => SplitCssTokens(value).LastOrDefault() ?? value;

    private static string TakeFontSizeToken(string value) =>
        SplitCssTokens(value).FirstOrDefault(t => ParseDoubleOrNull(t) is not null) ?? value;

    private static string TakeFontFamily(string value)
    {
        var tokens = SplitCssTokens(value);
        var family = tokens.Where(t => ParseDoubleOrNull(t) is null
                                      && !IsBorderStyle(t)
                                      && !IsFontStyleToken(t)).ToList();
        return family.Count > 0 ? string.Join(' ', family) : value;
    }

    private static bool IsFontStyleToken(string token) =>
        token.Equals("italic", StringComparison.OrdinalIgnoreCase)
        || token.Equals("oblique", StringComparison.OrdinalIgnoreCase)
        || token.Equals("normal", StringComparison.OrdinalIgnoreCase)
        || token.Equals("bold", StringComparison.OrdinalIgnoreCase)
        || token.Equals("lighter", StringComparison.OrdinalIgnoreCase)
        || token.Equals("bolder", StringComparison.OrdinalIgnoreCase);

    private static bool IsBorderStyle(string token) =>
        token.Equals("solid", StringComparison.OrdinalIgnoreCase)
        || token.Equals("dashed", StringComparison.OrdinalIgnoreCase)
        || token.Equals("dotted", StringComparison.OrdinalIgnoreCase)
        || token.Equals("double", StringComparison.OrdinalIgnoreCase)
        || token.Equals("none", StringComparison.OrdinalIgnoreCase)
        || token.Equals("hidden", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeFontWeight(string value)
    {
        var text = value.Trim().ToLowerInvariant();
        if (text == "bold" || text == "bolder" || text == "700")
        {
            return "bold";
        }
        if (text == "normal" || text == "400")
        {
            return "normal";
        }
        if (int.TryParse(text, out _))
        {
            return text;
        }
        return text;
    }

    private static string NormalizeTextAlign(string value)
    {
        var text = value.Trim().ToLowerInvariant();
        return text switch
        {
            "left" or "right" or "center" or "justify" => text,
            _ => text,
        };
    }

    private static List<string> SplitCssTokens(string value)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        var quote = '\0';
        var depth = 0;
        foreach (var c in value)
        {
            if (quote != '\0')
            {
                sb.Append(c);
                if (c == quote)
                {
                    quote = '\0';
                }
                continue;
            }
            if (c is '\'' or '"')
            {
                quote = c;
                sb.Append(c);
                continue;
            }
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && depth > 0)
            {
                depth--;
            }
            if (char.IsWhiteSpace(c) && depth == 0)
            {
                if (sb.Length > 0)
                {
                    result.Add(sb.ToString());
                    sb.Clear();
                }
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0)
        {
            result.Add(sb.ToString());
        }
        return result;
    }

    private static List<string> SplitSemicolons(string text) =>
        SplitTopLevel(text, ';');

    private static List<string> SplitTopLevel(string text, char separator)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        var quote = '\0';
        var depth = 0;
        foreach (var c in text)
        {
            if (quote != '\0')
            {
                sb.Append(c);
                if (c == quote)
                {
                    quote = '\0';
                }
                continue;
            }
            if (c is '\'' or '"')
            {
                quote = c;
                sb.Append(c);
                continue;
            }
            if (c is '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth = Math.Max(0, depth - 1);
            }
            if (c == separator && depth == 0)
            {
                result.Add(sb.ToString());
                sb.Clear();
                continue;
            }
            sb.Append(c);
        }
        result.Add(sb.ToString());
        return result;
    }

    private static int IndexOfOutsideQuotes(string text, char target, int start)
    {
        var quote = '\0';
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                continue;
            }
            if (c is '\'' or '"')
            {
                quote = c;
                continue;
            }
            if (c is '(' or '[')
            {
                depth++;
                continue;
            }
            if (c is ')' or ']')
            {
                depth = Math.Max(0, depth - 1);
                continue;
            }
            if (c == target && depth == 0)
            {
                return i;
            }
        }
        return -1;
    }

    private static int FindMatchingBrace(string text, int open)
    {
        var depth = 0;
        var quote = '\0';
        for (var i = open; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                continue;
            }
            if (c is '\'' or '"')
            {
                quote = c;
                continue;
            }
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0) return i;
        }
        return -1;
    }

    private static string ReadIdentifier(string text, ref int index)
    {
        var start = index;
        while (index < text.Length)
        {
            var c = text[index];
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
            {
                index++;
                continue;
            }
            break;
        }
        return text[start..index];
    }

    private static string? ReadUntilOutsideQuotes(string text, ref int index, char closing)
    {
        var start = index;
        var quote = '\0';
        while (index < text.Length)
        {
            var c = text[index];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                index++;
                continue;
            }
            if (c is '\'' or '"')
            {
                quote = c;
                index++;
                continue;
            }
            if (c == closing)
            {
                var result = text[start..index];
                index++;
                return result;
            }
            index++;
        }
        return null;
    }

    private static string? ReadParenthesized(string text, ref int index)
    {
        var start = ++index;
        var depth = 1;
        var quote = '\0';
        while (index < text.Length)
        {
            var c = text[index];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                index++;
                continue;
            }
            if (c is '\'' or '"')
            {
                quote = c;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                {
                    var result = text[start..index];
                    index++;
                    return result;
                }
            }
            index++;
        }
        return null;
    }

    private static string TrimQuotes(string text)
    {
        var value = text.Trim();
        if (value.Length >= 2
            && ((value[0] == '"' && value[^1] == '"')
                || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }
        return value;
    }

    private static string StripComments(string text)
    {
        var sb = new StringBuilder(text.Length);
        var quote = '\0';
        for (var i = 0; i < text.Length; i++)
        {
            if (quote != '\0')
            {
                sb.Append(text[i]);
                if (text[i] == quote)
                {
                    quote = '\0';
                }
                continue;
            }
            if (text[i] is '\'' or '"')
            {
                quote = text[i];
                sb.Append(text[i]);
                continue;
            }
            if (text[i] == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/'))
                {
                    if (text[i] == '\n')
                    {
                        sb.Append('\n');
                    }
                    i++;
                }
                i++;
                continue;
            }
            sb.Append(text[i]);
        }
        return sb.ToString();
    }

    private void AddIssue(string text, int position, string message)
    {
        var line = 1;
        for (var i = 0; i < position && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
            }
        }
        _issues.Add(new StyleParseIssue(line, message));
    }
}

internal sealed class StyleAttributeSelector
{
    public string Name { get; }
    public string Operator { get; }
    public string Value { get; }

    public StyleAttributeSelector(string name, string op, string value)
    {
        Name = name;
        Operator = op;
        Value = value;
    }

    public bool Matches(JsonObject props)
    {
        if (!TryGetProp(props, Name, out var raw))
        {
            return Operator == "=" && string.IsNullOrEmpty(Value);
        }

        var actual = Stringify(raw) ?? string.Empty;
        return Operator switch
        {
            "=" => string.Equals(actual, Value, StringComparison.OrdinalIgnoreCase),
            "~=" => actual.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains(Value, StringComparer.OrdinalIgnoreCase),
            "^=" => actual.StartsWith(Value, StringComparison.OrdinalIgnoreCase),
            "$=" => actual.EndsWith(Value, StringComparison.OrdinalIgnoreCase),
            "*=" => actual.Contains(Value, StringComparison.OrdinalIgnoreCase),
            "|=" => actual.Equals(Value, StringComparison.OrdinalIgnoreCase)
                || actual.StartsWith(Value + "-", StringComparison.OrdinalIgnoreCase),
            _ => true,
        };
    }

    private static string? Stringify(JsonNode? node) => node switch
    {
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        JsonValue value => value.ToJsonString(),
        _ => null,
    };

    private static bool TryGetProp(JsonObject props, string name, out JsonNode? value)
    {
        if (props.TryGetPropertyValue(name, out value) && value is not null)
        {
            return true;
        }
        var camel = StyleEngine.ToCamel(name);
        if (!string.Equals(camel, name, StringComparison.Ordinal)
            && props.TryGetPropertyValue(camel, out value)
            && value is not null)
        {
            return true;
        }
        value = null;
        return false;
    }
}
