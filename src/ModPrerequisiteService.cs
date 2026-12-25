using System.Collections.Generic;
using System.Linq;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>一条未满足的前置依赖及其在启动器里的处理状态。</summary>
public sealed class UnmetPrerequisite
{
    /// <summary>依赖声明里的 id（清单 dependencies 里的 id）。</summary>
    public string DepId { get; set; } = "";

    /// <summary>找到的已安装 Mod（无论启用或禁用）；未安装则为 null。</summary>
    public ModItem? Installed { get; set; }

    /// <summary>是否可以「一键勾选」：已安装但当前禁用。</summary>
    public bool CanEnable => Installed != null && !Installed.IsEnabled;

    /// <summary>是否已启用（不应出现在未满足列表里，仅用于展示完整状态）。</summary>
    public bool IsSatisfied => Installed != null && Installed.IsEnabled;

    public string StatusText => Installed == null
        ? "未安装（需自行下载）"
        : Installed.IsEnabled ? "已启用" : "已装但被禁用（可一键勾选）";
}

/// <summary>
/// 勾选 Mod 时检查前置依赖的纯逻辑（无 WPF 依赖，供主程序与测试共用）。
/// 关键：started 的 MissingDeps 只统计「完全没装」的前置，装了但被禁用的前置不算；
/// 但被禁用的前置游戏不会加载，同样需要提示用户去勾选。所以这里独立按「是否已启用」判定。
/// </summary>
public static class ModPrerequisiteService
{
    /// <summary>
    /// 找出 mod 尚未满足的前置依赖：依赖未安装，或已安装但处于禁用状态。
    /// 按 id / 目录名匹配（与 ModLoadOrder.BuildIdIndex 同一套规则）。
    /// 已启用且版本满足的前置不返回。
    /// </summary>
    public static List<UnmetPrerequisite> FindUnmet(ModItem mod, IEnumerable<ModItem> allMods)
    {
        var result = new List<UnmetPrerequisite>();
        if (mod == null) return result;

        var all = allMods.ToList();
        // 与扫描 / 加载顺序共用同一套 id 规则：ModId + 目录内子模块清单的 id + 目录名兜底。
        // 三处各写一套就会漂移——BaseLib 目录自带的 BaseLibCompatibilityHelper 曾经因此被误报缺失。
        var index = ModLoadOrder.BuildIdIndex(all);
        foreach (var m in all)
            if (!string.IsNullOrWhiteSpace(m.DirName)) index.TryAdd(m.DirName, m);

        var deps = mod.DependencySpecs.Count > 0
            ? mod.DependencySpecs.Select(d => d.Id)
            : mod.Dependencies;
        foreach (var depId in deps)
        {
            if (string.IsNullOrWhiteSpace(depId)) continue;
            index.TryGetValue(depId, out var target);

            // 未安装，或已安装但禁用 → 未满足
            if (target == null || !target.IsEnabled)
            {
                // 同一个前置不重复提示
                if (result.Any(r => string.Equals(r.DepId, depId, System.StringComparison.OrdinalIgnoreCase)))
                    continue;
                result.Add(new UnmetPrerequisite { DepId = depId, Installed = target });
            }
        }
        return result;
    }

    /// <summary>是否值得提示：至少有一条未满足前置。</summary>
    public static bool ShouldWarn(ModItem mod, IEnumerable<ModItem> allMods)
        => FindUnmet(mod, allMods).Count > 0;
}
