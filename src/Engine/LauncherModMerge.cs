using LauncherVI.Plugins;

namespace LauncherVI.Engine;

/// <summary>
/// Merges every plugin's mod contribution into one launch plan, and checks the mod graph before
/// anything is applied.
///
/// <para>Split out of <c>LauncherPluginHost</c> so it can be tested without WinUI: the host is
/// bound to the window types, this file only needs <see cref="LaunchPlan"/> and the contract.</para>
///
/// <para>Precedence, for the record: a plugin's arguments are appended when the exact string is
/// not already present, its environment variables overwrite an existing key, and everything else
/// (files, notes) is left to the caller.</para>
/// </summary>
internal static class LauncherModMerge
{
    /// <summary>One plugin's (already computed) contribution.</summary>
    internal sealed record Contribution(string PluginId, ModContribution Payload,
        IReadOnlyList<ModDefinition> Declared);

    /// <summary>Why a contribution was refused, in a form that can go straight into the launch log.</summary>
    internal sealed record Refusal(string PluginId, string Reason);

    internal sealed record Result(
        IReadOnlyList<Refusal> Refusals,
        IReadOnlyList<string> Notes,
        IReadOnlyList<Contribution> Applied);

    /// <summary>
    /// Checks every contribution's mod graph, then applies the contributions that passed.
    ///
    /// Refused contributions are not applied at all — half a mod is worse than none, and the note
    /// tells the player which mod asked for what.
    /// </summary>
    internal static Result Apply(LaunchPlan plan, IReadOnlyList<Contribution> contributions)
    {
        var refusals = new List<Refusal>();
        var notes = new List<string>();
        var applied = new List<Contribution>();
        var switches = new Dictionary<string, (string Argument, string PluginId)>(StringComparer.OrdinalIgnoreCase);

        foreach (Contribution contribution in contributions)
        {
            if (Validate(contribution, out string reason))
            {
                Merge(plan, contribution.Payload, contribution.PluginId, switches, notes);
                applied.Add(contribution);
                continue;
            }

            refusals.Add(new Refusal(contribution.PluginId, reason));
            notes.Add($"{contribution.PluginId} 的 Mod 未加载：{reason}");
        }

        return new Result(refusals, notes, applied);
    }

    /// <summary>
    /// Whether <paramref name="contribution"/>'s active mods satisfy their declared dependencies
    /// and do not conflict with each other.
    /// </summary>
    internal static bool Validate(Contribution contribution, out string reason)
    {
        reason = string.Empty;
        IReadOnlyList<string> active = contribution.Payload.ActiveMods;
        if (active.Count == 0)
            return true;

        var declared = contribution.Declared
            .Where(definition => !string.IsNullOrWhiteSpace(definition.Id))
            .ToDictionary(definition => definition.Id, StringComparer.OrdinalIgnoreCase);

        var activeSet = new HashSet<string>(active, StringComparer.OrdinalIgnoreCase);

        foreach (string id in active)
        {
            if (!declared.TryGetValue(id, out ModDefinition? definition))
            {
                // 声明了却没在 GetMods 里登记：说明插件的两处说法不一致，按拒绝处理。
                reason = $"加载了未声明的 Mod「{id}」";
                return false;
            }

            foreach (string need in definition.DependsOn)
            {
                if (need.Length > 0 && !activeSet.Contains(need))
                {
                    reason = $"「{definition.Name}」需要「{need}」，但这次没有加载它";
                    return false;
                }
            }

            foreach (string clash in definition.ConflictsWith)
            {
                if (clash.Length > 0 && activeSet.Contains(clash))
                {
                    reason = $"「{definition.Name}」与「{clash}」不能同时启用";
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Applies one already-validated contribution to <paramref name="plan"/>.</summary>
    internal static void Merge(LaunchPlan plan, ModContribution contribution, string pluginId,
        Dictionary<string, (string Argument, string PluginId)> switches, List<string> notes)
    {
        foreach (string argument in contribution.Arguments)
        {
            if (argument.Length == 0)
                continue;
            if (plan.Args.Contains(argument, StringComparer.Ordinal))
                continue;

            // 同一个开关被两个 Mod 设了不同的值：argv 顺序不动（端口怎么解析我们不知道），
            // 但要让玩家看见"以最后一个为准"，而不是默默丢掉前一个。
            string? name = SwitchNameOf(argument);
            if (name is not null
                && switches.TryGetValue(name, out var previous)
                && !string.Equals(previous.Argument, argument, StringComparison.Ordinal))
            {
                notes.Add($"{pluginId}：参数 {name} 与 {previous.PluginId} 的取值不同，以这次为准");
            }
            if (name is not null)
                switches[name] = (argument, pluginId);

            plan.Args.Add(argument);
        }

        foreach (var (name, value) in contribution.Environment)
        {
            if (name.Length > 0)
                plan.Env[name] = value;
        }
    }

    /// <summary>
    /// The switch a raw argv element belongs to, or null for a bare value.
    ///
    /// Handles <c>--name</c>, <c>-n</c> and <c>--name=value</c>; a value that follows a switch as
    /// a separate element is treated as a bare value (its owner is not knowable from the string
    /// alone, and guessing would rewrite argv in ways a port might not expect).
    /// </summary>
    internal static string? SwitchNameOf(string argument)
    {
        if (argument.Length < 2 || argument[0] != '-')
            return null;
        if (argument[1] == '-')
        {
            int equals = argument.IndexOf('=');
            return equals > 2 ? argument[..equals] : argument;
        }
        return argument;
    }
}
