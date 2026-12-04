using System;
using System.Collections.Generic;

namespace Duotab.CommonTools
{
    /// <summary>单个常用功能定义。</summary>
    public class FeatureDef
    {
        public string Id;              // 稳定 ID（配置键）
        public string Name;            // 显示名（与 orancetools 面板一致）
        public string Category;        // 分组
        public string DefaultCommand;  // 默认 CAD 命令名
        public string Description;
        public Action Run;             // 实现
    }

    public static class FeatureRegistry
    {
        public static readonly List<FeatureDef> All = FeatureCatalog.Build();

        public static FeatureDef Find(string id) =>
            All.Find(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));

        /// <summary>入口统一加文档锁 + 异常捕获，供按钮与命令双通道调用。</summary>
        public static void Run(string id)
        {
            var def = Find(id);
            if (def == null) return;
            FeatureHost.SafeRun(def.Run);
        }
    }
}
