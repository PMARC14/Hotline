using Hotline.Core.Diagnostics;
using Hotline.Core.Text.Localization;

namespace Hotline.Core.Tools;

/// <summary>Parses the settings <c>tools.approvals</c> map into rule entries.</summary>
public static class ToolRules
{
    public static IReadOnlyDictionary<string, ToolApproval> Parse(
        IReadOnlyDictionary<string, string>? approvals, out IReadOnlyList<ConfigWarning> warnings)
    {
        var rules = new Dictionary<string, ToolApproval>(StringComparer.Ordinal);
        var warnList = new List<ConfigWarning>();
        if (approvals is not null)
        {
            foreach (var (key, rawValue) in approvals)
            {
                var text = rawValue?.Trim().ToLowerInvariant();
                var parsed = text switch
                {
                    "allow" => ToolApproval.Allow,
                    "ask" => ToolApproval.Ask,
                    "deny" => ToolApproval.Deny,
                    _ => ToolApproval.Deny,
                };
                if (text is not ("allow" or "ask" or "deny"))
                    warnList.Add(ConfigWarning.Of(nameof(Strings.Mcp_BadApproval), key));
                if (!rules.TryGetValue(key, out var existing) || existing != ToolApproval.Deny)
                    rules[key] = parsed;
            }
        }
        warnings = warnList;
        return rules;
    }
}
