using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace UniieWinUI3.Host.Rendering;

/// <summary>
/// 自绘表格控件：真正的单元格网格（横竖线）+ 列头（排序/拖拽调宽/漏斗过滤）
/// + 行选择复选框 + 自绘过滤菜单。不依赖第三方 NuGet。
///
/// 表头和数据行用同一批 ColumnWidth 源绑定列宽，拖拽时一起变。
/// 每个单元格是一个 Border（右边框=竖线、下边框=横线），拼出完整网格。
/// 拖拽手柄叠在表头单元格右缘，不占独立列，保证网格连续。
/// </summary>
internal sealed class CustomTableView : UserControl
{
    internal sealed class ColumnWidth : DependencyObject
    {
        public static readonly DependencyProperty ValueProperty =
            DependencyProperty.Register(nameof(Value), typeof(GridLength), typeof(ColumnWidth),
                new PropertyMetadata(new GridLength(120)));

        public GridLength Value
        {
            get => (GridLength)GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }
    }

    internal sealed class Column
    {
        public string Header { get; init; } = "";
        public string Key { get; init; } = "";
        public ColumnWidth Width { get; } = new();
    }

    private const double HandleWidth = 6;

    /// <summary>行高固定才能按滚动位置算虚拟窗口，不猜高度。</summary>
    private const double RowHeight = 36;

    /// <summary>上下各多实体化几行，滚动时不会出现空白。</summary>
    private const int OverscanRows = 8;

    private static readonly Thickness CellBorder = new(0, 0, 1, 1); // 右 + 下 = 网格线

    private readonly Border _frame = new();
    private readonly Grid _root = new();
    private readonly Grid _header = new();
    private readonly ScrollViewer _scroller = new();
    private readonly StackPanel _rowHost = new();
    private readonly Border _topSpacer = new();
    private readonly Border _bottomSpacer = new();
    private int _realizedStart = -1;
    private int _realizedEnd = -1;
    private readonly List<Column> _columns = new();
    private readonly List<Dictionary<string, object?>> _allRows = new();
    private readonly Dictionary<string, HashSet<string>?> _filters = new(); // null = 不过滤
    private readonly List<Dictionary<string, object?>> _viewRows = new();
    private readonly HashSet<(Dictionary<string, object?> row, int col)> _selectedCells = new();
    // 框选：(起始行,起始列)；按住鼠标从 A 拖到 B 时选中矩形区域
    private (int row, int col)? _dragAnchor;

    private sealed class CellMark
    {
        public Border Box = null!;
        public Microsoft.UI.Xaml.Shapes.Path Tl = null!;
        public Microsoft.UI.Xaml.Shapes.Path Tr = null!;
        public Microsoft.UI.Xaml.Shapes.Path Br = null!;
        public Microsoft.UI.Xaml.Shapes.Path Bl = null!;
        public int Row;
        public int Col;
    }
    private readonly List<CellMark> _cellOverlays = new();
    private readonly Brush _gridBrush;
    private readonly Brush _accentBrush;
    private string? _sortKey;
    private bool _sortDesc;
    private int _lastTapRow = -1;
    private int _lastTapCol = -1;
    private DateTime _lastTapAt = DateTime.MinValue;

    private readonly Microsoft.UI.Xaml.Media.Animation.Storyboard _fadeStoryboard = new();

    /// <summary>可编辑模式：开启后双击单元格进入透明编辑框。</summary>
    public bool Editable { get; set; }

    /// <summary>单元格编辑提交：(源行号, 列号, 列键, 新值, 旧值)。</summary>
    public event Action<int, int, string, string, string>? CellEdit;

    public CustomTableView()
    {
        _gridBrush = ThemeBrush("DividerStrokeColorDefaultBrush",
            new SolidColorBrush(Microsoft.UI.Colors.Gray));
        _accentBrush = ThemeBrush("AccentFillColorDefaultBrush",
            new SolidColorBrush(Microsoft.UI.Colors.DodgerBlue));

        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _header.Background = ThemeBrush("CardStrokeColorDefaultBrush",
            new SolidColorBrush(Microsoft.UI.Colors.LightGray));
        _header.MinHeight = 38;

        _scroller.Content = _rowHost;
        _scroller.HorizontalScrollMode = ScrollMode.Auto;
        _scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroller.VerticalScrollMode = ScrollMode.Enabled;
        _scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _scroller.ViewChanged += (_, _) => UpdateVirtualRows();

        Grid.SetRow(_header, 0);
        Grid.SetRow(_scroller, 1);
        _root.Children.Add(_header);
        _root.Children.Add(_scroller);

        // 外框：圆角 + 1px 描边 + IsClipEnabled 把内容裁进圆角内，
        // 网格线/背景不会溢出到表格外面。
        _frame.BorderBrush = _gridBrush;
        _frame.BorderThickness = new Thickness(1);
        _frame.CornerRadius = new CornerRadius(8);
        _frame.Padding = new Thickness(0);
        _frame.Child = _root;

        Content = _frame;
        MinHeight = 120;
    }

    private static Brush ThemeBrush(string key, Brush fallback)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var value) == true
            && value is Brush brush)
        {
            return brush;
        }
        return fallback;
    }

    private void BindColumnWidth(ColumnDefinition definition, ColumnWidth source) =>
        BindingOperations.SetBinding(definition, ColumnDefinition.WidthProperty,
            new Binding { Source = source, Path = new PropertyPath(nameof(ColumnWidth.Value)) });

    private void AddColumnDefinitions(Grid grid)
    {
        foreach (var col in _columns)
        {
            var def = new ColumnDefinition();
            BindColumnWidth(def, col.Width);
            grid.ColumnDefinitions.Add(def);
        }
    }

    private Border MakeCell(int column, bool header = false)
    {
        var box = new Border
        {
            BorderBrush = _gridBrush,
            BorderThickness = CellBorder, // 右 + 下：横竖网格线
            // 底色只画在单元格上，表头/数据行各有自己的背景，
            // 数据行下方的空白区不铺底色——背景不会延伸到内容外。
            Background = header
                ? ThemeBrush("CardStrokeColorDefaultBrush", new SolidColorBrush(Microsoft.UI.Colors.LightGray))
                : ThemeBrush("CardBackgroundFillColorDefaultBrush", new SolidColorBrush(Microsoft.UI.Colors.White)),
        };
        Grid.SetColumn(box, column);
        return box;
    }

    /// <summary>列定义：字符串（表头=键）或 {"header","key","width"} 对象。</summary>
    public void SetColumns(JsonArray? array)
    {
        _columns.Clear();
        _header.ColumnDefinitions.Clear();
        _header.Children.Clear();
        _filters.Clear();

        if (array is not null)
        {
            foreach (var node in array)
            {
                string header;
                string key;
                var width = 120.0;
                if (node is JsonObject obj)
                {
                    header = ValueParsers.AsString(obj["header"]) ?? "";
                    key = ValueParsers.AsString(obj["key"]) ?? header;
                    width = ValueParsers.AsDouble(obj["width"]) ?? 120;
                }
                else
                {
                    header = ValueParsers.AsString(node) ?? "";
                    key = header;
                }
                var col = new Column { Header = header, Key = key };
                col.Width.Value = new GridLength(System.Math.Max(40, width));
                _columns.Add(col);
                _filters[key] = null;
            }
        }

        AddColumnDefinitions(_header);

        for (var i = 0; i < _columns.Count; i++)
        {
            var col = _columns[i];

            // 单元格（画网格线）
            var cell = MakeCell(i, header: true);
            var inner = new Grid { Padding = new Thickness(8, 0, HandleWidth, 0) };
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = col.Header,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            };
            Grid.SetColumn(label, 0);

            var filterButton = new Button
            {
                Content = new FontIcon { Glyph = "\uE71C", FontSize = 12 },
                Padding = new Thickness(4),
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            filterButton.Flyout = CustomFilterFlyout.Create(col, this);
            Grid.SetColumn(filterButton, 1);

            inner.Children.Add(label);
            inner.Children.Add(filterButton);
            label.PointerPressed += (_, _) => SortBy(col);
            cell.Child = inner;
            _header.Children.Add(cell);

            // 拖拽手柄叠在同一单元格右缘，不占独立列
            var handle = new Border
            {
                Width = HandleWidth,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            handle.PointerPressed += (_, e) => BeginResize(col, handle, e);
            Grid.SetColumn(handle, i);
            _header.Children.Add(handle);
        }

        ApplyView();
    }

    /// <summary>行数据：数组每项是一个对象 {键: 值}。</summary>
    public void SetRows(JsonArray? array)
    {
        _allRows.Clear();
        if (array is not null)
        {
            foreach (var node in array)
            {
                var row = new Dictionary<string, object?>();
                if (node is JsonObject obj)
                {
                    foreach (var kv in obj)
                    {
                        row[kv.Key] = ValueParsers.AsString(kv.Value);
                    }
                }
                _allRows.Add(row);
            }
        }
        ApplyView();
    }

    internal void ApplyView()
    {
        IEnumerable<Dictionary<string, object?>> rows = _allRows;
        foreach (var (key, allowed) in _filters)
        {
            if (allowed is null) continue;
            rows = rows.Where(row => row.TryGetValue(key, out var value)
                                     && allowed.Contains(value?.ToString() ?? ""));
        }
        if (_sortKey is not null)
        {
            rows = _sortDesc
                ? rows.OrderByDescending(r => CellText(r, _sortKey))
                : rows.OrderBy(r => CellText(r, _sortKey));
        }

        _viewRows.Clear();
        _viewRows.AddRange(rows);
        _cellOverlays.Clear();
        _realizedStart = -1;
        _realizedEnd = -1;
        UpdateVirtualRows(force: true);
        AnimateRowsIn();
    }

    /// <summary>
    /// 行虚拟化：只实体化滚动视口附近的若干行，上下用等高 spacer 撑出真实滚动范围。
    /// 行号仍是 _viewRows 的全局索引，所以选中、排序、过滤语义不变。
    /// </summary>
    private void UpdateVirtualRows(bool force = false)
    {
        var viewport = _scroller.ViewportHeight > 0
            ? _scroller.ViewportHeight
            : RowHeight * 12;
        var offset = Math.Max(0, _scroller.VerticalOffset);
        var first = Math.Max(0, (int)Math.Floor(offset / RowHeight) - OverscanRows);
        var wanted = Math.Max(1, (int)Math.Ceiling(viewport / RowHeight) + OverscanRows * 2);
        // 过滤/排序后行数可能骤减，ScrollViewer 的旧 offset 会暂时越界；
        // 这里主动夹住窗口起点，避免 top spacer 比真实数据还高。
        first = Math.Min(first, Math.Max(0, _viewRows.Count - wanted));
        var last = Math.Min(_viewRows.Count, first + wanted);

        if (!force && first == _realizedStart && last == _realizedEnd)
        {
            UpdateSpacerWidth();
            return;
        }

        _realizedStart = first;
        _realizedEnd = last;
        _topSpacer.Height = first * RowHeight;
        _bottomSpacer.Height = Math.Max(0, (_viewRows.Count - last) * RowHeight);

        _cellOverlays.Clear();
        _rowHost.Children.Clear();
        _rowHost.Children.Add(_topSpacer);
        for (var r = first; r < last; r++)
        {
            _rowHost.Children.Add(BuildRow(_viewRows[r], r));
        }
        _rowHost.Children.Add(_bottomSpacer);

        UpdateSpacerWidth();
        RefreshSelection();
    }

    private void UpdateSpacerWidth()
    {
        var width = 0.0;
        foreach (var col in _columns)
        {
            width += col.Width.Value.GridUnitType == GridUnitType.Pixel
                ? col.Width.Value.Value
                : 120;
        }
        foreach (var spacer in new[] { _topSpacer, _bottomSpacer })
        {
            spacer.Width = width;
            spacer.MinWidth = width;
        }
    }

    /// <summary>
    /// 刷新所有选中框。相邻选中格子的共边隐藏、共角抹平，
    /// 让连通的选中区看起来是一个整体圆角矩形，而不是一堆小格子。
    /// </summary>
    private void RefreshSelection()
    {
        const double r = 6;

        // 1) 外框 + 清掉上一轮角弧
        foreach (var mark in _cellOverlays)
        {
            mark.Tl.Data = null;
            mark.Tr.Data = null;
            mark.Br.Data = null;
            mark.Bl.Data = null;

            if (!IsSelected(mark.Row, mark.Col))
            {
                mark.Box.BorderThickness = new Thickness(0);
                continue;
            }

            var up = IsSelected(mark.Row - 1, mark.Col);
            var down = IsSelected(mark.Row + 1, mark.Col);
            var left = IsSelected(mark.Row, mark.Col - 1);
            var right = IsSelected(mark.Row, mark.Col + 1);

            mark.Box.BorderThickness = new Thickness(
                left ? 0 : 2, up ? 0 : 2, right ? 0 : 2, down ? 0 : 2);
            mark.Box.CornerRadius = new CornerRadius(
                up || left ? 0 : r, up || right ? 0 : r,
                down || right ? 0 : r, down || left ? 0 : r);
        }

        // 2) 内凹角：每个 2×2 窗口若 3 选 1 空，缺口方向即圆心方向。
        //    弧画在缺口格的对角格上（那个格朝向窗口中心的角），半径=边框厚度 2。
        //    Path 局部 4×4，中心 (2,2) 对准窗口中心点。
        for (var row = 0; row < _viewRows.Count - 1; row++)
        for (var col = 0; col < _columns.Count - 1; col++)
        {
            var tl = IsSelected(row, col);
            var tr = IsSelected(row, col + 1);
            var bl = IsSelected(row + 1, col);
            var br = IsSelected(row + 1, col + 1);
            var count = (tl ? 1 : 0) + (tr ? 1 : 0) + (bl ? 1 : 0) + (br ? 1 : 0);
            if (count != 3) continue;

            // dx,dy = 缺口相对窗口中心的方向（-1 左上 / +1 右下）
            int dx, dy;
            Microsoft.UI.Xaml.Shapes.Path? arc;
            if (!tl) { dx = -1; dy = -1; arc = FindMark(row + 1, col + 1)?.Tl; }
            else if (!tr) { dx = 1; dy = -1; arc = FindMark(row + 1, col)?.Tr; }
            else if (!bl) { dx = -1; dy = 1; arc = FindMark(row, col + 1)?.Bl; }
            else { dx = 1; dy = 1; arc = FindMark(row, col)?.Br; }

            if (arc is null) continue;
            // 圆心在对角格一侧（=缺口的反方向），弧才落在对角格里、凸向缺口
            var ax = -dx;
            var ay = -dy;
            var start = new Windows.Foundation.Point(2, 2 + ay * 2);
            var center = new Windows.Foundation.Point(2 + ax * 2, 2 + ay * 2);
            var end = new Windows.Foundation.Point(2 + ax * 2, 2);
            arc.Data = ArcPath(start, center, end);
        }
    }

    /// <summary>当前选中单元格，按 (行,列) 返回，供 Python 查询。</summary>
    public JsonArray GetSelectedCells()
    {
        var result = new JsonArray();
        foreach (var (row, col) in _selectedCells)
        {
            var r = _viewRows.IndexOf(row);
            if (r >= 0)
            {
                result.Add(new JsonArray(r, col));
            }
        }
        return result;
    }

    /// <summary>由 Python 设置选中单元格：数组每项 [行,列]。</summary>
    public void SetSelectedCells(JsonArray? cells)
    {
        _selectedCells.Clear();
        if (cells is not null)
        {
            foreach (var node in cells)
            {
                if (node is JsonArray pair && pair.Count >= 2)
                {
                    var r = ValueParsers.AsInt(pair[0]);
                    var c = ValueParsers.AsInt(pair[1]);
                    if (r is >= 0 && r < _viewRows.Count && c is >= 0 && c < _columns.Count)
                    {
                        _selectedCells.Add((_viewRows[r.Value], c.Value));
                    }
                }
            }
        }
        RefreshSelection();
    }

    /// <summary>框选：把 (r1,c1) 到 (r2,c2) 的矩形区域全部选中。</summary>
    private void SelectRect(int r1, int c1, int r2, int c2)
    {
        _selectedCells.Clear();
        var rowMin = System.Math.Min(r1, r2);
        var rowMax = System.Math.Max(r1, r2);
        var colMin = System.Math.Min(c1, c2);
        var colMax = System.Math.Max(c1, c2);
        for (var r = rowMin; r <= rowMax; r++)
        for (var c = colMin; c <= colMax; c++)
        {
            _selectedCells.Add((_viewRows[r], c));
        }
        RefreshSelection();
    }

    private CellMark? FindMark(int row, int col) =>
        _cellOverlays.FirstOrDefault(m => m.Row == row && m.Col == col);

    /// <summary>按圆心用三次贝塞尔逼近 1/4 圆（方向由几何决定，不依赖 sweep）。</summary>
    private static Microsoft.UI.Xaml.Media.PathGeometry ArcPath(
        Windows.Foundation.Point start, Windows.Foundation.Point center,
        Windows.Foundation.Point end)
    {
        const double k = 0.5522847498; // 1/4 圆的贝塞尔控制系数
        var va = new Windows.Foundation.Point(start.X - center.X, start.Y - center.Y);
        var vb = new Windows.Foundation.Point(end.X - center.X, end.Y - center.Y);

        // 起点与终点的切线必须是同一旋转方向（都 +90° 或都 -90°），
        // 否则弧会被拧反。先定起点方向，终点沿用同一个 sign。
        var plus90 = new Windows.Foundation.Point(-va.Y, va.X);
        var sign = plus90.X * (end.X - start.X) + plus90.Y * (end.Y - start.Y) >= 0 ? 1 : -1;
        var ta = sign > 0 ? new Windows.Foundation.Point(-va.Y, va.X)
                          : new Windows.Foundation.Point(va.Y, -va.X);
        var tb = sign > 0 ? new Windows.Foundation.Point(-vb.Y, vb.X)
                          : new Windows.Foundation.Point(vb.Y, -vb.X);

        // ta/tb 长度即半径 r，控制点沿切线走 k*r
        var p1 = new Windows.Foundation.Point(start.X + ta.X * k, start.Y + ta.Y * k);
        // 终点控制点是「回退」一个切线步长（减号），不是加号——加号会把弧拧反
        var p2 = new Windows.Foundation.Point(end.X - tb.X * k, end.Y - tb.Y * k);

        var fig = new Microsoft.UI.Xaml.Media.PathFigure { StartPoint = start };
        fig.Segments.Add(new Microsoft.UI.Xaml.Media.BezierSegment
        {
            Point1 = p1, Point2 = p2, Point3 = end,
        });
        return new Microsoft.UI.Xaml.Media.PathGeometry { Figures = { fig } };
    }

    private bool IsSelected(int row, int col) =>
        row >= 0 && row < _viewRows.Count && col >= 0 && col < _columns.Count
        && _selectedCells.Contains((_viewRows[row], col));

    private void AnimateRowsIn()
    {
        _fadeStoryboard.Stop();
        _fadeStoryboard.Children.Clear();
        var fade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 0.0,
            To = 1.0,
            Duration = new Duration(System.TimeSpan.FromMilliseconds(180)),
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fade, _rowHost);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fade, nameof(_rowHost.Opacity));
        _fadeStoryboard.Children.Add(fade);
        _fadeStoryboard.Begin();
    }

    private FrameworkElement BuildRow(Dictionary<string, object?> row, int rowIndex)
    {
        // 固定高度是虚拟化的前提；不要把行内容撑高，否则滚动位置与实际高度会脱节。
        var grid = new Grid { Height = RowHeight };
        AddColumnDefinitions(grid);

        for (var i = 0; i < _columns.Count; i++)
        {
            var col = _columns[i];
            var cell = MakeCell(i);

            var text = new TextBlock
            {
                Text = row.TryGetValue(col.Key, out var value) ? value?.ToString() ?? "" : "",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(8, 0, 4, 0),
            };
            cell.Child = text;

            // 选中框单独一层，放在 cell 之上（后加=上层），
            // 这样选中线盖住网格线，不会被网格线切开。
            var selectionBox = new Border
            {
                BorderBrush = _accentBrush,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(6),
                IsHitTestVisible = false,
                Margin = new Thickness(0),
            };
            Grid.SetColumn(selectionBox, i);

            var mark = new CellMark
            {
                Box = selectionBox,
                Row = rowIndex,
                Col = i,
            };
            mark.Tl = CornerArc(HorizontalAlignment.Left, VerticalAlignment.Top);
            mark.Tr = CornerArc(HorizontalAlignment.Right, VerticalAlignment.Top);
            mark.Br = CornerArc(HorizontalAlignment.Right, VerticalAlignment.Bottom);
            mark.Bl = CornerArc(HorizontalAlignment.Left, VerticalAlignment.Bottom);
            foreach (var arc in new[] { mark.Tl, mark.Tr, mark.Br, mark.Bl })
            {
                Grid.SetColumn(arc, i);
            }

            var capturedRow = rowIndex;
            var capturedCol = i;

            cell.PointerPressed += (_, e) =>
            {
                // 自己判双击：PointerPressed 设了 Handled，系统 DoubleTapped 不会触发。
                var now = DateTime.UtcNow;
                if (Editable
                    && _lastTapRow == capturedRow && _lastTapCol == capturedCol
                    && (now - _lastTapAt).TotalMilliseconds <= 450)
                {
                    _lastTapRow = -1;
                    e.Handled = true;
                    BeginCellEdit(cell, text, row, capturedCol, col);
                    return;
                }
                _lastTapRow = capturedRow;
                _lastTapCol = capturedCol;
                _lastTapAt = now;

                var shift = (e.KeyModifiers & Windows.System.VirtualKeyModifiers.Shift) != 0;
                if (!shift)
                {
                    // 普通按下：以此格为锚点，替换选中
                    _selectedCells.Clear();
                    _selectedCells.Add((_viewRows[capturedRow], capturedCol));
                    _dragAnchor = (capturedRow, capturedCol);
                }
                else
                {
                    // Shift+单击：追加/移除当前格（不进入框选）
                    var key = (_viewRows[capturedRow], capturedCol);
                    if (!_selectedCells.Add(key)) _selectedCells.Remove(key);
                    _dragAnchor = null;
                }
                RefreshSelection();
                e.Handled = true;
            };

            // 按住拖动经过此格：选中锚点到当前格的矩形区域
            cell.PointerEntered += (_, _) =>
            {
                if (_dragAnchor is not { } anchor) return;
                SelectRect(anchor.row, anchor.col, capturedRow, capturedCol);
            };

            cell.PointerReleased += (_, _) => _dragAnchor = null;

            // 层级：cell（网格线+文本）在下，选中框和角弧在上
            grid.Children.Add(cell);
            grid.Children.Add(selectionBox);
            grid.Children.Add(mark.Tl);
            grid.Children.Add(mark.Tr);
            grid.Children.Add(mark.Br);
            grid.Children.Add(mark.Bl);
            _cellOverlays.Add(mark);
        }

        return grid;
    }

    /// <summary>
    /// 在单元格内放一个透明 TextBox 编辑文本：Enter 或失焦提交并变回 TextBlock，
    /// Esc 取消；提交后更新行数据并通过 CellEdit 事件把新值回传。
    /// </summary>
    private void BeginCellEdit(
        Border cell, TextBlock text, Dictionary<string, object?> row, int colIndex, Column col)
    {
        if (cell.Child is TextBox)
        {
            return;
        }

        // 双击进入编辑：清空选中
        _selectedCells.Clear();
        _dragAnchor = null;
        RefreshSelection();

        var oldValue = CellText(row, col.Key);
        var sourceRow = _allRows.IndexOf(row);
        // 和标题栏搜索框同一套对齐算法：文字占的是行高（pt → px 约 ×1.334），
        // 上下按「行高 - 字号行高」平分，左侧与 TextBlock 的 8px margin 对齐，
        // 并显式指定 TextAlignment/HorizontalContentAlignment/VerticalContentAlignment，
        // 否则 TextBox 默认样式的文字/光标会和原文本错位。
        const double ptToPx = 1.334;
        var fontSize = text.FontSize;
        var vpad = Math.Max(0, (RowHeight - fontSize * ptToPx) / 2.0);
        var editor = new TextBox
        {
            Text = oldValue,
            FontSize = fontSize,
            FontWeight = text.FontWeight,
            Height = RowHeight - 1,
            MinHeight = 0,
            Margin = new Thickness(0),
            Padding = new Thickness(8, vpad, 4, vpad),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            TextAlignment = TextAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            IsSpellCheckEnabled = false,
        };

        var done = false;
        void Finish(bool commit)
        {
            if (done)
            {
                return;
            }
            done = true;
            cell.Child = text;
            if (!commit)
            {
                return;
            }

            var newValue = editor.Text;
            if (newValue == oldValue)
            {
                return; // 文本没变：不改数据也不发事件
            }
            row[col.Key] = newValue;
            text.Text = newValue;
            CellEdit?.Invoke(sourceRow, colIndex, col.Key, newValue, oldValue);
        }

        editor.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                Finish(true);
            }
            else if (e.Key == Windows.System.VirtualKey.Escape)
            {
                e.Handled = true;
                Finish(false);
            }
        };
        editor.LostFocus += (_, _) => Finish(true);

        cell.Child = editor;
        editor.Focus(FocusState.Programmatic);
        editor.SelectAll();
    }

    /// <summary>四角内凹弧的承载 Path：6×6，贴对应角，默认无内容。</summary>
    private Microsoft.UI.Xaml.Shapes.Path CornerArc(
        HorizontalAlignment h, VerticalAlignment v) => new()
    {
        // 4×4，中心对准格子角点：负 margin 让 Path 跨过角点各 2px
        Width = 4,
        Height = 4,
        Margin = new Thickness(
            h == HorizontalAlignment.Left ? -2 : 0,
            v == VerticalAlignment.Top ? -2 : 0,
            h == HorizontalAlignment.Right ? -2 : 0,
            v == VerticalAlignment.Bottom ? -2 : 0),
        HorizontalAlignment = h,
        VerticalAlignment = v,
        Stroke = _accentBrush,
        StrokeThickness = 2,
        IsHitTestVisible = false,
    };

    internal void SetFilter(string key, HashSet<string>? allowed)
    {
        _filters[key] = allowed;
        ApplyView();
    }

    internal HashSet<string>? GetFilter(string key) =>
        _filters.TryGetValue(key, out var allowed) ? allowed : null;

    internal HashSet<string> DistinctValues(string key)
    {
        var set = new HashSet<string>();
        foreach (var row in _allRows)
        {
            if (row.TryGetValue(key, out var value)) set.Add(value?.ToString() ?? "");
        }
        return set;
    }

    private static string CellText(Dictionary<string, object?> row, string key) =>
        row.TryGetValue(key, out var v) ? v?.ToString() ?? "" : "";

    private void SortBy(Column col)
    {
        if (_sortKey == col.Key) _sortDesc = !_sortDesc;
        else { _sortKey = col.Key; _sortDesc = false; }
        ApplyView();
    }

    private void BeginResize(Column col, FrameworkElement handle, PointerRoutedEventArgs e)
    {
        var start = e.GetCurrentPoint(_header).Position.X;
        var startWidth = col.Width.Value.Value;
        var pointer = e.Pointer;

        void Moved(object sender, PointerRoutedEventArgs args)
        {
            if (args.Pointer.PointerId != pointer.PointerId) return;
            var delta = args.GetCurrentPoint(_header).Position.X - start;
            col.Width.Value = new GridLength(System.Math.Max(40, startWidth + delta));
            UpdateSpacerWidth();
        }

        void Released(object sender, PointerRoutedEventArgs args)
        {
            if (args.Pointer.PointerId != pointer.PointerId) return;
            handle.PointerMoved -= Moved;
            handle.PointerReleased -= Released;
            handle.ReleasePointerCapture(pointer);
        }

        handle.PointerMoved += Moved;
        handle.PointerReleased += Released;
        handle.CapturePointer(pointer);
        e.Handled = true;
    }
}
