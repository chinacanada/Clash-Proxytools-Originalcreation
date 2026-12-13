using System;
using System.Collections.Generic;
using System.Linq;

// 预处理订阅 config.yaml（移植自 Go 壳 configfix + 魔改 v2rayN 的清理逻辑）：
// 强制 external-controller 19090、删 secret/rule-providers/RULE-SET/GEOIP/GEOSITE/
// geodata、dns 里的 fallback-filter 整段及任何含 geoip/geosite 的行、补 MATCH，
// 防内核卡下载 MMDB 起不来（fallback-filter 只要在，geoip 默认开就会去下 MMDB）。
//
// 2026-12-12 加强（fallback-filter 已删仍触发 MMDB 下载）：
// - geodata-mode/geo-auto-update 等键先全删（任意缩进、带引号键都认），
//   最后再强制追加 false，防配置里 true 覆盖/重复键让内核开 geodata；
// - rule-providers/geox-url/fallback-filter 任意位置整段删（含子行、flow 写法）；
// - 规则行任意位置删 GEOIP/GEOSITE/RULE-SET（不只认 rules 段）；
// - dns 里删 geo 键时连子行一起删，防孤儿列表项把 YAML 弄坏；
// - flow 写法 dns: {fallback-filter: ...} 整行删，内核用默认 DNS。
// 另外发布包里带 geoip.metadb/country.mmdb 兜底，就算还有触发点也不用下载。
public static class ConfigFix
{
    // 整段删的键（任意缩进）：删键行 + 所有缩进更深的子行
    private static readonly HashSet<string> BlockDropKeys = new HashSet<string>
    {
        "rule-providers", "geox-url", "fallback-filter"
    };

    // 单行删的键（任意缩进）：这些只该出现在顶层，嵌套出现也删
    private static readonly HashSet<string> LineDropKeys = new HashSet<string>
    {
        "geodata-mode", "geodata-loader", "geo-auto-update", "geo-update-interval",
        "global-client-fingerprint"
    };

    // 从一行里提取键名：去掉列表符、引号，认 "key": / 'key': / key:
    private static string KeyOf(string trimmed)
    {
        string t = trimmed.TrimStart('-').Trim();
        if (t.StartsWith("\"") || t.StartsWith("'"))
        {
            char q = t[0];
            int end = t.IndexOf(q, 1);
            if (end > 1 && end + 1 < t.Length && t[end + 1] == ':')
                return t.Substring(1, end - 1).Trim().ToLowerInvariant();
            return "";
        }
        int idx = t.IndexOf(':');
        if (idx <= 0) return "";
        string key = t.Substring(0, idx).Trim();
        // 键名只允许字母数字 - _ .（含空格/逗号的是规则或 flow 内容，不是键）
        foreach (char c in key)
            if (!char.IsLetterOrDigit(c) && c != '-' && c != '_' && c != '.')
                return "";
        return key.ToLowerInvariant();
    }

    private static string ValueOf(string trimmed)
    {
        int idx = trimmed.IndexOf(':');
        return idx < 0 ? "" : trimmed.Substring(idx + 1).Trim();
    }

    public static (string Text, List<string> Notes) Fix(string body)
    {
        var lines = body.Replace("\r\n", "\n").Split('\n').ToList();
        var notes = new List<string>();
        string section = "";
        bool ecFound = false, secretRemoved = false, ruleProvidersRemoved = false, geoDataRemoved = false;
        bool fallbackFilterRemoved = false;
        int geoRemoved = 0, ruleSetRemoved = 0, dnsGeoRemoved = 0;
        string firstGroup = "";
        int rulesStart = -1, rulesEnd = -1, ruleCount = 0;
        string rulesIndent = "  ";
        bool hasMatch = false;
        var outLines = new List<string>();

        // 整段删除状态：dropIndent = 被删键的缩进，子行缩进更深
        bool inDropBlock = false;
        int dropIndent = 0;

        foreach (var line in lines)
        {
            string trimmed = line.Trim();
            int indent = line.Length - line.TrimStart().Length;
            string key = trimmed.StartsWith("#") ? "" : KeyOf(trimmed);
            string lower = trimmed.ToLowerInvariant();

            if (inDropBlock)
            {
                if (trimmed == "" || indent > dropIndent) continue;
                inDropBlock = false;
            }

            bool isTop = indent == 0 && key != "" && !trimmed.StartsWith("-");
            if (isTop)
            {
                if (section == "rules" && rulesEnd < 0) rulesEnd = outLines.Count;
                section = key;
                if (key == "rules") rulesStart = outLines.Count;
                if (key == "secret") { secretRemoved = true; continue; }
                if (key == "external-controller")
                {
                    if (!ecFound)
                    {
                        outLines.Add("external-controller: 127.0.0.1:19090");
                        ecFound = true;
                        if (trimmed != "external-controller: 127.0.0.1:19090")
                            notes.Add("已把控制接口改成 127.0.0.1:19090");
                    }
                    continue;
                }
            }

            // 整段删：rule-providers / geox-url / fallback-filter（任意位置）
            if (BlockDropKeys.Contains(key))
            {
                if (key == "rule-providers") ruleProvidersRemoved = true;
                else if (key == "fallback-filter") fallbackFilterRemoved = true;
                else geoDataRemoved = true;
                // flow 写法（值非空）只删这一行；块写法连子行一起删
                if (ValueOf(trimmed) == "")
                {
                    inDropBlock = true;
                    dropIndent = indent;
                }
                continue;
            }

            // 单行删：geodata 相关键先全删，最后强制追加 false
            if (LineDropKeys.Contains(key))
            {
                geoDataRemoved = true;
                continue;
            }

            // 任意行含 RULE-SET 一律删（2026-12-13 fatal: not found rule-set: google）：
            // 旧逻辑只认以 - 开头的规则行，flow 写法 rules: ['RULE-SET,google,X',...]
            // 或无 dash/带引号空格的写法会漏。flow 行只剔掉含 RULE-SET/GEOIP/GEOSITE
            // 的引号条目，保留同行其它规则；剔空或非 flow 整行删。
            if (lower.Contains("rule-set") || lower.Contains("geoip,") || lower.Contains("geosite,") ||
                lower.Contains("geoip ,") || lower.Contains("geosite ,"))
            {
                bool isRuleSet = lower.Contains("rule-set");
                if (trimmed.Contains("[") && (trimmed.Contains("'") || trimmed.Contains("\"")))
                {
                    string cleaned = System.Text.RegularExpressions.Regex.Replace(line,
                        @"\s*(['""])[^'""]*(?:rule-set|geoip|geosite)[^'""]*\1\s*,?", "",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    cleaned = cleaned.Replace("[,", "[").Replace(",]", "]").Replace(",,", ",");
                    if (isRuleSet) ruleSetRemoved++; else geoRemoved++;
                    string inside = cleaned.Substring(cleaned.IndexOf('[') + 1);
                    inside = inside.Substring(0, Math.Max(0, inside.LastIndexOf(']'))).Trim().Trim(',');
                    if (inside == "") continue; // flow 规则全剔空，整行删，后面补 MATCH
                    if (section == "rules" || key == "rules")
                    {
                        if (key == "rules") { section = "rules"; rulesStart = outLines.Count; }
                        ruleCount++;
                        if (cleaned.ToUpperInvariant().Contains("MATCH")) hasMatch = true;
                    }
                    outLines.Add(cleaned);
                    continue;
                }
                if (isRuleSet) ruleSetRemoved++; else geoRemoved++;
                continue;
            }

            // flow 写法 dns: { ... fallback-filter / geoip ... } 整行删，内核用默认 DNS
            if (key == "dns" && ValueOf(trimmed).StartsWith("{") &&
                (lower.Contains("fallback-filter") || lower.Contains("geoip") || lower.Contains("geosite")))
            {
                fallbackFilterRemoved = true;
                continue;
            }

            // dns 段里任何含 geoip/geosite 的行都删（geoip-code、nameserver-policy
            // 的 geosite:cn 键、fake-ip-filter 的 geosite 引用等都会触发下载）；
            // 删的是空值键时连子行一起删，防孤儿列表项弄坏 YAML。
            // dns 外只删以 geoip/geosite 为键的行，免得误伤名字带这些词的节点。
            bool geoKey = key.StartsWith("geoip") || key.StartsWith("geosite");
            if ((section == "dns" && (lower.Contains("geoip") || lower.Contains("geosite"))) || geoKey)
            {
                dnsGeoRemoved++;
                // geo 键（如 nameserver-policy 的 geosite:cn:）连子行一起删；
                // 同缩进的兄弟行不受影响，flow/标量值也没有子行可误删
                if (geoKey && !trimmed.StartsWith("-"))
                {
                    inDropBlock = true;
                    dropIndent = indent;
                }
                continue;
            }

            if (section == "proxy-groups" && firstGroup == "")
            {
                string t = trimmed.TrimStart('-').Trim();
                if (t.StartsWith("name:"))
                {
                    string name = t.Substring(5).Trim().Trim('"', '\'');
                    if (name != "") firstGroup = name;
                }
            }

            // 规则行：任意位置删 GEOIP/GEOSITE/RULE-SET（段名识别失败也兜得住）
            if (trimmed.StartsWith("-"))
            {
                string rule = trimmed.TrimStart('-').Trim().Trim('"', '\'');
                string upper = rule.ToUpperInvariant();
                bool looksRule = upper.StartsWith("GEOIP,") || upper.StartsWith("GEOSITE,") ||
                                 upper.StartsWith("RULE-SET,") || section == "rules";
                if (looksRule && (upper.Contains("GEOIP") || upper.Contains("GEOSITE")))
                { geoRemoved++; continue; }
                if (looksRule && upper.Contains("RULE-SET"))
                { ruleSetRemoved++; continue; }
                if (section == "rules")
                {
                    ruleCount++;
                    if (upper.StartsWith("MATCH,") || upper == "MATCH") hasMatch = true;
                    int dash = line.IndexOf('-');
                    if (dash >= 0) rulesIndent = line.Substring(0, dash);
                }
            }
            outLines.Add(line);
        }
        if (section == "rules" && rulesEnd < 0) rulesEnd = outLines.Count;

        if (secretRemoved) notes.Add("已删掉 secret，控制接口不用密码");
        if (geoRemoved > 0) notes.Add("已删掉 GEOIP/GEOSITE 规则，内核不用下载 MMDB");
        if (fallbackFilterRemoved) notes.Add("已删掉 dns 的 fallback-filter 整段，内核不用下载 MMDB");
        if (dnsGeoRemoved > 0) notes.Add("已删掉 dns 里的 geosite/geoip 行，内核不用下载 MMDB");
        if (ruleProvidersRemoved) notes.Add("已删掉 rule-providers 远程规则集段，内核启动不用下载规则集");
        if (ruleSetRemoved > 0) notes.Add("已删掉 RULE-SET 规则，内核不用下载规则集");
        if (geoDataRemoved) notes.Add("已删掉 geodata 相关配置，内核不用下载 geodata");

        string target = firstGroup != "" ? firstGroup : "DIRECT";
        if (rulesStart < 0)
        {
            while (outLines.Count > 0 && outLines[outLines.Count - 1].Trim() == "")
                outLines.RemoveAt(outLines.Count - 1);
            outLines.Add("rules:");
            outLines.Add("  - MATCH," + target);
            notes.Add("已补上 MATCH," + target + " 规则");
        }
        else if (ruleCount == 0 || !hasMatch)
        {
            int insertAt = rulesEnd < 0 ? outLines.Count : rulesEnd;
            while (insertAt > rulesStart + 1 && outLines[insertAt - 1].Trim() == "") insertAt--;
            outLines.Insert(insertAt, rulesIndent + "- MATCH," + target);
            notes.Add("已补上 MATCH," + target + " 规则");
        }

        while (outLines.Count > 0 && outLines[outLines.Count - 1].Trim() == "")
            outLines.RemoveAt(outLines.Count - 1);
        if (!ecFound)
        {
            outLines.Add("external-controller: 127.0.0.1:19090");
            notes.Add("已加上控制接口 external-controller: 127.0.0.1:19090");
        }
        // 彻底关 geodata（原有同名键已全删，这里是唯一一份，强制 false）
        outLines.Add("geodata-mode: false");
        outLines.Add("geo-auto-update: false");

        return (string.Join("\n", outLines) + "\n", notes);
    }
}
