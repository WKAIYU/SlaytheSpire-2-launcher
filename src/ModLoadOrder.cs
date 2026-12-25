using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>
/// 把启动器的 Mod 列表对齐到游戏的加载顺序。
///
/// 游戏的 ModManager 会读每个清单的 dependencies 做拓扑排序，前置库一定先于
/// 依赖它的 Mod 加载；启动器不写 settings.save、不改游戏本体，这里只是用同一套
/// 规则「推算并镜像」这个顺序，让列表里看到的先后就是游戏会用的先后。
///
/// 排序稳定且不会丢 Mod：
///   · 只有 mods（启用）里的 Mod 参与加载排序，mods_disabled 排在最后、不占序号；
///   · 就绪节点里优先取依赖包，其次沿用传入列表的原有先后（用户保存的 ModOrder
///     因此仍然生效，只是被依赖关系校正，这就是「依赖包自动前置」）；
///   · 缺前置不形成约束（由 ProblemLine 另行提示）；循环依赖时环上节点按原顺序兜底；
///   · 自依赖、重复声明、前置被禁用都做了防御，不会死循环或重复计数。
/// </summary>
public static class ModLoadOrder
{
    /// <summary>
    /// 按 id 建索引，规则与依赖解析保持一致：没声明 id 的 Mod 用目录名兜底。
    /// 放在这里供 ModScanner 复用，避免两处匹配规则漂移。
    ///
    /// 一个 Mod 目录可以提供多个 id（目录里打包了子模块清单，例如 BaseLib 目录里的
    /// BaseLibCompatibilityHelper），这些 id 都指向同一个 ModItem——否则「自己带的前置」
    /// 会被当成缺失。
    /// </summary>
    public static Dictionary<string, ModItem> BuildIdIndex(IEnumerable<ModItem> mods)
    {
        var index = new Dictionary<string, ModItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods)
        {
            index.TryAdd(string.IsNullOrWhiteSpace(m.ModId) ? m.DirName : m.ModId, m);
            foreach (var id in m.ProvidedIds)
                if (!string.IsNullOrWhiteSpace(id)) index.TryAdd(id, m);
        }
        return index;
    }

    /// <summary>
    /// 解析某个依赖 id 对应的实际版本号：如果这个 id 是目标目录里的子模块清单，
    /// 用子模块自己的版本；否则用目标 Mod 的主版本。
    /// </summary>
    public static string VersionOf(ModItem target, string depId)
    {
        if (target == null) return "";
        if (target.ProvidedModules.TryGetValue(depId, out var v) && !string.IsNullOrWhiteSpace(v))
            return v;
        return target.Version;
    }

    /// <summary>清单里声明的前置 id（字符串式与 {id,min_version} 对象式都已归一到 Dependencies）。</summary>
    public static IEnumerable<string> DeclaredIds(ModItem m)
        => m.Dependencies.Where(d => !string.IsNullOrWhiteSpace(d));

    /// <summary>
    /// 按命名惯例识别前置库：名字（显示名 / 目录名 / ModId）以 Lib / Library 结尾，或含 "Lib" 段。
    /// 排除 Harmony / HarmonyLib 等补丁框架与游戏自身的程序集名，避免误标。
    /// </summary>
    internal static bool LooksLikeLibrary(ModItem m)
    {
        var names = new[] { m.ModId, m.DirName, m.DisplayName }
            .Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        if (names.Length == 0) return false;

        // 框架 / 引擎词：命中就排除（HarmonyLib 虽然以 Lib 结尾但不是 Mod）
        foreach (var n in names)
            if (IsFrameworkName(n)) return false;

        foreach (var n in names)
        {
            // 取开头标识符（去掉 "BaseLib.v3.4.8" / "RitsuLib 0.107.1" 的版本后缀）
            var head = System.Text.RegularExpressions.Regex.Match(
                n.Trim(), @"^([A-Za-z][A-Za-z0-9_]*)").Groups[1].Value;
            if (head.Length >= 3 && System.Text.RegularExpressions.Regex.IsMatch(
                    head, @"(Lib|Library)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return true;
            if (n.IndexOf("Lib", StringComparison.OrdinalIgnoreCase) >= 0
                && !n.Contains(" ")) return true;
        }
        return false;
    }

    private static bool IsFrameworkName(string name)
    {
        // Harmony 系列是补丁框架；其余仅当整个标识符就是框架名时才排除，
        // 避免把名字里恰好含 sts2 的前置库误剔除。
        if (name.IndexOf("Harmony", StringComparison.OrdinalIgnoreCase) >= 0) return true;
        var head = System.Text.RegularExpressions.Regex.Match(
            name.Trim(), @"^([A-Za-z][A-Za-z0-9_]*)").Groups[1].Value;
        foreach (var fw in new[] { "sts2", "MegaCrit", "Godot", "System" })
            if (string.Equals(head, fw, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>就地标注每个 Mod 并返回游戏加载顺序的新列表。</summary>
    public static List<ModItem> Apply(IEnumerable<ModItem> source)
    {
        var all = source.ToList();
        if (all.Count == 0) return all;

        foreach (var m in all)
        {
            m.DependedOnBy.Clear();
            m.IsDependency = false;
            m.IsLibraryByName = false;
            m.LoadIndex = 0;
        }

        // ①a 标注「按名字识别的前置库」：名字以 Lib / Library 结尾，或含 Lib 且不是框架词。
        //     补齐 JmcModLib / MinionLib / MomoLib 这类没有被任何清单声明依赖的事实前置库。
        foreach (var m in all)
            m.IsLibraryByName = LooksLikeLibrary(m);

        // ①b 标注「被依赖的前置库」：只要被其它已装 Mod 声明为前置就算，
        //     与它是否启用、前置版本是否满足无关。
        var byId = BuildIdIndex(all);
        foreach (var m in all)
        {
            foreach (var depId in DeclaredIds(m))
            {
                if (!byId.TryGetValue(depId, out var target) || ReferenceEquals(target, m)) continue;
                target.IsDependency = true;
                var label = string.IsNullOrWhiteSpace(m.DisplayName) ? m.DirName : m.DisplayName;
                if (!target.DependedOnBy.Any(x => string.Equals(x, label, StringComparison.OrdinalIgnoreCase)))
                    target.DependedOnBy.Add(label);
            }
        }

        // ② 只有启用（mods 目录）的 Mod 会被游戏加载；禁用的整体排在后面。
        var enabled = all.Where(m => m.IsEnabled).ToList();
        var disabled = all.Where(m => !m.IsEnabled).ToList();
        var ordered = StableTopologicalOrder(enabled, byId);
        for (int i = 0; i < ordered.Count; i++) ordered[i].LoadIndex = i + 1;

        var result = new List<ModItem>(all.Count);
        result.AddRange(ordered);
        result.AddRange(disabled);
        return result;
    }

    /// <summary>Kahn 拓扑排序，就绪集合按「依赖包优先 → 原列表先后」取最小值。</summary>
    private static List<ModItem> StableTopologicalOrder(List<ModItem> mods, Dictionary<string, ModItem> byId)
    {
        int n = mods.Count;
        if (n == 0) return new List<ModItem>();

        var pos = new Dictionary<ModItem, int>();
        for (int i = 0; i < n; i++) pos[mods[i]] = i;

        var dependents = new List<int>[n];
        var indegree = new int[n];
        for (int i = 0; i < n; i++) dependents[i] = new List<int>();

        for (int i = 0; i < n; i++)
        {
            foreach (var depId in DeclaredIds(mods[i]))
            {
                if (!byId.TryGetValue(depId, out var target)) continue;   // 前置缺失
                if (ReferenceEquals(target, mods[i])) continue;           // 自依赖
                if (!pos.TryGetValue(target, out int d)) continue;        // 前置被禁用，不参与本轮加载
                if (dependents[d].Contains(i)) continue;                  // 重复声明
                dependents[d].Add(i);
                indegree[i]++;
            }
        }

        // 比较器保证 SortedSet 里不会有「相等」的两个不同下标。
        var ready = new SortedSet<int>(Comparer<int>.Create((a, b) =>
        {
            int pa = mods[a].IsDependency ? 0 : 1;
            int pb = mods[b].IsDependency ? 0 : 1;
            if (pa != pb) return pa.CompareTo(pb);
            return a.CompareTo(b);
        }));
        for (int i = 0; i < n; i++) if (indegree[i] == 0) ready.Add(i);

        var output = new List<ModItem>(n);
        while (ready.Count > 0)
        {
            int k = ready.Min;
            ready.Remove(k);
            output.Add(mods[k]);
            foreach (int next in dependents[k])
                if (--indegree[next] == 0) ready.Add(next);
        }

        // 环：剩下的节点按原顺序兜底，保证一个 Mod 都不丢（ProblemLine 会提示循环依赖）。
        if (output.Count < n)
        {
            var emitted = new HashSet<ModItem>(output);
            foreach (var m in mods)
                if (!emitted.Contains(m)) output.Add(m);
        }
        return output;
    }
}
