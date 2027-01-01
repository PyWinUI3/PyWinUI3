namespace UniieWinUI3.Host;

internal static partial class L10n
{
    private static readonly Dictionary<string, Dictionary<string, string>> Catalog = BuildCatalog();

    private static Dictionary<string, Dictionary<string, string>> BuildCatalog()
    {
        // 每行：简体中文原文 | zh-HK | zh-TW | en-US | en-GB
        string[][] rows =
        [
            ["正在加载环境...", "正在載入環境...", "正在載入環境...", "Loading environment...", "Loading environment..."],
            ["正在加载", "正在載入", "正在載入", "Loading", "Loading"],
            ["加载失败", "載入失敗", "載入失敗", "Failed to load", "Failed to load"],
            ["启动失败", "啟動失敗", "啟動失敗", "Startup failed", "Startup failed"],
            ["应用", "應用程式", "應用程式", "Application", "Application"],
            ["确定", "確定", "確定", "OK", "OK"],
            ["取消", "取消", "取消", "Cancel", "Cancel"],
            ["确认", "確認", "確認", "Confirm", "Confirm"],
            ["提示", "提示", "提示", "Notice", "Notice"],
            ["输入", "輸入", "輸入", "Input", "Input"],
            ["用户取消", "使用者取消", "使用者取消", "Cancelled by user", "Cancelled by user"],
            ["未知原因", "未知原因", "未知原因", "Unknown reason", "Unknown reason"],
            ["未知错误", "未知錯誤", "未知錯誤", "Unknown error", "Unknown error"],
            ["宿主在预期时间内没有收到界面描述。",
                "宿主在預期時間內沒有收到介面描述。", "宿主在預期時間內沒有收到介面描述。",
                "The host did not receive a UI description within the expected time.",
                "The host did not receive a UI description within the expected time."],
            ["宿主与 Python 侧的连接在界面渲染前就断开了。",
                "宿主與 Python 側的連線在介面渲染前就斷開了。", "宿主與 Python 側的連線在介面渲染前就斷開了。",
                "The connection between the host and Python dropped before the UI was rendered.",
                "The connection between the host and Python dropped before the UI was rendered."],
            ["选项", "選項", "選項", "Option", "Option"],
            ["选择", "選擇", "選擇", "Select", "Select"],
            ["全选", "全選", "全選", "Select all", "Select all"],
            ["搜索筛选值", "搜尋篩選值", "搜尋篩選值", "Search filter values", "Search filter values"],
            ["(空)", "(空)", "(空)", "(empty)", "(empty)"],
            ["编辑颜色", "編輯顏色", "編輯顏色", "Edit colour", "Edit color"],
            ["基本颜色(B):", "基本顏色(B):", "基本顏色(B):", "Basic &colours:", "Basic &colors:"],
            ["自定义颜色(C):", "自訂顏色(C):", "自訂顏色(C):", "&Custom colours:", "&Custom colors:"],
            ["规定自定义颜色(D) >>", "規定自訂顏色(D) >>", "規定自訂顏色(D) >>", "Define &custom colours >>", "Define &custom colors >>"],
            ["颜色|纯色(O)", "顏色|純色(O)", "顏色|純色(O)", "Colours|Solid(&O)", "Colors|Solid(&O)"],
            ["色调(E):", "色調(E):", "色調(E):", "&Hue:", "&Hue:"],
            ["红(R):", "紅(R):", "紅(R):", "&Red:", "&Red:"],
            ["饱和度(S):", "飽和度(S):", "飽和度(S):", "&Saturation:", "&Saturation:"],
            ["绿(G):", "綠(G):", "綠(G):", "&Green:", "&Green:"],
            ["亮度(L):", "亮度(L):", "亮度(L):", "&Luminosity:", "&Lightness:"],
            ["蓝(U):", "藍(U):", "藍(U):", "&Blue:", "&Blue:"],
            ["添加到自定义颜色(A)", "新增至自訂顏色(A)", "新增至自訂顏色(A)", "&Add to custom colours", "&Add to custom colors"],
        ];

        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            result[row[0]] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["zh-CN"] = row[0],
                ["zh-HK"] = row[1],
                ["zh-TW"] = row[2],
                ["en-US"] = row[3],
                ["en-GB"] = row[4],
            };
        }
        return result;
    }
}
