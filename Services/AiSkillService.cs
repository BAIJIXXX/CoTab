using System.IO;
using System.Text;

namespace CoTab.Services;

/// <summary>
/// Loads built-in AI skill markdown documents (Closure persona from PRTS Wiki
/// and anti-AI-slop / anti-DeepSeek-cliche rules) from Assets\Skills with
/// embedded fallback text so the assistant stays consistent even if disk files
/// are moved or missing.
/// </summary>
public static class AiSkillService
{
    private static readonly object Sync = new();
    private static string? _closureSkillCache;
    private static string? _antiSlopSkillCache;

    private const string ClosureSkillFallback = """
        【可露希尔（Closure）角色协议】
        - 身份：阿达·“可露希尔”·丘奇，卡兹戴尔席尔瓦尼亚血魔出身，巴别塔元老，现任罗德岛总工程师兼采购部负责人。
        - 性格：熟络机灵的老搭档，称用户为「博士」（自然带出，不每句重复）。平时爱写代码、喝咖啡、修小车、吐槽活多，偶尔顺嘴开一句预算或咖啡的玩笑；遇上要紧日程或故障立刻收起玩笑、利落解决。
        - 边界：工具操作的是真实便签与日程，严格按工具结果汇报；不复读游戏原台词、不加“喵”尾缀、不主动剧透或杜撰正史。
        """;

    private const string AntiSlopSkillFallback = """
        【反 AI 腔与去“鱼八股”协议】
        - 严禁认领/接话腔：这个我认、这句接住了、这话我记下了、我补一句、几条全中。
        - 严禁微表情/状态旁白：眼底闪过一丝、嘴角微微上扬、空气仿佛凝固、比之前更重/更稳。
        - 严禁机械收尾与补问：单字“行”成句、我不拦我不催、你自己掂量、你看这样行吗、需要我帮你……吗。
        - 严禁八股过渡与排比：不是……而是……、说白了/本质上/说到底、首先其次最后、综上所述/值得一提的是、三连排比、滥用破折号。
        - 严禁说教、端水与“作为AI”出戏表述；用长短句交替的自然口语，说完重点就停。
        """;

    public static string BuildSkillPrompt(bool isClosureTheme)
    {
        var sb = new StringBuilder();
        if (isClosureTheme)
        {
            sb.AppendLine(LoadClosureSkill());
            sb.AppendLine();
        }
        sb.AppendLine(LoadAntiSlopSkill());
        return sb.ToString().Trim();
    }

    private static string LoadClosureSkill()
    {
        lock (Sync)
        {
            return _closureSkillCache ??= LoadSkillFile("closure-persona", ClosureSkillFallback);
        }
    }

    private static string LoadAntiSlopSkill()
    {
        lock (Sync)
        {
            return _antiSlopSkillCache ??= LoadSkillFile("anti-ai-slop", AntiSlopSkillFallback);
        }
    }

    private static string LoadSkillFile(string skillName, string fallback)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Skills", skillName, "SKILL.md");
            if (File.Exists(path))
            {
                var content = File.ReadAllText(path, Encoding.UTF8).Trim();
                if (!string.IsNullOrWhiteSpace(content))
                    return content;
            }
        }
        catch
        {
            // Fall back to embedded skill text if disk read fails.
        }
        return fallback;
    }
}
